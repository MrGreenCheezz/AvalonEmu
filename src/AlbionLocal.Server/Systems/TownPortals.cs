using System.Numerics;
using AlbionLocal.Photon;
using AlbionLocal.Server.Entities;
using AlbionLocal.Server.Game;
using AlbionLocal.Server.Protocol;
using AlbionLocal.Server.Data;

namespace AlbionLocal.Server.Systems;

/// <summary>
/// The mounted Journey Back ability (CharacterSpellSlot.TownPortal): its client-side availability is server state, not derived
/// from the mount slots. TownPortalUpdateState (515) carries the player object id and TownPortalState. Without it the client stays
/// at Disabled_NoTargetSetYet and does not send CastStart for the slot.
/// </summary>
public static class TownPortals
{
    /// <summary>The client's TownPortalState values that the server owns.</summary>
    public enum BlockState : byte
    {
        None = 0,
        MovedItemsBetweenContainers = 2,
        PlayerToPlayerTrade = 3,
        ItemFetchedFromMarketplace = 4,
    }

    private const byte DisabledNoTarget = 0;
    private const byte Available = 1;

    /// <summary>The Join state after JoinFinished, including whether the character restored mounted.</summary>
    public static void Joined(Player p)
    {
        var type = p.Map is { } map ? p.World.Clusters?.World.Find(map.Cluster)?.Type ?? map.Template?.Name.Type : null;
        if (p.Combat.TownPortalBlock != BlockState.None && p.Map is { } here
            && (type?.StartsWith("PLAYERCITY_", StringComparison.Ordinal) == true || HideoutData.IsInstance(here.Cluster)))
        {
            Clear(p);
            return;
        }
        SendState(p);
    }

    /// <summary>The mount completed: publish that the fixed slot 23 ability can now be used.</summary>
    public static void Mounted(Player p) => SendState(p);

    /// <summary>The rider got off: the ability is no longer available.</summary>
    public static void Dismounted(Player p) => SendState(p);

    /// <summary>A completed trade, storage withdrawal or market fetch sets the server's non-timer block.</summary>
    public static void Block(Player p, BlockState state, string why)
    {
        if (state == BlockState.None || p.Combat.TownPortalBlock == state) return;
        p.Combat.TownPortalBlock = state;
        p.Character.TownPortalBlock = (byte)state;
        p.World.Saves.MarkChanged(p.Character);
        Log.Info("townportal", $"'{p.Character.Name}' Journey Back blocked ({state}): {why}");
        SendState(p);
    }

    /// <summary>Clear the server-owned block after entering a city/hideout (or a GM/test reset).</summary>
    public static void Clear(Player p)
    {
        if (p.Combat.TownPortalBlock == BlockState.None) return;
        p.Combat.TownPortalBlock = BlockState.None;
        p.Character.TownPortalBlock = 0;
        p.World.Saves.MarkChanged(p.Character);
        SendState(p);
    }

    /// <summary>An open vault or another item container that is not the player's own bag/equipment.</summary>
    public static bool IsStorage(Player p, Container c) =>
        c != p.Inventory.Bag && c != p.Inventory.Equipment && p.OpenVaults.Values.Any(v => v.Container == c);

    /// <summary>Called after a move that took an item from storage into the player's own containers.</summary>
    public static void StorageWithdrawal(Player p, Container from, Container to)
    {
        if ((to == p.Inventory.Bag || to == p.Inventory.Equipment) && IsStorage(p, from))
            Block(p, BlockState.MovedItemsBetweenContainers, $"withdrew items from {from.Id}");
    }

    /// <summary>The server's own checks before accepting slot 23; null = allowed. The client performs the same checks for its button.</summary>
    public static string? Refusal(Player p, long now)
    {
        if (p.Map is null || p.Combat.Down is not null) return "not in the world";
        if (p.Combat.TownPortalBlock != BlockState.None) return $"Journey Back is blocked ({p.Combat.TownPortalBlock})";
        var settings = p.World.GameData?.TownPortal ?? TownPortalSettings.Default;
        if (Passives.LoadPercent(p) > settings.MaxLoad * 100)
            return $"overloaded ({Passives.LoadPercent(p):0.#}% > {settings.MaxLoad * 100:0.#}%)";
        if (p.PvpState.Implicated(now) || p.Effects.Spells.Any(s => s.Live(now) && s.Spell.Name == "OUTLAW"))
            return "Outlaw or implicated by a crime";
        if (HasZergDebuff(p, now)) return "Zerg debuff";
        if (Death.RespawnCluster(p.World, p.Character) is not { Length: > 0 } cluster) return "no town target";
        if (p.Character.Silver < Cost(p)) return $"not enough silver ({p.Character.Silver / 10000.0:0.##} of {Cost(p) / 10000.0:0.##})";
        return null;
    }

    /// <summary>Charge at the completed channel, not when the cast starts, so an interrupted channel costs nothing.</summary>
    public static bool Charge(Player p)
    {
        var cost = Cost(p);
        if (!Wallet.TrySpend(p, cost, "Journey Back")) return false;
        Log.Info("townportal", $"'{p.Character.Name}' Journey Back costs {cost / 10000.0:0.####} silver");
        return true;
    }

    /// <summary>The client-settings cost: base cost plus the capped distance component.</summary>
    public static long Cost(Player p)
    {
        var settings = p.World.GameData?.TownPortal ?? TownPortalSettings.Default;
        var distance = 0f;
        if (p.Map is { } map && p.World.Clusters?.World is { } world)
        {
            var from = world.Find(map.Cluster)?.Origin;
            var to = world.Find(Death.RespawnCluster(p.World, p.Character))?.Origin;
            if (from is { } a && to is { } b) distance = Vector2.Distance(a, b);
        }
        var surcharge = Math.Min(distance * settings.DistanceModifier, settings.DistanceCostCap) * settings.CostModifier;
        var silver = Math.Max(0, settings.BaseCost + surcharge);
        return Math.Max(1, (long)Math.Round(silver * 10000 * p.World.Rates.Silver));
    }

    /// <summary>An effect whose spell is explicitly a Zerg/Disarray debuff; the server currently has no zerg-debuff generator.</summary>
    public static bool HasZergDebuff(Player p, long now) =>
        p.Effects.Spells.Any(s => s.Live(now)
            && (s.Spell.Name.Contains("ZERGDEBUFF", StringComparison.Ordinal)
                || s.Spell.Name == "DISARRAY"));

    /// <summary>
    /// The client state for the player's current mount and town target. The server still fully checks the CastStart; this event
    /// only lets the client offer the ability, so it must not claim availability for a knocked-down rider or a disabled feature.
    /// </summary>
    public static void SendState(Player p)
    {
        var features = LoginWorld.Features(p.World.Config);
        var spells = p.World.Spells;
        var available = p.Combat.TownPortalBlock == BlockState.None
            && features[FeatureSwitches.TownPortal]
            && p.IsMounted
            && p.Map is not null
            && p.Combat.Down is null
            && spells?.Template("TOWN_PORTAL_SHORT") is not null
            && spells.Template("TOWN_PORTAL_TELEPORT") is not null;
        p.Session.Send(new TownPortalUpdateStateEvent
        {
            ddn = p.Id,
            d7a = p.Combat.TownPortalBlock != BlockState.None ? (byte)p.Combat.TownPortalBlock : available ? Available : DisabledNoTarget,
        });
    }
}
