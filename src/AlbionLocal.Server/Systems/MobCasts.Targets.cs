using System.Numerics;
using System.Xml.Linq;
using AlbionLocal.Photon;
using AlbionLocal.Server.Data;
using AlbionLocal.Server.Entities;
using AlbionLocal.Server.Protocol;

namespace AlbionLocal.Server.Systems;

/// <summary>
/// Whom a mob's spell reaches (analysis/work/mob-spell-check/SPEC.md §2.1). The classes are the players' (<see cref="SpellTargets.Cls"/>, the same client
/// table for every caster) with the mob as the caster: the players and companions it may fight are Hostile, the mobs with its flag (<see cref="Mob.Flagging"/>:
/// every wild mob is 255) its friends, whatever their faction: the priest's shadows (SAVALON) heal and hurt the priest (ROAD), the werewolf's
/// blood puddle (SAVALON) feeds the werewolf (TRACKING) [data]. A death spell with killerisinstigator takes them from the killer: the barrels
/// hurt the killer's enemies and every mob, the elites' fame buff goes to the killer and its friends. Before, every spell of a mob at other mobs did nothing.
/// </summary>
public static partial class MobCasts
{
    /// <summary>Whether <paramref name="a"/> and <paramref name="b"/> are friends: not hostile by their flags.</summary>
    public static bool Kin(Mob a, Mob b) => a.Flagging == b.Flagging;

    /// <summary>The facts of <paramref name="unit"/> for the caster of <paramref name="c"/>, or for the player that instigated it.</summary>
    private static SpellTargets.Facts FactsOf(MobHit c, IUnit unit)
    {
        if (unit is Player bot && bot.IsBot && !bot.IsCompanion) return default; // stage I: mobs and world bots leave each other alone
        if (c.Instigator is not { } by) return FactsOf(c.Caster, unit, c.Map, c.Ticks);
        var facts = SpellTargets.Of(by, unit, c.Ticks);
        return unit is Player q && !Valid(q, c.Map, c.Ticks) ? facts with { Hostile = false, Friend = q == by && !q.Combat.Untouchable } : facts;
    }

    /// <summary>The facts of <paramref name="unit"/> for mob <paramref name="caster"/>: no mob is hostile to another, a notselectable friend (a boss in its phase) stays one.</summary>
    public static SpellTargets.Facts FactsOf(Mob caster, IUnit unit, Map map, long now)
    {
        switch (unit)
        {
            case Mob m:
                var self = m == caster;
                return new SpellTargets.Facts(self, false, self || Kin(caster, m), false, self || (!m.Dead && !m.Removed && m.Map == map), m.Dead, false, false,
                    m.Template.Category is "harmless" or "chest" or "vanity" or "environment", false, false);
            case Player q:
                var valid = Valid(q, map, now) && (!q.IsBot || q.IsCompanion);
                var foe = caster.FoeOf(q);
                return new SpellTargets.Facts(false, valid && foe, valid && !foe, true, true, q.Combat.Down?.Kind == KnockdownKind.Dead, q.Combat.Down is not null,
                    q.IsMounted, false, false, false);
            default:
                return default;
        }
    }

    /// <summary>Whether a mob can match <paramref name="cls"/> at all: the scans of the enemy and player classes leave the map's mobs out.</summary>
    private static bool TakesMobs(SpellTargets.Cls cls, bool instigated) => cls switch
    {
        SpellTargets.Cls.OtherPlayers or SpellTargets.Cls.AllPlayers or SpellTargets.Cls.AllUnmountedPlayers or SpellTargets.Cls.EnemyPlayers
            or SpellTargets.Cls.FriendOtherPlayers or SpellTargets.Cls.FriendAllPlayers => false,
        SpellTargets.Cls.Enemy or SpellTargets.Cls.EnemyMobs or SpellTargets.Cls.EnemyUnmounted or SpellTargets.Cls.EnemyNotPassive
            or SpellTargets.Cls.EnemyUnmountedNotPassive or SpellTargets.Cls.EnemyAliveOrKnockedDownNotPassive => instigated,
        _ => true,
    };

