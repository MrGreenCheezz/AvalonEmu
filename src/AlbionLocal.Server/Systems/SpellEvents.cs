using System.Numerics;
using System.Xml.Linq;
using AlbionLocal.Server.Data;
using AlbionLocal.Server.Entities;

namespace AlbionLocal.Server.Systems;

/// <summary>How a hit of one effect went on one unit: what its nested &lt;Event&gt; entries ask for (<see cref="SpellEvents.Wanted"/>).</summary>
[Flags]
public enum Landed
{
    /// <summary>A spell immunity (or an invincibility, the PvP rules) kept it off.</summary>
    Blocked = 0,

    Hit = 1,

    /// <summary>It dealt damage, on a damage shield too.</summary>
    Damage = 2,

    /// <summary>It cost health.</summary>
    Health = 4,

    /// <summary>The unit died or went down of it.</summary>
    Kill = 8,
}

/// <summary>
/// The events a spell effect waits for (analysis/work/spell-check/SPEC.md §2.9; the client's bjs.a and bjr, enum values only, so what each
/// one means is read from its name and the spells that use it [infer]):
/// <list type="bullet">
/// <item><b>applyeffectoneventactive</b> on any unit, player or mob (<see cref="SpellEffects.Trigger"/> finds the entries,
/// <see cref="Fire"/> runs them): the hits given and taken (<see cref="Received"/>), AutoAttackStart and AutoAttack, CastStarted and
/// CastFinished, GotStunned / Rooted / Slowed / Silenced / TransformedByCC (<see cref="Got"/>), SpellRemoved with its two endings
/// (<see cref="Left"/>). <c>castspellas</c>: the spell is the original caster's (the client's default), or its carrier's (spelltarget, and
/// eventtarget: CURSEDHANDS_STACKUP counts the charges the attacking ally holds).</item>
/// <item><b>Event</b> inside an effect (<see cref="Wanted"/>): onHit, onSuccessfullHit, onUnsuccessfullHit, onKillOrKnockdown, onDealDamage,
/// onDealHealthDamage, each at most its count (default 1) over the units of one run (MOB_TERRITORY_BOSS_FORK_LIGHTNING_PULSE_HIT: 21).</item>
/// </list>
/// GotX and SpellRemoved run in the next world tick, so nothing happens inside the Execute that caused them. Under <see cref="World.Sync"/>.
/// </summary>
public static class SpellEvents
{
    /// <summary>The world a unit is in; null for a mob that has none yet.</summary>
    public static World? WorldOf(IUnit unit) => unit switch { Player p => p.World, Mob m => m.World, _ => null };

    internal static void Soon(World world, Map map, Action run) => map.Timers.At(world.Clock.Now + TimeSpan.FromTicks(1), run);

    /// <summary>
    /// <paramref name="gone"/> leaves the list of <paramref name="owner"/>, taken off (<paramref name="removed"/>), broken (its last effects
    /// switched off early) or run out: SpellRemoved_TerminatedPrematurely or _EndedNormally, and SpellRemoved, for the entries of the same caster
    /// [assume] that name it in removedspell and were in force up to then (HOLYSHIELD and its shield end in the same moment).
    /// </summary>
    internal static void Left(IUnit? owner, IReadOnlyList<ActiveSpell> list, ActiveSpell gone, bool removed)
    {
        if (owner?.Map is not { } map || WorldOf(owner) is not { } world) return;
        if (gone.Subs.Any(Shapeshift)) // back from a form: its own buffs end with it
            Soon(world, map, () => { if (owner.Map == map) SpellEffects.Break(world, owner, "transformation", world.GameNow); });
        long? ended = null;
        if (!removed)
            foreach (var sub in gone.Subs)
                if (sub.Active) ended = Math.Max(ended ?? 0, gone.EndOf(sub));
        var until = ended - 1 ?? world.GameNow;
        foreach (var entry in list)
        {
            if (entry == gone || entry.Caster != gone.Caster) continue;
            foreach (var sub in entry.Subs)
            {
                if (sub.Tag != "applyeffectoneventactive" || !entry.On(sub, until) || (string?)sub.Node.Attribute("removedspell") != gone.Spell.Name) continue;
                var e = (string?)sub.Node.Attribute("event");
                if (e != "SpellRemoved" && e != (ended is null ? "SpellRemoved_TerminatedPrematurely" : "SpellRemoved_EndedNormally")) continue;
                Soon(world, map, () =>
                {
                    if (!entry.Cancelled && owner.Map == map && owner is not Mob { Dead: true }) SpellEffects.Quietly(() => Fire(world, map, owner, entry, sub, e!, null, world.GameNow));
                });
            }
        }
    }

