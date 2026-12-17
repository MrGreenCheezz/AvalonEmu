using System.Numerics;
using System.Xml.Linq;
using AlbionLocal.Photon;
using AlbionLocal.Server.Data;
using AlbionLocal.Server.Entities;
using AlbionLocal.Server.Protocol;

namespace AlbionLocal.Server.Systems;

/// <summary>
/// SOUL_LINK's two-target link (spells.xml and @SPELLS_SOUL_LINK_V2_DESC): the first cast leaves an
/// unconnected end for unconnectedtimeout, the multispell cast connects the other target, and both ends then live for
/// connectiontime. A pair breaks beyond maxlinkedtargetsdistance. An end takes its own share of a hit or heal
/// (<c>…_damagetakenfactor</c>, <c>…_healingfactor</c>) and sends <c>…_sentdamage</c> / <c>…_senthealing</c> of what it took, after its
/// own mitigation, to the other, the ally_ or enemy_ numbers by what that other end is: two allies halve a hit between them and copy
/// 75 % of the healing, an ally passes 10 % of its damage to an enemy and takes half of that one's healing, two enemies copy 50 % of the
/// damage as true damage (spell-check SPEC §2.35). Touched only under <see cref="World.Sync"/>.
/// <para>
/// The hot path (every hit and heal, every effect-list send) first checks <see cref="World.SoulLinksUntil"/>: no link end
/// can be in force at or after it, and it is only ever raised (<see cref="Connect"/>, which every application, re-application
/// and restore from a save passes through), so with no link in the world the check is all that runs. With links it walks the
/// unit's existing effect entries with plain loops and never creates an effect list.
/// </para>
/// </summary>
public static class SoulLinks
{
    private const string First = "SOUL_LINK";
    private const string Second = "SOUL_LINK_MULTISPELL2";

    private readonly record struct End(IUnit Owner, ActiveSpell Entry, SubEffect Sub);

    /// <summary>Whether a link end may be in force in <paramref name="world"/> at <paramref name="now"/>; false = surely none.</summary>
    public static bool MayBeLive(World world, long now) => now < world.SoulLinksUntil;

    /// <summary>The lifetime of a cast that has not found its second target; <see cref="SpellEffects.Make"/> uses it too.</summary>
    internal static double IdleSeconds(XElement node) =>
        SpellTemplate.Float(node, "unconnectedtimeout") is var idle and > 0 ? idle : SpellTemplate.Float(node, "connectiontime", 5);

    /// <summary>
    /// Connects a newly applied first or second end to the nearest matching end of the same caster. Called for every
    /// application of a link spell (<see cref="SpellEffects.Apply"/>), so it also raises the world's gate to the entry's latest end.
    /// </summary>
    internal static void Connect(World world, IUnit owner, ActiveSpell entry, long now)
    {
        foreach (var s in entry.Subs)
            if (s.Tag == "link" && s.Active) Raise(world, entry.EndOf(s));
        if (owner.Map is not { } map || LinkSub(entry, now) is not { } mine || entry.LinkPartner is not null) return;
        End? nearest = null;
        var nearestDistance = float.MaxValue;
        var at = PositionAt(owner, now);
        foreach (var other in Units(map))
        {
            if (other.Id == owner.Id || ExistingEffects(other) is not { } effects) continue;
            var distance = Vector2.Distance(at, PositionAt(other, now));
            if (distance >= nearestDistance) continue;
            foreach (var candidate in effects.Spells)
            {
                if (candidate.Caster != entry.Caster || candidate.LinkPartner is not null || !OppositeLeg(entry, candidate)
                    || LinkSub(candidate, now) is not { } sub || distance > MaxDistance(mine.Node, sub.Node)) continue;
                nearest = new End(other, candidate, sub);
                nearestDistance = distance;
                break;
            }
        }
        if (nearest is not { } end) return;
        var seconds = Math.Max(0.01, SpellTemplate.Float(mine.Node, "connectiontime", 5));
        var duration = Math.Max(1, (int)Math.Round(seconds * 1000));
        (entry.LinkPartner, end.Entry.LinkPartner) = (end.Owner.Id, owner.Id);
        (entry.Start, end.Entry.Start) = (now, now);
        (mine.DurationMs, end.Sub.DurationMs) = (duration, duration);
        var expires = now + duration * TimeSpan.TicksPerMillisecond;
        Raise(world, expires); // both ends now end here: the gate covers them
        SpellEffects.WatchExpiry(world, owner, expires);
        SpellEffects.WatchExpiry(world, end.Owner, expires);
        SpellCasts.At(world, map, expires, () =>
        {
            if (entry.LinkPartner == end.Owner.Id && end.Entry.LinkPartner == owner.Id)
                Break(world, owner, entry, end.Owner, end.Entry, refresh: (false, false));
        });
        SpellEffects.Send(world, end.Owner);
        Log.Info("combat", $"{UnitName(owner)} SOUL_LINK connected to {UnitName(end.Owner)} at {nearestDistance:0.#} m for {seconds:0.#} s");
    }