    /// <summary>
    /// The kind filter of a spell an applyspell, an area, an aura, a pulse or a chain runs on <paramref name="unit"/>: the players' (<see cref="SpellTargets.Kind"/>),
    /// but a node that names the unit's own side overrides the spell's class: seven of the mobs' spells are allmobs and act on enemies (the rock guardian's
    /// earthquake, the mammoth's charge, the necromancer's circle) [data].
    /// </summary>
    private static bool Kind(SpellTemplate spell, IUnit unit) => SpellTargets.Kind(spell, unit) || spell.Effects.Any(node =>
        SpellTargets.Parse((string?)node.Attribute("target")) is var cls and not (SpellTargets.Cls.None or SpellTargets.Cls.Ground or SpellTargets.Cls.Self)
        && !(unit is Player ? TakesMobs(cls, false) : TakesPlayers(cls)));

    private static float SizeOf(World world, IUnit unit) => unit is Mob m ? m.Template.CollisionRadius : world.CollisionRadius;

    /// <summary>The living units of <paramref name="c"/>'s map of class <paramref name="cls"/>: the players and companions, then the mobs (the caster among them).</summary>
    private static IEnumerable<IUnit> UnitsOf(MobHit c, SpellTargets.Cls cls)
    {
        foreach (var p in c.Map.Fighters.ToList())
            if (SpellTargets.Effect(cls, FactsOf(c, p))) yield return p;
        if (!TakesMobs(cls, c.Instigator is not null)) yield break;
        foreach (var m in c.Map.Objects.Values.OfType<Mob>().ToList())
            if (!m.Dead && !m.Removed && SpellTargets.Effect(cls, FactsOf(c, m))) yield return m;
    }

    /// <summary>
    /// Who an effect node acts on: target "self" the mob; with effectarearadius the units of the node's class within it (+ their collision
    /// radius) of the centre (the target, else the point: HOWL around the mob), the maxeffectareatargets nearest of them (0 = all); else
    /// the context's unit, or the mob itself, when it is of that class (a spawnmob whatever its class, which says who the add is for: the castle
    /// lord calls its guards with target="enemy" in a spell on itself [infer]). A class of none or ground (a ground spell's own dummy) is read as
    /// before: enemy with a radius, else the context's unit.
    /// </summary>
    private static List<IUnit> Targets(MobHit c, XElement node)
    {
        var name = (string?)node.Attribute("target") ?? "";
        if (name == "self") return [c.Caster];
        var cls = SpellTargets.Parse(name);
        var unread = cls is SpellTargets.Cls.None or SpellTargets.Cls.Ground;
        var radius = SpellTemplate.Float(node, "effectarearadius");
        if (radius > 0)
        {
            var center = PositionOf(c.Target) ?? c.Point;
            var near = UnitsOf(c, unread ? SpellTargets.Cls.Enemy : cls)
                .Where(u => Vector2.Distance(PositionOf(u)!.Value, center) <= radius + SizeOf(c.World, u)).ToList();
            var max = (int)SpellTemplate.Float(node, "maxeffectareatargets");
            return max <= 0 || near.Count <= max ? near : [.. near.OrderBy(u => Vector2.Distance(PositionOf(u)!.Value, center)).ThenBy(u => u.Id).Take(max)];
        }
        var unit = c.Target ?? c.Caster;
        return unread || node.Name.LocalName == "spawnmob" || SpellTargets.Effect(cls, FactsOf(c, unit)) ? [unit] : [];
    }

    /// <summary>
    /// Whether <paramref name="spell"/>, run by the mob's area, aura or chain on <paramref name="unit"/>, acts on it at all, as a player's
    /// (<see cref="SpellCasts.Reaches"/>): one of its nodes takes it, a target="self" node counts for the mob and for a Hostile unit.
    /// </summary>
    private static bool Reaches(MobHit c, SpellTemplate spell, IUnit unit, int depth = 0)
    {
        if (depth > 8 || !Kind(spell, unit)) return false;
        var facts = FactsOf(c, unit);
        foreach (var node in spell.Effects)
        {
            var name = (string?)node.Attribute("target") ?? "";
            if (name == "self")
            {
                if (facts.Self || facts.Hostile) return true;
                continue;
            }
            var cls = SpellTargets.Parse(name);
            if (!(cls is SpellTargets.Cls.None or SpellTargets.Cls.Ground ? facts.Self || facts.Hostile : SpellTargets.Effect(cls, facts))) continue;
            if (node.Name.LocalName != "applyspell") return true;
            if (c.World.Spells?.Template((string?)node.Attribute("spell")) is { } applied && Reaches(c, applied, unit, depth + 1)) return true;
        }
        return false;
    }

    /// <summary>Whether an applyspell's spell is the player's own: castspellas="spelltarget".</summary>
    private static bool Own(XElement node, IUnit unit) => unit is Player && (string?)node.Attribute("castspellas") == "spelltarget";

