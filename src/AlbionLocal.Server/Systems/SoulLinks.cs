using System.Numerics;
using System.Xml.Linq;
using AlbionLocal.Server.Data;
using AlbionLocal.Server.Entities;

namespace AlbionLocal.Server.Systems;

/// <summary>
/// SOUL_LINK's two-target link (spells.xml and @SPELLS_SOUL_LINK_V2_DESC): the first cast leaves an
/// unconnected end for unconnectedtimeout, the multispell cast connects the other target, and both ends then live for
/// connectiontime. A pair breaks beyond maxlinkedtargetsdistance. Transfers copy the amount after the source's own
/// mitigation: two allies redirect damage and healing received, an ally/enemy pair redirects ally damage to the enemy
/// and enemy healing to the ally, and two enemies redirect damage as true damage. Touched only under <see cref="World.Sync"/>.
/// </summary>
internal static class SoulLinks
{
    private const string First = "SOUL_LINK";
    private const string Second = "SOUL_LINK_MULTISPELL2";

    private readonly record struct End(Player Owner, ActiveSpell Entry, SubEffect Sub);

    /// <summary>The lifetime of a cast that has not found its second target; <see cref="SpellEffects.Make"/> uses it too.</summary>
    internal static double IdleSeconds(XElement node) =>
        SpellTemplate.Float(node, "unconnectedtimeout") is var idle and > 0 ? idle : SpellTemplate.Float(node, "connectiontime", 5);

    /// <summary>Connects a newly applied first or second end to the nearest matching end of the same caster.</summary>
    internal static void Connect(World world, Player owner, ActiveSpell entry, long now)
    {
        if (owner.Map is null || LinkSub(entry, now) is not { } mine || entry.LinkPartner is not null) return;
        End? nearest = null;
        var nearestDistance = float.MaxValue;
        foreach (var other in owner.Map.Players.Values)
        {
            if (other == owner) continue;
            foreach (var candidate in Endpoints(other, entry.Caster, now).Where(e => e.Entry.LinkPartner is null && OppositeLeg(entry, e.Entry)))
            {
                var distance = Vector2.Distance(owner.PositionAt(DateTime.UtcNow), other.PositionAt(DateTime.UtcNow));
                if (distance > MaxDistance(mine.Node, candidate.Sub.Node) || distance >= nearestDistance) continue;
                nearest = candidate;
                nearestDistance = distance;
            }
        }
        if (nearest is not { } end) return;
        var seconds = Math.Max(0.01, SpellTemplate.Float(mine.Node, "connectiontime", 5));
        var duration = Math.Max(1, (int)Math.Round(seconds * 1000));
        (entry.LinkPartner, end.Entry.LinkPartner) = (end.Owner.Id, owner.Id);
        (entry.Start, end.Entry.Start) = (now, now);
        (mine.DurationMs, end.Sub.DurationMs) = (duration, duration);
        var expires = now + duration * TimeSpan.TicksPerMillisecond;
        SpellEffects.WatchExpiry(world, owner, expires);
        SpellEffects.WatchExpiry(world, end.Owner, expires);
        SpellEffects.Send(world, end.Owner);
    }

    /// <summary>Breaks the partner side before a link is re-applied or removed.</summary>
    internal static void Disconnect(World world, Player owner, ActiveSpell entry, long now, bool send)
    {
        if (entry.LinkPartner is not { } partnerId || owner.Map is null) return;
        if (owner.Map.Players.Values.FirstOrDefault(p => p.Id == partnerId) is not { } partner)
        {
            entry.LinkPartner = null;
            return;
        }
        if (LinkSub(entry, now) is { } mine) mine.Active = false;
        if (Endpoint(partner, entry.Caster, now, owner.Id) is { } other)
        {
            other.Sub.Active = false;
            other.Entry.LinkPartner = null;
        }
        entry.LinkPartner = null;
        if (send)
        {
            SpellEffects.Send(world, owner);
            SpellEffects.Send(world, partner);
        }
    }

    /// <summary>Copies the link's damage share after a player's own health changed.</summary>
    internal static void DamageTaken(Player source, double damage, EffectType type, HitOrigin origin, long now)
    {
        if (damage <= 0 || origin == HitOrigin.Reflected || source.Map is null) return;
        var seen = new HashSet<long>();
        foreach (var pair in Pairs(source, now))
        {
            if (!seen.Add(pair.Other.Owner.Id)) continue;
            var factor = DamageFactor(pair.Mine, pair.Other);
            var amount = damage * Math.Clamp(factor, 0, 1);
            if (amount <= 0) continue;
            Pvp.LinkDamage(pair.Caster, pair.Other.Owner, amount, type, pair.Mine.Entry.Spell.Id, now);
        }
    }