    private static void Raise(World world, long end)
    {
        if (end > world.SoulLinksUntil) world.SoulLinksUntil = end;
    }

    /// <summary>Breaks the partner side before a link is re-applied or removed.</summary>
    internal static void Disconnect(World world, IUnit owner, ActiveSpell entry, long now, bool send)
    {
        if (entry.LinkPartner is not { } partnerId) return;
        if (owner.Map is not { } map || map.FindUnit(partnerId) is not { } partner)
        {
            entry.LinkPartner = null;
            return;
        }
        if (Endpoint(partner, entry.Caster, now, owner.Id) is { } other)
        {
            Break(world, owner, entry, partner, other.Entry, refresh: send ? (true, true) : (false, true));
            return;
        }
        owner.SendAround(new LinkToObjectBrokenEvent { ddn = owner.Id, cno = partner.Id, cnp = entry.Caster });
        if (LinkSub(entry, now) is { } mine) mine.Active = false;
        entry.LinkPartner = null;
        if (send) SpellEffects.Send(world, owner);
        SpellEffects.Send(world, partner);
    }

    /// <summary>The share of a hit a linked <paramref name="source"/> takes itself; 1 = not linked, on a mount (which takes the whole hit) or a share of another link.</summary>
    public static double KeptDamage(World world, IUnit source, HitOrigin origin, long now) =>
        origin == HitOrigin.Reflected || source is Player { IsMounted: true } ? 1 : Kept(world, source, "damagetakenfactor", now);

    /// <summary>The share of a heal a linked <paramref name="source"/> gets itself; 1 = not linked.</summary>
    public static double KeptHealing(World world, IUnit source, long now) => Kept(world, source, "healingfactor", now);

    private static double Kept(World world, IUnit source, string what, long now)
    {
        if (now >= world.SoulLinksUntil || source.Map is not { } map || ExistingEffects(source) is not { } effects) return 1; // the gate
        var kept = 1.0;
        var spells = effects.Spells;
        for (var i = 0; i < spells.Count; i++)
            if (Pair(world, map, source, spells[i], now, out _, out var mine, out var other) && !CopiedBefore(spells, i, other.Owner.Id, now))
                kept *= Math.Clamp(Share(mine, other, what, 1), 0, 1);
        return kept;
    }

