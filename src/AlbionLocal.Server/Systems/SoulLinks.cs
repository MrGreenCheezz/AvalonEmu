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
/// connectiontime. A pair breaks beyond maxlinkedtargetsdistance. Transfers copy the amount after the source's own
/// mitigation: two allies redirect damage and healing received, an ally/enemy pair redirects ally damage to the enemy
/// and enemy healing to the ally, and two enemies redirect damage as true damage. Touched only under <see cref="World.Sync"/>.
/// </summary>
internal static class SoulLinks
{
    private const string First = "SOUL_LINK";
    private const string Second = "SOUL_LINK_MULTISPELL2";

    private readonly record struct End(IUnit Owner, ActiveSpell Entry, SubEffect Sub);

    /// <summary>The lifetime of a cast that has not found its second target; <see cref="SpellEffects.Make"/> uses it too.</summary>
    internal static double IdleSeconds(XElement node) =>
        SpellTemplate.Float(node, "unconnectedtimeout") is var idle and > 0 ? idle : SpellTemplate.Float(node, "connectiontime", 5);

    /// <summary>Connects a newly applied first or second end to the nearest matching end of the same caster.</summary>
    internal static void Connect(World world, IUnit owner, ActiveSpell entry, long now)
    {
        if (owner.Map is not { } map || LinkSub(entry, now) is not { } mine || entry.LinkPartner is not null) return;
        End? nearest = null;
        var nearestDistance = float.MaxValue;
        foreach (var other in Units(map))
        {
            if (other.Id == owner.Id) continue;
            foreach (var candidate in Endpoints(other, entry.Caster, now).Where(e => e.Entry.LinkPartner is null && OppositeLeg(entry, e.Entry)))
            {
                var distance = Vector2.Distance(PositionAt(owner, now), PositionAt(other, now));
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
        SpellCasts.At(world, map, expires, () =>
        {
            if (entry.LinkPartner == end.Owner.Id && end.Entry.LinkPartner == owner.Id)
                Break(world, owner, entry, end.Owner, end.Entry, refresh: (false, false));
        });
        SpellEffects.Send(world, end.Owner);
        Log.Info("combat", $"{UnitName(owner)} SOUL_LINK connected to {UnitName(end.Owner)} at {nearestDistance:0.#} m for {seconds:0.#} s");
    }

    /// <summary>Breaks the partner side before a link is re-applied or removed.</summary>
    internal static void Disconnect(World world, IUnit owner, ActiveSpell entry, long now, bool send)
    {
        if (entry.LinkPartner is not { } partnerId || owner.Map is not { } map) return;
        if (map.FindUnit(partnerId) is not { } partner)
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

    /// <summary>Copies the link's damage share after an endpoint's own health changed.</summary>
    internal static void DamageTaken(IUnit source, double damage, EffectType type, HitOrigin origin, long now)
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
            Log.Info("combat", $"{UnitName(source)} SOUL_LINK copied {amount:0.#} {type} damage to {UnitName(pair.Other.Owner)} ({factor:P0})");
        }
    }

    /// <summary>Copies the link's healing share after an endpoint's own health changed.</summary>
    internal static void HealReceived(IUnit source, double healing, long now)
    {
        if (healing <= 0 || source.Map is null) return;
        var seen = new HashSet<long>();
        foreach (var pair in Pairs(source, now))
        {
            if (!seen.Add(pair.Other.Owner.Id)) continue;
            var factor = HealFactor(pair.Mine, pair.Other);
            var amount = healing * Math.Clamp(factor, 0, 1);
            if (amount <= 0) continue;
            LinkHeal(pair.Caster, pair.Other.Owner, amount, pair.Mine.Entry.Spell.Id, now);
            Log.Info("combat", $"{UnitName(source)} SOUL_LINK copied {amount:0.#} healing to {UnitName(pair.Other.Owner)} ({factor:P0})");
        }
    }

    private static IEnumerable<(Player Caster, End Mine, End Other)> Pairs(IUnit owner, long now)
    {
        if (owner.Map is not { } map) yield break;
        foreach (var entry in owner.Effects.Spells.Where(s => IsLink(s.Spell) && s.Live(now)).ToList())
        {
            if (LinkSub(entry, now) is not { } mine || entry.LinkPartner is not { } partnerId) continue;
            if (map.FindUnit(partnerId) is not { } partner
                || Endpoint(partner, entry.Caster, now, owner.Id) is not { } other) continue;
            var caster = map.FindPlayer(entry.Caster);
            if (caster is null) continue;
            if (Vector2.Distance(PositionAt(owner, now), PositionAt(partner, now)) > MaxDistance(mine.Node, other.Sub.Node))
            {
                Log.Info("combat", $"{UnitName(owner)} SOUL_LINK to {UnitName(partner)} broke beyond 15 m");
                Break(caster.World, owner, entry, partner, other.Entry, refresh: (true, true));
                continue;
            }
            yield return (caster, new End(owner, entry, mine), other);
        }
    }

    private static IEnumerable<End> Endpoints(IUnit owner, long caster, long now, long? linkedTo = null)
    {
        foreach (var entry in owner.Effects.Spells.Where(s => s.Caster == caster && IsLink(s.Spell) && s.Live(now)
                                                             && (linkedTo is null || s.LinkPartner == linkedTo)).OrderByDescending(s => s.Start))
            if (LinkSub(entry, now) is { } sub) yield return new End(owner, entry, sub);
    }

    private static End? Endpoint(IUnit owner, long caster, long now, long? linkedTo = null) =>
        Endpoints(owner, caster, now, linkedTo).Select(e => (End?)e).FirstOrDefault();

    private static SubEffect? LinkSub(ActiveSpell entry, long now) =>
        entry.Subs.FirstOrDefault(s => s.Tag == "link" && entry.On(s, now));

    internal static bool IsLink(SpellTemplate spell) => spell.Name is First or Second;

    private static bool OppositeLeg(ActiveSpell a, ActiveSpell b) =>
        a.Spell.Name == First && b.Spell.Name == Second || a.Spell.Name == Second && b.Spell.Name == First;

    private static float MaxDistance(XElement a, XElement b) =>
        Math.Min(SpellTemplate.Float(a, "maxlinkedtargetsdistance", 15), SpellTemplate.Float(b, "maxlinkedtargetsdistance", 15));

    /// <summary>Every player, bot and live mob whose active effects may hold one end of a link.</summary>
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

    private static void LinkHeal(Player caster, IUnit target, double amount, short spell, long now)
    {
        switch (target)
        {
            case Player player:
                Combat.HealPlayer(caster, player, amount, HitOrigin.Direct, spell, now, linked: true);
                break;
            case Mob mob:
                MobCasts.Heal(mob, amount, HitOrigin.Direct, spell, now, source: caster.Id, linked: true);
                break;
        }
    }

    /// <summary>Sends LinkedToObject after the unit's ActiveSpellEffectsUpdate, so the client can create the beam.</summary>
    internal static void SendLinks(World world, IUnit unit)
    {
        foreach (var e in Links(unit, world.GameNow)) unit.SendAround(e);
    }

    /// <summary>The LinkedToObject events for a client that has just received this unit's active-effect list.</summary>
    internal static IEnumerable<LinkedToObjectEvent> ForNewObserver(IUnit unit, long now) => Links(unit, now);

    private static IEnumerable<LinkedToObjectEvent> Links(IUnit unit, long now)
    {
        if (unit.Map is not { } map || ExistingEffects(unit) is not { } effects) yield break;
        foreach (var entry in effects.Spells.Where(s => IsLink(s.Spell) && s.Live(now) && s.LinkPartner is not null))
        {
            if (map.FindUnit(entry.LinkPartner!.Value) is not { } partner
                || Endpoint(partner, entry.Caster, now, unit.Id) is not { } other) continue;
            yield return new LinkedToObjectEvent
            {
                ddn = unit.Id,
                cnk = partner.Id,
                cnl = entry.Spell.Id,
                cnm = entry.Caster,
                cnn = Ally(other) ? 0 : 2,
            };
        }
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
        foreach (var sub in entryA.Subs.Where(s => s.Tag == "link" && s.Active)) sub.Active = false;
        foreach (var sub in entryB.Subs.Where(s => s.Tag == "link" && s.Active)) sub.Active = false;
        entryA.LinkPartner = null;
        entryB.LinkPartner = null;
        if (refresh.A) SpellEffects.Send(world, a);
        if (refresh.B) SpellEffects.Send(world, b);
    }
}