    /// <summary>Whether <paramref name="sub"/> is a form of the shapeshifter's staves (transformation without cceffect, which is a polymorph).</summary>
    internal static bool Shapeshift(SubEffect? sub) => sub is { Tag: "transformation", CcType: null };

    [ThreadStatic] private static bool _always;

    /// <summary>
    /// ondamageevent of the attribute change <paramref name="node"/> (the client's OnDamageEventBehaviours BasedOnOrigin, the default, Always, Never;
    /// spell-check SPEC §2.22 [infer: the names]): always, a tick over time is also a direct hit for the triggers (SKULLCURSE_EFFECT,
    /// ENFEEBLEBLADES_PURGE); never, the hit triggers nothing (BLOODTHIRSTYBLADE's own cost).
    /// </summary>
    internal static Landed OnDamage(XElement node, Func<Landed> change)
    {
        switch ((string?)node.Attribute("ondamageevent"))
        {
            case "never":
                var landed = Landed.Blocked;
                SpellEffects.Quietly(() => landed = change());
                return landed;
            case "always":
                var before = _always;
                _always = true;
                try { return change(); }
                finally { _always = before; }
            default:
                return change();
        }
    }

    /// <summary>Whether a hit of <paramref name="origin"/> counts as direct damage for the triggers.</summary>
    internal static bool Direct(HitOrigin origin) => origin != HitOrigin.OverTime || _always;

    /// <summary>
    /// A crowd control of <paramref name="entry"/> has just been applied to <paramref name="unit"/> by another unit (a spell's own slow or
    /// root on its caster, MIST_WALKER, AIR_RAID, is no event [assume]): GotStunned, GotRooted, GotSlowed, GotSilenced, GotTransformedByCC.
    /// </summary>
    internal static void Got(World world, IUnit unit, ActiveSpell entry)
    {
        if (entry.Caster == unit.Id || unit.Map is not { } map) return;
        foreach (var sub in entry.Subs)
        {
            if (!sub.Active) continue;
            var e = sub.CcType switch
            {
                "stun" => "GotStunned", "root" => "GotRooted", "slow" => "GotSlowed", "silence" => "GotSilenced", "transformationcc" => "GotTransformedByCC", _ => null,
            };
            if (e is null) continue;
            Soon(world, map, () =>
            {
                if (!entry.Cancelled && sub.Active && unit.Map == map) SpellEffects.Trigger(unit, e, UnitOf(map, entry.Caster), world.GameNow);
            });
        }
    }

    /// <summary>
    /// <paramref name="target"/> took a hit of <paramref name="attacker"/> (itself for its own health costs) and still stands: ReceiveDamage;
    /// from an enemy ReceiveEnemyDamage and, unless it can not be reflected, ReceiveEnemyReflectableDamage; not over time, ReceiveDirectDamage.
    /// </summary>
    internal static void Received(IUnit target, IUnit attacker, HitOrigin origin, bool reflectable, long ticks)
    {
        if (target.Effects.Count == 0 && target is not Player) return;
        SpellEffects.Trigger(target, "ReceiveDamage", attacker, ticks);
        if (attacker != target)
        {
            SpellEffects.Trigger(target, "ReceiveEnemyDamage", attacker, ticks);
            if (reflectable && origin != HitOrigin.Reflected) SpellEffects.Trigger(target, "ReceiveEnemyReflectableDamage", attacker, ticks);
        }
        if (Direct(origin)) SpellEffects.Trigger(target, "ReceiveDirectDamage", attacker, ticks);
    }

    /// <summary>The mount of <paramref name="rider"/> took the hit instead: ReceiveMountDamage, ReceiveDirectMountDamage (the faction mounts' passives).</summary>
    internal static void MountReceived(Player rider, IUnit attacker, HitOrigin origin, long ticks)
    {
        SpellEffects.Trigger(rider, "ReceiveMountDamage", attacker, ticks);
        if (Direct(origin)) SpellEffects.Trigger(rider, "ReceiveDirectMountDamage", attacker, ticks);
    }