    /// <summary>
    /// Copies the link's damage share after <paramref name="source"/>'s own health dropped by <paramref name="damage"/>;
    /// <paramref name="hitter"/> the player who struck it (null: a mob or nobody), who is credited with a defeat the share causes on an ally end.
    /// </summary>
    public static void DamageTaken(World world, IUnit source, Player? hitter, double damage, EffectType type, HitOrigin origin, long now)
    {
        if (now >= world.SoulLinksUntil) return; // the gate: no link in force anywhere in the world
        // Every copy goes out as HitOrigin.Reflected (and with linked: true), so it is never copied again: no back and forth.
        if (damage <= 0 || origin == HitOrigin.Reflected || source.Map is not { } map || ExistingEffects(source) is not { } effects) return;
        var spells = effects.Spells;
        for (var i = 0; i < spells.Count; i++)
        {
            if (!Pair(world, map, source, spells[i], now, out var caster, out var mine, out var other) || CopiedBefore(spells, i, other.Owner.Id, now)) continue;
            var factor = Math.Clamp(Share(mine, other, "sentdamage", 0), 0, 1);
            if (factor <= 0) continue;
            var amount = damage * factor;
            CopyDamage(caster, hitter, source, other, amount, type, mine.Entry.Spell.Id, now);
            Log.Debug("combat", $"{UnitName(source)} SOUL_LINK copied {amount:0.#} {type} damage to {UnitName(other.Owner)} ({factor:P0})");
        }
    }

    /// <summary>Copies the link's healing share after <paramref name="source"/>'s own health rose by <paramref name="healing"/>.</summary>
    public static void HealReceived(World world, IUnit source, double healing, long now)
    {
        if (now >= world.SoulLinksUntil) return; // the gate: no link in force anywhere in the world
        if (healing <= 0 || source.Map is not { } map || ExistingEffects(source) is not { } effects) return;
        var spells = effects.Spells;
        for (var i = 0; i < spells.Count; i++)
        {
            if (!Pair(world, map, source, spells[i], now, out var caster, out var mine, out var other) || CopiedBefore(spells, i, other.Owner.Id, now)) continue;
            var factor = Math.Clamp(Share(mine, other, "senthealing", 0), 0, 1);
            if (factor <= 0) continue;
            var amount = healing * factor;
            LinkHeal(caster, other.Owner, amount, mine.Entry.Spell.Id, now);
            Log.Debug("combat", $"{UnitName(source)} SOUL_LINK copied {amount:0.#} healing to {UnitName(other.Owner)} ({factor:P0})");
        }
    }

    /// <summary>
    /// The damage share to the other end. An enemy end (and any mob) takes the caster's own hit; an ally end shares the hit of
    /// whoever struck the source.
    /// </summary>
    private static void CopyDamage(Player caster, Player? hitter, IUnit source, End other, double amount, EffectType type, short spell, long now)
    {
        switch (other.Owner)
        {
            case Mob mob:
                // The caster's hit: only on a mob the caster may attack (LinkDamageMob checks AttackableBy, immunity, invincibility).
                Combat.LinkDamageMob(caster, mob, amount, type, spell, now);
                break;
            case Player target when !Ally(other):
                // The caster's hit on a player: the caster's PvP rules (safe zones, relation, duel preparation, invulnerability), never itself.
                if (target == caster || Pvp.Refusal(caster, target, now) is not null) break;
                Pvp.LinkDamage(caster, caster, target, amount, type, spell, now);
                break;
            case Player target:
                // An ally share: both ends still the caster's friends now (duel isolation, a changed relation) ...
                if (!SpellTargets.Friend(caster, target, now) || source is Player from && !SpellTargets.Friend(caster, from, now)) break;
                // ... and the striking player allowed to hit this end too; a defeat is that player's, never the ally's own (no self-kill fame).
                var credit = hitter == target ? null : hitter;
                if (credit is not null && Pvp.Refusal(credit, target, now) is not null) break;
                Pvp.LinkDamage(caster, credit, target, amount, type, spell, now);
                break;
        }
    }

