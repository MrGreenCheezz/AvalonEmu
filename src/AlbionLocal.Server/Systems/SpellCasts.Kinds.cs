using System.Globalization;
using System.Numerics;
using AlbionLocal.Photon;
using System.Xml.Linq;
using AlbionLocal.Server.Data;
using AlbionLocal.Server.Entities;
using AlbionLocal.Server.Protocol;

namespace AlbionLocal.Server.Systems;

/// <summary>
/// StageR spell-effects (analysis/work/stageR/spell-effects/SPEC.md §2): the instant effect kinds added to <see cref="Run"/>, and the kinds
/// whose spells other systems cast themselves.
/// </summary>
public static partial class SpellCasts
{
    /// <summary>
    /// Effect tags of spells that never reach this executor's effect walk on this server: their own systems run the cast and do what the effect
    /// does. useobject: the slot-25 casts at a chest, a shrine, a corrupted dungeon or mists entrance (<see cref="FakeSlotCasts"/>,
    /// <see cref="BuffShrines"/>); findtrack: the tracking toolkit's Tn_FIND_TRACK (<see cref="Hunts"/>); coupdegrace: PLAYER_COUPDEGRACE on slot 26
    /// (<see cref="Death.Execute"/>); revivefrombleedout: PLAYER_BLEEDOUT_REVIVE on slot 27 (<see cref="Revive.Start"/>); changeflagging: the
    /// FLAG_* casts of slot 24 (<see cref="Flagging"/>). Met here (another spell that has one: PROTOTYPE_REVIVE_POTION_EFFECT), they do nothing.
    /// </summary>
    public static readonly IReadOnlySet<string> OwnSystems = new HashSet<string>(StringComparer.Ordinal)
    {
        "useobject", "findtrack", "coupdegrace", "revivefrombleedout", "changeflagging",
    };

    /// <summary>
    /// dismount [mountcooldown] [cooldown] on <paramref name="q"/> (MOUNTSPELL_*_FW_* target factionself; T8_SKILLBOOK_SPECIAL_NONTRADABLE_SPELL
    /// self, cooldown 15 s in a solo or duo mists cluster and 5 s elsewhere by its conditions): a mounted player gets off as by its own dismount
    /// (<see cref="Mounts.Dismount"/>: the mount object, DISMOUNTED), and may not mount again for mountcooldown, else cooldown, seconds
    /// (MountCooldownUpdate; an earlier, longer block stays) [assume: which of the two attributes blocks the mount is not decoded]. Not mounted:
    /// nothing.
    /// </summary>
    private static void DismountBy(SpellContext c, XElement node, Player q)
    {
        if (!q.IsMounted) return;
        Mounts.Dismount(q);
        var seconds = node.Attribute("mountcooldown") is not null ? SpellTemplate.Float(node, "mountcooldown") : SpellTemplate.Float(node, "cooldown");
        if (seconds <= 0) return;
        var until = c.Ticks + Seconds(seconds);
        if (until <= q.Character.MountCooldownUntil) return;
        q.Character.MountCooldownUntil = until;
        q.World.Saves.MarkChanged(q.Character);
        q.Session.Send(Mounts.CooldownUpdate(q));
    }

    /// <summary>
    /// escapedungeon on <paramref name="q"/> run as an effect (BUFFSHRINE_ESCAPE_DUNGEON): inside an instance with a way out
    /// (<see cref="FakeSlotCasts.MayEscape"/>) DungonEscapeReady (467) to it, as at the end of the slot-21 escape cast, so its client asks
    /// for the way out (ChangeCluster {0: 0, 3: true}). Elsewhere nothing.
    /// </summary>
    private static void EscapeBy(Player q, SpellTemplate spell)
    {
        if (!q.World.FakeCasts.MayEscape(q)) return;
        q.Session.Send(new DungonEscapeReadyEvent());
        Log.Info("world", $"'{q.Character.Name}' escapes by {spell.Name}: DungonEscapeReady");
    }

    // ---- stageR spell-effects, second round (SPEC §2.4) ----

