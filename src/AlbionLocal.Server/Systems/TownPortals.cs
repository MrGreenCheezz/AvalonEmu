using System.Numerics;
using AlbionLocal.Photon;
using AlbionLocal.Server.Data;
using AlbionLocal.Server.Entities;
using AlbionLocal.Server.Game;
using AlbionLocal.Server.Protocol;

namespace AlbionLocal.Server.Systems;

/// <summary>
/// The mounted Journey Back ability (CharacterSpellSlot.TownPortal): its client-side availability is server state, not derived
/// from the mount slots. TownPortalUpdateState (515) carries the player object id and TownPortalState. Without it the client stays
/// at Disabled_NoTargetSetYet and does not send CastStart for the slot. The channel (TOWN_PORTAL_SHORT / LONG, 15 s) ends in
/// TOWN_PORTAL_TELEPORT, whose &lt;townportal/&gt; runs <see cref="Teleport"/>: the checks of the start are made again there.
/// </summary>
public static class TownPortals
{
    public enum BlockState : byte
    {
        None = 0,
        MovedItemsBetweenContainers = 2,
        PlayerToPlayerTrade = 3,
        ItemFetchedFromMarketplace = 4,
    }

    private const byte DisabledNoTarget = 0;
    private const byte Available = 1;

    /// <summary>
    /// After JoinFinished. A block is cleared by the arrival in a city or a hideout (the cleared state is sent). Otherwise 515 goes
    /// out only when the state is not the client's default (0, Disabled_NoTargetSetYet): a character arriving mounted with the ability
    /// available, or one still blocked [infer: the official captures hold no 515 at all across many joins and mounts of characters
    /// without a town target, and the client starts at 0].
    /// </summary>
    public static void Joined(Player p)
    {
        var type = p.Map is { } map ? p.World.Clusters?.World.Find(map.Cluster)?.Type ?? map.Template?.Name.Type : null;
        if (p.Combat.TownPortalBlock != BlockState.None && p.Map is { } here
            && (type?.StartsWith("PLAYERCITY_", StringComparison.Ordinal) == true || HideoutData.IsInstance(here.Cluster)))
        {
            Clear(p);
            return;
        }
        if (StateOf(p) != DisabledNoTarget) SendState(p);
    }

    /// <summary>A completed mount: the ability may be available now.</summary>
    public static void Mounted(Player p) => SendState(p);

    /// <summary>
    /// Every way off the mount (a dismount, the mount's death, the knockdown or death): a Journey Back channel under way ends with it
    /// [infer: the ability is mounted-only; the channel is interrupted, so its endeffect, the teleport, does not run] and the client
    /// is told the ability is gone.
    /// </summary>
    public static void Dismounted(Player p)
    {
        if (p.Combat.Channel is { Parent.Name: "TOWN_PORTAL_SHORT" or "TOWN_PORTAL_LONG" })
            SpellCasts.EndChannel(p, SpellCasts.ChannelEnd.Interrupted);
        SendState(p);
    }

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

    public static void Clear(Player p)
    {
        if (p.Combat.TownPortalBlock == BlockState.None) return;
        p.Combat.TownPortalBlock = BlockState.None;
        p.Character.TownPortalBlock = 0;
        p.World.Saves.MarkChanged(p.Character);
        SendState(p);
    }

    public static bool IsStorage(Player p, Container c) =>
        c != p.Inventory.Bag && c != p.Inventory.Equipment && p.OpenVaults.Values.Any(v => v.Container == c);

    public static void StorageWithdrawal(Player p, Container from, Container to)
    {
        if ((to == p.Inventory.Bag || to == p.Inventory.Equipment) && IsStorage(p, from))
            Block(p, BlockState.MovedItemsBetweenContainers, $"withdrew items from {from.Id}");
    }