    /// <summary>
    /// The pair of link entry <paramref name="entry"/> on <paramref name="owner"/>: false when it is no connected link, its partner
    /// or caster is gone; a pair beyond its distance breaks here.
    /// </summary>
    private static bool Pair(World world, Map map, IUnit owner, ActiveSpell entry, long now, out Player caster, out End mine, out End other)
    {
        caster = null!;
        mine = other = default;
        if (entry.LinkPartner is not { } partnerId || !IsLink(entry.Spell) || LinkSub(entry, now) is not { } sub) return false;
        if (map.FindUnit(partnerId) is not { } partner || Endpoint(partner, entry.Caster, now, owner.Id) is not { } end) return false;
        if (map.FindPlayer(entry.Caster) is not { } by) return false;
        var limit = MaxDistance(sub.Node, end.Sub.Node);
        if (Vector2.Distance(PositionAt(owner, now), PositionAt(partner, now)) > limit)
        {
            Log.Info("combat", $"{UnitName(owner)} SOUL_LINK to {UnitName(partner)} broke beyond {limit:0.#} m");
            Break(world, owner, entry, partner, end.Entry, refresh: (true, true));
            return false;
        }
        (caster, mine, other) = (by, new End(owner, entry, sub), end);
        return true;
    }

    /// <summary>Whether an earlier connected link entry on the same unit already copied to <paramref name="partner"/> (one copy per partner).</summary>
    private static bool CopiedBefore(IReadOnlyList<ActiveSpell> spells, int index, long partner, long now)
    {
        for (var j = 0; j < index && j < spells.Count; j++)
            if (spells[j].LinkPartner == partner && IsLink(spells[j].Spell) && LinkSub(spells[j], now) is not null) return true;
        return false;
    }

    /// <summary>The newest end in force of <paramref name="caster"/>'s link on <paramref name="owner"/> connected to <paramref name="linkedTo"/>.</summary>
    private static End? Endpoint(IUnit owner, long caster, long now, long linkedTo)
    {
        if (ExistingEffects(owner) is not { } effects) return null;
        End? best = null;
        var spells = effects.Spells;
        for (var i = 0; i < spells.Count; i++)
        {
            var s = spells[i];
            if (s.Caster != caster || s.LinkPartner != linkedTo || !IsLink(s.Spell) || LinkSub(s, now) is not { } sub) continue;
            if (best is null || s.Start > best.Value.Entry.Start) best = new End(owner, s, sub);
        }
        return best;
    }

    private static SubEffect? LinkSub(ActiveSpell entry, long now)
    {
        foreach (var s in entry.Subs)
            if (s.Tag == "link" && entry.On(s, now)) return s;
        return null;
    }

    internal static bool IsLink(SpellTemplate spell) => spell.Name is First or Second;

    private static bool OppositeLeg(ActiveSpell a, ActiveSpell b) =>
        a.Spell.Name == First && b.Spell.Name == Second || a.Spell.Name == Second && b.Spell.Name == First;

    private static float MaxDistance(XElement a, XElement b) =>
        Math.Min(SpellTemplate.Float(a, "maxlinkedtargetsdistance", 15), SpellTemplate.Float(b, "maxlinkedtargetsdistance", 15));

    /// <summary>Every player, bot and live mob whose active effects may hold one end of a link (only when a link is applied).</summary>
    private static IEnumerable<IUnit> Units(Map map)
    {
        foreach (var player in map.Characters)
            if (player.ExistingEffects is { Count: > 0 }) yield return player;
        foreach (var mob in map.Objects.Values.OfType<Mob>())
            if (!mob.Dead && !mob.Removed && mob.ExistingEffects is { Count: > 0 }) yield return mob;
    }

    private static Vector2 PositionAt(IUnit unit, long ticks)
    {
        var at = new DateTime(ticks, DateTimeKind.Utc);
        return unit switch
        {
            Player player => player.PositionAt(at),
            Mob mob => mob.Movement.PositionAt(at),
            _ => Vector2.Zero,
        };
    }

    private static string UnitName(IUnit unit) => unit switch
    {
        Player player => $"'{player.Character.Name}' #{player.Id}",
        Mob mob => $"mob {mob.Template.Name} #{mob.Id}",
        _ => $"unit #{unit.Id}",
    };

    private static bool Ally(End end) =>
        SpellTargets.Parse((string?)end.Sub.Node.Attribute("target")) is SpellTargets.Cls.FriendAll;