    /// <summary>
    /// <paramref name="raw"/> standing (a7m) of standing type <paramref name="type"/> for <paramref name="q"/>: smugglers (<see cref="Smugglers.GainStanding"/>)
    /// and mistcity (<see cref="Mists.GainStanding"/>, its favour with it) are kept; hell and dragons are not (no such standing on this server),
    /// nor Invalid. Returns whether a kept standing took it.
    /// </summary>
    internal static bool GrantStanding(Player q, string? type, long raw)
    {
        if (raw <= 0) return false;
        switch (type?.ToLowerInvariant())
        {
            case "smugglers":
                q.World.Smugglers.GainStanding(q, raw);
                return true;
            case "mistcity":
                q.World.Mists.GainStanding(q, raw);
                return true;
            default:
                Combat.LogOnce("standing:" + type, $"standing type {type ?? "(none)"} is not kept on this server: no standing");
                return false;
        }
    }

    /// <summary>
    /// awardstanding amount standingtype (blu): amount whole points of that standing. The client's parser reads <c>standingtype</c> (default
    /// Invalid, blu.oh 0x1806DDD20); the three spells that have the tag (QUESTITEM_STANDING_SMUGGLER_SPELL, the dragon offerings) write
    /// <c>type</c> instead, so on the shared Albion.Common parser their awardstanding gives nothing and the standing comes from their
    /// triggerpvpchallenge objective [infer]. This reads standingtype only, as that parser.
    /// </summary>
    private static void AwardStanding(SpellContext c, XElement node, Player q)
    {
        var amount = (long)Math.Round(SpellTemplate.Float(node, "amount"));
        if ((string?)node.Attribute("standingtype") is not { Length: > 0 } type)
        {
            Combat.LogOnce("awardstanding:" + c.Root.Name, $"{c.Root.Name}: awardstanding without standingtype (Invalid, as the client's parser reads it): no standing");
            return;
        }
        GrantStanding(q, type, amount * 10000);
    }