    /// <summary>
    /// The server's own checks of Journey Back; null = allowed. Made at the CastStart of slot 23 and again when the channel ends
    /// (<see cref="Teleport"/>), so that a block, a load, a crime or a lack of silver that came during the channel still stops it.
    /// </summary>
    public static string? Refusal(Player p, long now)
    {
        if (p.Map is null || p.Combat.Down is not null) return "not in the world";
        if (!p.IsMounted) return "not mounted";
        if (!LoginWorld.Feature(p.World.Config, FeatureSwitches.TownPortal)) return "the feature is switched off";
        if (p.Combat.TownPortalBlock != BlockState.None) return $"Journey Back is blocked ({p.Combat.TownPortalBlock})";
        var settings = p.World.GameData?.TownPortal ?? TownPortalSettings.Default;
        if (Passives.LoadPercent(p) > settings.MaxLoad * 100)
            return $"overloaded ({Passives.LoadPercent(p):0.#}% > {settings.MaxLoad * 100:0.#}%)";
        if (p.PvpState.Implicated(now) || p.Effects.Spells.Any(s => s.Live(now) && s.Spell.Name == "OUTLAW"))
            return "Outlaw or implicated by a crime";
        if (HasZergDebuff(p, now)) return "Zerg debuff";
        if (Death.RespawnCluster(p.World, p.Character) is not { Length: > 0 }) return "no town target";
        if (p.Character.Silver < Cost(p)) return $"not enough silver ({p.Character.Silver / 10000.0:0.##} of {Cost(p) / 10000.0:0.##})";
        return null;
    }

    /// <summary>A refusal as the player reads it in the chat, and in the log.</summary>
    public static void Tell(Player p, string why)
    {
        p.Session.Send(new SystemMessageEvent { d0p = $"Journey Back refused: {why}.", d0q = 1 });
        Log.Info("townportal", $"'{p.Character.Name}' Journey Back refused: {why}");
    }

    public static bool Charge(Player p)
    {
        var cost = Cost(p);
        if (!Wallet.TrySpend(p, cost, "Journey Back")) return false;
        Log.Info("townportal", $"'{p.Character.Name}' Journey Back costs {cost / 10000.0:0.####} silver");
        return true;
    }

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

    public static bool HasZergDebuff(Player p, long now) =>
        p.Effects.Spells.Any(s => s.Live(now)
            && (s.Spell.Name.Contains("ZERGDEBUFF", StringComparison.Ordinal) || s.Spell.Name == "DISARRAY"));

    /// <summary>The TownPortalState the client should show: the block, else available or 0 (Disabled_NoTargetSetYet).</summary>
    private static byte StateOf(Player p)
    {
        if (p.Combat.TownPortalBlock != BlockState.None) return (byte)p.Combat.TownPortalBlock;
        var spells = p.World.Spells;
        var available = p.IsMounted
            && p.Map is not null
            && p.Combat.Down is null
            && LoginWorld.Feature(p.World.Config, FeatureSwitches.TownPortal)
            && spells?.Template("TOWN_PORTAL_SHORT") is not null
            && spells.Template("TOWN_PORTAL_TELEPORT") is not null;
        return available ? Available : DisabledNoTarget;
    }

    public static void SendState(Player p) =>
        p.Session.Send(new TownPortalUpdateStateEvent { ddn = p.Id, d7a = StateOf(p) });

    /// <summary>
    /// TOWN_PORTAL_TELEPORT's &lt;townportal/&gt; at the end of the channel (whose ChannelingEnded the client has had): the checks of
    /// <see cref="Refusal"/> again, then the charge and the teleport to the respawn point of the town target. A refusal teleports
    /// nothing, charges nothing and tells the player why.
    /// </summary>
    public static bool Teleport(Player p, SpellTemplate spell)
    {
        if (spell.Name != "TOWN_PORTAL_TELEPORT" || p.Map is null) return false;
        if (Refusal(p, p.World.GameNow) is { } why)
        {
            Tell(p, why);
            return false;
        }
        var cluster = Death.RespawnCluster(p.World, p.Character);
        if (Death.RespawnPoint(p.World, cluster, p.Character.Name) is not { } point)
        {
            Tell(p, "no town target");
            return false;
        }
        if (!Charge(p))
        {
            Tell(p, "not enough silver");
            return false;
        }
        p.Session.Teleport(new Arrival(point.Cluster, point.At, p.Facing), $"spell:{spell.Name}");
        return true;
    }
}