    /// <summary>Whether a mob without an instigator can find a player in <paramref name="cls"/>: not in its friends, itself or the mobs.</summary>
    private static bool TakesPlayers(SpellTargets.Cls cls) => cls is not (SpellTargets.Cls.Self or SpellTargets.Cls.FriendAll or SpellTargets.Cls.FriendOther
        or SpellTargets.Cls.FriendAllPlayers or SpellTargets.Cls.FriendOtherPlayers or SpellTargets.Cls.FriendAllMobs or SpellTargets.Cls.FriendOtherMobs
        or SpellTargets.Cls.AllMobs or SpellTargets.Cls.EnemyMobs);

    /// <summary>
    /// The class an area looks for (<see cref="SpellAreas"/>'s reading): enemy without one, ground and a self area whose effect only acts on others: all.
    /// All too where its effect has a node for the side the area's own class leaves out [infer; two spells]: the demon miniboss's farewell circle (friendall)
    /// heals allplayers, the necromancer's healing circle (enemy) heals allmobs besides hurting its enemies.
    /// </summary>
    private static SpellTargets.Cls AreaClass(XElement node, SpellTemplate? effect, bool instigated)
    {
        var cls = SpellTargets.Parse((string?)node.Attribute("target") ?? "enemy");
        if (!instigated && effect is not null && cls is not (SpellTargets.Cls.None or SpellTargets.Cls.Ground or SpellTargets.Cls.Self))
        {
            var (mobs, players) = (TakesMobs(cls, false), TakesPlayers(cls));
            foreach (var part in effect.Effects)
                if (SpellTargets.Parse((string?)part.Attribute("target")) is var other and not (SpellTargets.Cls.None or SpellTargets.Cls.Ground or SpellTargets.Cls.Self)
                    && ((!players && !TakesMobs(other, false)) || (!mobs && !TakesPlayers(other)))) return SpellTargets.Cls.All;
        }
        return cls switch
        {
            SpellTargets.Cls.None => SpellTargets.Cls.Enemy,
            SpellTargets.Cls.Ground => SpellTargets.Cls.All,
            SpellTargets.Cls.Self when effect is not null && effect.Effects.Select(e => (string?)e.Attribute("target")).All(t => t is not (null or "self")) => SpellTargets.Cls.All,
            _ => cls,
        };
    }

    /// <summary>
    /// The caster of <paramref name="c"/> can no longer act: dead (but for what it casts as it dies and what its death left going), off the map. A
    /// timed part of its spell then does not run.
    /// </summary>
    private static bool Silent(MobHit c) => !c.Posthumous && (c.Caster.Dead || c.Caster.Removed || c.Caster.Map != c.Map);

    /// <summary>Whether <paramref name="unit"/> meets every condition among the children of <paramref name="node"/> (a deathspell's).</summary>
    internal static bool Meets(MobHit c, XElement node, IUnit unit) => node.Elements().Where(IsCondition).All(x => Holds(c, x, unit));

    /// <summary>A unit of the map by its id, living or not.</summary>
    private static IUnit? Find(Map map, long id) => map.FindPlayer(id) ?? map.Objects.GetValueOrDefault(id) as IUnit;

    // ---- health and energy of mobs (mob-spell-check SPEC §2.2) ----

    /// <summary>
    /// <paramref name="amount"/> energy more (or less) for <paramref name="mob"/>, within 0 and its maximum: EnergyUpdate {0 mob, 1 ticks, 2 change,
    /// 3 energy, 4 2 (5 over time), 5 <paramref name="source"/>, 6 spell} to its observers, as a player's.
    /// </summary>
    internal static void ChangeEnergy(Mob mob, double amount, SpellTemplate spell, long source, long ticks, HitOrigin origin)
    {
        if (mob.Dead || mob.Removed || mob.Energy.Max <= 0) return;
        var before = mob.Energy.At(ticks);
        var after = (float)Math.Clamp(before + amount, 0, mob.Energy.Max);
        mob.Energy.Set(after, Math.Max(ticks, mob.Energy.Stamp));
        mob.SendAround(new EnergyUpdateEvent
        {
            ddn = mob.Id, b5b = ticks, b5c = after - before, b5d = after, b5e = (byte)(origin == HitOrigin.OverTime ? 5 : 2), b5f = source, b5g = spell.Id,
        });
    }
}