    /// <summary>
    /// Runs the spell of the applyeffectoneventactive <paramref name="sub"/> of <paramref name="entry"/> on <paramref name="owner"/>, whose
    /// event <paramref name="e"/> with <paramref name="other"/> came up: at most its count, its applychance rolled, on the owner (self) or on the
    /// other party (enemy, the client's default, and groundatenemy: a Hostile one; without another party the owner itself, when it is the
    /// caster's enemy), with the entry's ability powers, as <see cref="CasterOf"/>.
    /// </summary>
    internal static void Fire(World world, Map map, IUnit owner, ActiveSpell entry, SubEffect sub, string e, IUnit? other, long ticks)
    {
        var node = sub.Node;
        var count = (int)SpellTemplate.Float(node, "count");
        if (count > 0 && sub.Uses >= count) return;
        if (world.Spells?.Template((string?)node.Attribute("spell")) is not { } spell) return;
        if ((string?)node.Attribute("eventon") == "enemyplayers" && other is not Player) return; // the trade packs' DoDamage
        var by = CasterOf(map, owner, entry, node);
        if (by is null) return;
        var now = world.GameNow;
        var target = owner;
        if ((string?)node.Attribute("applyeffecttarget") != "self")
        {
            if (other is null ? by == owner : !Hostile(owner, other, map, now)) return;
            target = other ?? owner;
        }
        if (node.Attribute("applychance") is not null && map.Random.NextDouble() >= SpellTemplate.Float(node, "applychance", 1)) return;
        if (owner is Player p && world.Modules.TriggerBlocked(p, e, other, entry.Spell, spell, passive: false)) return; // Spells.OnBeforeTrigger
        sub.Uses++;
        CastAs(by, map, entry, target, spell, now, ticks);
    }

    /// <summary><paramref name="spell"/> by <paramref name="by"/> on <paramref name="target"/> with the ability powers of <paramref name="entry"/>.</summary>
    private static void CastAs(IUnit by, Map map, ActiveSpell entry, IUnit target, SpellTemplate spell, long now, long ticks)
    {
        var at = SpellMovement.PositionOf(target, now);
        if (by is Player p)
            SpellCasts.Execute(new SpellCasts.SpellContext(p, map, entry.Spell, 0, entry.Ap, target == p ? null : target, at, ticks) { CcAbilityPower = entry.CcAp, Depth = 1 }, spell);
        else if (by is Mob { Dead: false, Removed: false } mob)
            MobCasts.Execute(new MobCasts.MobHit(mob, map, entry.Spell, 0, entry.Ap, target, at, ticks) { Depth = 1 }, spell);
    }

    /// <summary>
    /// Whose spell an event's is: castspellas spelltarget or eventtarget the carrier's; else (originalcaster, the client's default) the
    /// entry's caster, the carrier for an entry of the world's; null when that caster has left the map.
    /// </summary>
    private static IUnit? CasterOf(Map map, IUnit owner, ActiveSpell entry, XElement node) =>
        entry.Caster == owner.Id || entry.Caster == 0 || (string?)node.Attribute("castspellas") is "spelltarget" or "eventtarget" ? owner : UnitOf(map, entry.Caster);

    private static IUnit? UnitOf(Map map, long id) => map.FindPlayer(id) is { } p ? p : map.Objects.GetValueOrDefault(id) as Mob;

    /// <summary>Whether the other party of an event is an enemy its spell may be cast at: for a mob a player it may fight, for a player <see cref="SpellEffects.Hostile"/>.</summary>
    private static bool Hostile(IUnit owner, IUnit other, Map map, long now) =>
        owner is Player p ? SpellEffects.Hostile(p, other, now) : other is Player q && MobCasts.Valid(q, map, now);

    /// <summary>Whether a nested &lt;Event&gt; of <paramref name="type"/> comes up for a hit that went as <paramref name="landed"/>.</summary>
    internal static bool Wanted(string? type, Landed landed) => type?.ToLowerInvariant() switch
    {
        "onhit" => true,
        "onsuccessfullhit" => landed != Landed.Blocked,
        "onunsuccessfullhit" => landed == Landed.Blocked,
        "onkillorknockdown" => landed.HasFlag(Landed.Kill),
        "ondealdamage" => landed.HasFlag(Landed.Damage),
        "ondealhealthdamage" => landed.HasFlag(Landed.Health),
        _ => false,
    };
}