    /// <summary>The number of <paramref name="source"/>'s own link node for an <paramref name="other"/> end that is an ally or an enemy of the caster.</summary>
    private static double Share(End source, End other, string what, float fallback) =>
        SpellTemplate.Float(source.Sub.Node, (Ally(other) ? "ally_" : "enemy_") + what, fallback);

    private static void LinkHeal(Player caster, IUnit target, double amount, short spell, long now)
    {
        switch (target)
        {
            case Player player:
                // A heal share reaches only the caster's friend now (duel isolation, a changed relation), as a friendly spell would.
                if (SpellTargets.Friend(caster, player, now)) Combat.HealPlayer(caster, player, amount, HitOrigin.Direct, spell, now, linked: true);
                break;
            case Mob mob:
                MobCasts.Heal(mob, amount, HitOrigin.Direct, spell, now, source: caster.Id, linked: true);
                break;
        }
    }

    /// <summary>Sends LinkedToObject after the unit's ActiveSpellEffectsUpdate, so the client can create the beam.</summary>
    internal static void SendLinks(World world, IUnit unit)
    {
        var now = world.GameNow;
        if (now >= world.SoulLinksUntil) return; // the gate: no link in force anywhere in the world
        if (unit.Map is not { } map || ExistingEffects(unit) is not { } effects) return;
        var spells = effects.Spells;
        for (var i = 0; i < spells.Count; i++)
            if (Linked(map, unit, spells[i], now) is { } e) unit.SendAround(e);
    }

    /// <summary>The LinkedToObject events for a client that has just received this unit's active-effect list.</summary>
    internal static IEnumerable<LinkedToObjectEvent> ForNewObserver(IUnit unit, long now)
    {
        var world = unit switch { Player p => p.World, Mob m => m.World, _ => null };
        if (world is null || now >= world.SoulLinksUntil) return []; // the gate
        return Links(unit, now);
    }

    private static IEnumerable<LinkedToObjectEvent> Links(IUnit unit, long now)
    {
        if (unit.Map is not { } map || ExistingEffects(unit) is not { } effects) yield break;
        var spells = effects.Spells;
        for (var i = 0; i < spells.Count; i++)
            if (Linked(map, unit, spells[i], now) is { } e) yield return e;
    }

    /// <summary>LinkedToObject for link entry <paramref name="entry"/> on <paramref name="unit"/>; null when it is not connected.</summary>
    private static LinkedToObjectEvent? Linked(Map map, IUnit unit, ActiveSpell entry, long now)
    {
        if (entry.LinkPartner is not { } partnerId || !IsLink(entry.Spell) || !entry.Live(now)
            || map.FindUnit(partnerId) is not { } partner || Endpoint(partner, entry.Caster, now, unit.Id) is not { } other) return null;
        return new LinkedToObjectEvent
        {
            ddn = unit.Id,
            cnk = partner.Id,
            cnl = entry.Spell.Id,
            cnm = entry.Caster,
            cnn = Ally(other) ? 0 : 2,
        };
    }

    private static EffectList? ExistingEffects(IUnit unit) => unit switch
    {
        Player player => player.ExistingEffects,
        Mob mob => mob.ExistingEffects,
        _ => null,
    };

    private static void Break(World world, IUnit a, ActiveSpell entryA, IUnit b, ActiveSpell entryB, (bool A, bool B) refresh)
    {
        a.SendAround(new LinkToObjectBrokenEvent { ddn = a.Id, cno = b.Id, cnp = entryA.Caster });
        b.SendAround(new LinkToObjectBrokenEvent { ddn = b.Id, cno = a.Id, cnp = entryB.Caster });
        foreach (var sub in entryA.Subs)
            if (sub.Tag == "link") sub.Active = false;
        foreach (var sub in entryB.Subs)
            if (sub.Tag == "link") sub.Active = false;
        entryA.LinkPartner = null;
        entryB.LinkPartner = null;
        if (refresh.A) SpellEffects.Send(world, a);
        if (refresh.B) SpellEffects.Send(world, b);
    }
}