    /// <summary>
    /// triggerpvpchallenge objective (QUESTITEM_STANDING_SMUGGLER_SPELL: PVPCHALLENGE_SMUGGLERS_COIN, the dragon offerings' ritual objectives):
    /// the pvpchallenge.xml objective's rewards for <paramref name="q"/>, as a delivered smugglers' crate's (<see cref="Smugglers"/>): each
    /// standingreward (smugglers 750 for the coin; dragons 52 500 / 157 500, not kept here) and its favor into the FAVOR currency. The might (the
    /// season's guild challenge) is not kept on this server.
    /// </summary>
    private static void TriggerChallenge(SpellContext c, XElement node, Player q)
    {
        var name = (string?)node.Attribute("objective");
        if (name is null || q.World.Smugglers.Data?.Objectives.GetValueOrDefault(name) is not { } objective)
        {
            Combat.LogOnce("challenge:" + name, $"{c.Root.Name}: pvp challenge objective {name} not found: nothing");
            return;
        }
        var favor = (long)Math.Round(objective.Favor * 10000);
        if (favor > 0) q.Character.MistFavor += favor;
        foreach (var (type, value) in objective.Standing) GrantStanding(q, type, (long)Math.Round(value * 10000));
        q.World.Saves.MarkChanged(q.Character);
        Log.Info("world", string.Create(CultureInfo.InvariantCulture, $"'{q.Character.Name}' {c.Root.Name}: objective {name} (favor +{objective.Favor:0.##}, standing {string.Join(", ", objective.Standing.Select(s => $"{s.Key} +{s.Value:0.##}"))})"));
    }

    /// <summary>
    /// silverspawn amount numberofpiles minsilverperpile effectradius (VANITY_ARMOR_(VERY_)WEALTHY_NOBLE_SPELL: 4000 in 1 pile, 12 000 in 3, of the
    /// 5000 / 15 000 silvercosts the cast took, <see cref="Finish"/>): the amount in numberofpiles piles (each at least minsilverperpile, fewer piles
    /// when it does not reach) at random points within effectradius of the ground point, for anyone to take (<see cref="SilverPile.Public"/>), gone
    /// after Spells:SilverSpawnDecaySeconds [assume]. Not × Rates:Silver (the caster's own silver). Only a spell whose silvercosts is at least the
    /// amount spawns: no effect makes silver out of nothing.
    /// </summary>
    private static void SilverSpawn(SpellContext c, SpellTemplate spell, XElement node)
    {
        var world = c.Caster.World;
        var amount = (long)Math.Round(SpellTemplate.Float(node, "amount"));
        if (amount <= 0) return;
        if (c.Root.SilverCosts < amount && spell.SilverCosts < amount)
        {
            Combat.LogOnce("silverspawn:" + spell.Name, $"{spell.Name}: silverspawn {amount} without silvercosts that pay for it: no silver");
            return;
        }
        var piles = (int)Math.Clamp(SpellTemplate.Float(node, "numberofpiles", 1), 1, 50);
        var min = Math.Max(1, (long)SpellTemplate.Float(node, "minsilverperpile", 1));
        piles = (int)Math.Max(1, Math.Min(piles, amount / min));
        var radius = SpellTemplate.Float(node, "effectradius");
        var map = c.Map;
        var left = amount;
        for (var i = 0; i < piles; i++)
        {
            var share = i == piles - 1 ? left : amount / piles;
            left -= share;
            var angle = map.Random.NextDouble() * Math.PI * 2;
            var distance = radius * Math.Sqrt(map.Random.NextDouble());
            var at = c.Point + new Vector2((float)(Math.Sin(angle) * distance), (float)(Math.Cos(angle) * distance));
            var pile = new SilverPile(world.ObjectIds.Next(), DeathSpot.At(map, at, 0), at, c.Caster.Id, c.Caster.Character.Name, (int)Math.Min(int.MaxValue, share), 1,
                Guid.Empty, c.Ticks, 0, SilverPile.FromPlayer) { Public = true };
            map.AddObject(pile);
            map.Timers.At(world.Clock.Now + TimeSpan.FromSeconds(world.Config.SilverSpawnDecaySeconds), () => Combat.RemoveSilver(pile, "it decayed"));
        }
        Log.Info("world", $"'{c.Caster.Character.Name}' {spell.Name}: {amount} silver in {piles} pile(s) for anyone");
    }

    /// <summary>
    /// setcarriable type rarity (TEST_SET_CARRIABLE: HELL_DUNGEON_SOUL 0; bmw resolves them in carriables.xml, bmw.od 0x1806E43E0): the player
    /// takes that carriable as from the ground (<see cref="Carriables.Take"/>: its carry buff on). Nothing when it carries already or the type
    /// or rarity is unknown.
    /// </summary>
    private static void SetCarriable(SpellTemplate spell, XElement node, Player q)
    {
        var name = (string?)node.Attribute("type");
        var rarity = (byte)Math.Clamp(SpellTemplate.Float(node, "rarity"), 0, 255);
        if (q.World.Smugglers.Data?.Carriables.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)) is not { } type)
        {
            Combat.LogOnce("setcarriable:" + name, $"{spell.Name}: carriable {name} is not in carriables.xml: nothing");
            return;
        }
        if (!q.World.Carriables.Take(q, type, rarity)) Log.Info("world", $"'{q.Character.Name}' {spell.Name}: {name} rarity {rarity} not taken (carries already or no carry buff)");
    }

    /// <summary>
    /// dropcarriableobject (DROP_POWER_CRYSTAL, GATHERSHOES_DROPCRYSTAL: applied by FLEE, MOVEMENTSHIELD, PAINSPRINT, ETHERIAL_PATH, …): what the
    /// player carries falls where it stands (<see cref="Carriables.Lose"/>: NewCarriableObject, the type's decay time). Nothing carried: nothing.
    /// </summary>
    private static void DropCarriable(SpellTemplate spell, Player q)
    {
        if (q.World.Carriables.Of(q) is not { } carried) return;
        carried.LastAt = q.PositionAt(DateTime.UtcNow);
        q.World.Carriables.Lose(q, $"dropped by {spell.Name}");
    }
}