    /// <summary>Copies the link's healing share after a player's own health changed.</summary>
    internal static void HealReceived(Player source, double healing, long now)
    {
        if (healing <= 0 || source.Map is null) return;
        var seen = new HashSet<long>();
        foreach (var pair in Pairs(source, now))
        {
            if (!seen.Add(pair.Other.Owner.Id)) continue;
            var factor = HealFactor(pair.Mine, pair.Other);
            var amount = healing * Math.Clamp(factor, 0, 1);
            if (amount <= 0) continue;
            Combat.HealPlayer(pair.Caster, pair.Other.Owner, amount, HitOrigin.Direct, pair.Mine.Entry.Spell.Id, now, linked: true);
        }
    }

    private static IEnumerable<(Player Caster, End Mine, End Other)> Pairs(Player owner, long now)
    {
        if (owner.Map is not { } map) yield break;
        foreach (var entry in owner.Effects.Spells.Where(s => IsLink(s.Spell) && s.Live(now)).ToList())
        {
            if (LinkSub(entry, now) is not { } mine || entry.LinkPartner is not { } partnerId) continue;
            if (map.Players.Values.FirstOrDefault(p => p.Id == partnerId) is not { } partner
                || Endpoint(partner, entry.Caster, now, owner.Id) is not { } other) continue;
            var caster = map.Players.Values.FirstOrDefault(p => p.Id == entry.Caster);
            if (caster is null) continue;
            if (Vector2.Distance(owner.PositionAt(DateTime.UtcNow), partner.PositionAt(DateTime.UtcNow)) > MaxDistance(mine.Node, other.Sub.Node))
            {
                Unlink(owner, mine, partner, other.Sub, send: true);
                entry.LinkPartner = null;
                other.Entry.LinkPartner = null;
                continue;
            }
            yield return (caster, new End(owner, entry, mine), other);
        }
    }

    private static IEnumerable<End> Endpoints(Player owner, long caster, long now, long? linkedTo = null)
    {
        foreach (var entry in owner.Effects.Spells.Where(s => s.Caster == caster && IsLink(s.Spell) && s.Live(now)
                                                             && (linkedTo is null || s.LinkPartner == linkedTo)).OrderByDescending(s => s.Start))
            if (LinkSub(entry, now) is { } sub) yield return new End(owner, entry, sub);
    }

    private static End? Endpoint(Player owner, long caster, long now, long? linkedTo = null) =>
        Endpoints(owner, caster, now, linkedTo).Select(e => (End?)e).FirstOrDefault();

    private static SubEffect? LinkSub(ActiveSpell entry, long now) =>
        entry.Subs.FirstOrDefault(s => s.Tag == "link" && entry.On(s, now));

    internal static bool IsLink(SpellTemplate spell) => spell.Name is First or Second;

    private static bool OppositeLeg(ActiveSpell a, ActiveSpell b) =>
        a.Spell.Name == First && b.Spell.Name == Second || a.Spell.Name == Second && b.Spell.Name == First;

    private static float MaxDistance(XElement a, XElement b) =>
        Math.Min(SpellTemplate.Float(a, "maxlinkedtargetsdistance", 15), SpellTemplate.Float(b, "maxlinkedtargetsdistance", 15));

    private static bool Ally(End end) =>
        SpellTargets.Parse((string?)end.Sub.Node.Attribute("target")) is SpellTargets.Cls.FriendAll;

    private static double DamageFactor(End source, End other)
    {
        var sourceAlly = Ally(source);
        var otherAlly = Ally(other);
        if (sourceAlly && otherAlly) return SpellTemplate.Float(source.Sub.Node, "ally_damagetakenfactor");
        if (!sourceAlly && !otherAlly) return SpellTemplate.Float(source.Sub.Node, "enemy_sentdamage");
        return sourceAlly ? SpellTemplate.Float(source.Sub.Node, "enemy_sentdamage") : 0;
    }

    private static double HealFactor(End source, End other)
    {
        var sourceAlly = Ally(source);
        var otherAlly = Ally(other);
        if (sourceAlly && otherAlly) return SpellTemplate.Float(source.Sub.Node, "ally_senthealing");
        return !sourceAlly && otherAlly ? SpellTemplate.Float(source.Sub.Node, "ally_healingfactor") : 0;
    }

    private static void Unlink(Player a, SubEffect endA, Player b, SubEffect endB, bool send)
    {
        endA.Active = false;
        endB.Active = false;
        if (!send) return;
        SpellEffects.Send(a.World, a);
        SpellEffects.Send(b.World, b);
    }
}
