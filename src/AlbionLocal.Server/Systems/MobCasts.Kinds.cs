using System.Globalization;
using System.Numerics;
using System.Xml.Linq;
using AlbionLocal.Photon;
using AlbionLocal.Server.Data;
using AlbionLocal.Server.Entities;
using AlbionLocal.Server.Protocol;

namespace AlbionLocal.Server.Systems;

/// <summary>
/// StageR spell-effects (analysis/work/stageR/spell-effects/SPEC.md §2.4): the effect kinds only the fire dragons' spells have, run in a mob's
/// effect walk (<see cref="Run"/>) before the per-unit tags: turn (MOB_DRAGON_GENERAL_TURN90L/R(_ATTACK), its <c>&lt;AI&gt;</c> turns towards
/// the side with the most threat), killmob and hideharvestable (MOB_DRAGON_FIRE_SPAWN_REMOVAL, the landing's clean-up; the escape's
/// MOB_DRAGON_OPEN_WORLD_ESCAPE_IMMUNITY) and destroybuilding. teleporttohome (MOB_DRAGON_RESET, the dragons' returnhomespell) runs in the
/// reset (<see cref="AI.AggressiveAI"/>), where the server uses that spell; met here (a cast of it) it does the same.
/// </summary>
public static partial class MobCasts
{
    /// <summary>One of the dragon kinds: run here; false for every other tag.</summary>
    private static bool RunOwnKind(MobHit c, Plan plan, SpellTemplate spell, XElement node, int index, string tag)
    {
        switch (tag)
        {
            case "turn":
                if (Holds(plan, c, node, c.Caster)) Turn(c, node);
                return true;
            case "teleporttohome":
                if (Holds(plan, c, node, c.Caster) && !c.Caster.Dead) c.Caster.Motion.Teleport(c.Caster.Home, c.Caster.HomeDirection);
                return true;
            case "killmob":
                KillMobs(c, plan, spell, node);
                return true;
            case "teleport": // a mob's blink (the shades', the tracked imp's, the miniboss's charge), and its endeffect there
                if (Holds(plan, c, node, c.Caster) && !c.Caster.Dead) Blink(c, spell, node, index);
                return true;
            case "removespelleffectareasinarea": // the general's orbs that burst together, the frostbolt's trail
                if (!Holds(plan, c, node, c.Caster)) return true;
                var (center, reach, named) = (PositionOf(c.Target) ?? c.Point, SpellTemplate.Float(node, "removeradius"), (string?)node.Attribute("spell"));
                RemoveAreas(c.Caster, a => (named is null || a.Holder.Name == named) && Vector2.Distance(a.Origin, center) <= reach);
                return true;
            case "setcrowdcontroldiminishingreturns":
                foreach (var unit in Targets(c, node))
                    if (Holds(plan, c, node, unit)) SpellEffects.SetDiminishing(unit, node, c.Ticks);
                return true;
            // Nothing for a mob: its enemies keep no threat list, it has no spell slots, the tile is the client's own.
            case "matchhighestthreatlevel" or "resetcooldowns" or "multispell" or "cancelmultispell" or "tile" or "triggerspell":
                return true;
            case "hideharvestable":
                if (Holds(plan, c, node, c.Caster)) HideHarvestables(c, node);
                return true;
            case "destroybuilding":
                // buildingtype furniture: furniture stands on islands only here, never where a fire dragon fights [infer]: nothing to destroy.
                Combat.LogOnce("destroybuilding:" + spell.Name, $"{spell.Name}: destroybuilding {(string?)node.Attribute("buildingtype")}: no such buildings on this map type");
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// turn rotation turnduration (degrees, s; positive to the right, TURN90R 90): the mob faces its facing + rotation once the turn's time is
    /// over (a stop sample with the new facing; the client plays animID itself) [assume: the facing changes at the end, not in steps].
    /// </summary>
    private static void Turn(MobHit c, XElement node)
    {
        var mob = c.Caster;
        var map = c.Map;
        var facing = (float)TileMath.Mod360(mob.Direction + SpellTemplate.Float(node, "rotation"));
        void Done()
        {
            if (!mob.Dead && !mob.Removed && mob.Map == map) mob.Motion.Stop(facing, force: true);
        }
        var seconds = SpellTemplate.Float(node, "turnduration");
        if (seconds <= 0) Done();
        else map.Timers.At(c.World.Now + TimeSpan.FromSeconds(seconds), Done);
    }

    /// <summary>
    /// killmob target other / allmobs effectarearadius (droploot false, showdamage false): every other living mob within the radius of the
    /// caster whose conditions hold leaves without a death, loot or fame (<see cref="SpawnManager.Despawn"/>; a spawn point's mob comes back
    /// as after a death, a summon does not) [assume: the official "kill" without loot and damage shows the client no more than the mob going].
    /// Players are never taken (only mobs have a killmob).
    /// </summary>
    private static void KillMobs(MobHit c, Plan plan, SpellTemplate spell, XElement node)
    {
        var radius = SpellTemplate.Float(node, "effectarearadius");
        var center = c.Caster.Position;
        var killed = 0;
        foreach (var mob in c.Map.Objects.Values.OfType<Mob>().ToList())
        {
            if (mob == c.Caster || mob.Dead || mob.Removed || radius > 0 && Vector2.Distance(mob.Position, center) > radius) continue;
            if (!Holds(plan, c, node, mob)) continue;
            SpawnManager.Despawn(mob, c.World, respawn: mob.Summoner is null);
            killed++;
        }
        if (killed > 0) Log.Info("combat", string.Create(CultureInfo.InvariantCulture, $"{c.Caster} {spell.Name}: killmob took {killed} mob(s) within {radius:0.#} m"));
    }

    /// <summary>
    /// hideharvestable duration effectarearadius (MOB_DRAGON_FIRE_SPAWN_REMOVAL 3600 s, 50 m): every harvestable with charges within the radius
    /// of the caster (no corpse) is emptied (HarvestableChangeState with 0 charges) and regrows from the end of the duration on as a
    /// harvested one [infer: hidden = nothing to gather until then].
    /// </summary>
    private static void HideHarvestables(MobHit c, XElement node)
    {
        var radius = SpellTemplate.Float(node, "effectarearadius");
        var seconds = SpellTemplate.Float(node, "duration");
        var center = c.Caster.Position;
        var map = c.Map;
        foreach (var h in map.Objects.Values.OfType<Harvestable>().ToList())
        {
            if (h.Corpse is not null || h.Charges <= 0 || Vector2.Distance(h.Position, center) > radius) continue;
            h.Charges = 0;
            h.RegrowAt = c.World.Now + TimeSpan.FromSeconds(Math.Max(1, seconds));
            if (!map.Regrowing.Contains(h)) map.Regrowing.Add(h);
            Harvesting.SendState(map, h);
        }
    }

    /// <summary>
    /// saytext: <paramref name="mob"/> says <paramref name="text"/> (382 spells of the mobs' scripts, "@MOBSPEAK_HERETIC_THIEF": "Prepare to die..."): ChatSay {0 its name's
    /// key, 1 the text's key, 2 0, 4 the mob} to its observers. The client finds a mob behind key 4 and translates both keys itself (df9.k case 0x4a,
    /// 0x180b14d40: c0a → a8c.f), in the bubble over it and the chat's surroundings [code]; none was captured.
    /// </summary>
    internal static void Say(Mob mob, string? text)
    {
        if (text is not { Length: > 0 } || mob.Map is null) return;
        var name = mob.Template.NameLocaTag is { Length: > 0 } tag ? (tag[0] == '@' ? tag : "@" + tag) : "@MOB_" + mob.Template.Name;
        mob.SendAround(new ChatSayEvent { bxl = name, bxm = text, bxp = mob.Id, Extra = new() { [2] = (byte)0 } });
        Log.Debug("ai", $"{mob} says {text}");
    }

    /// <summary>teleport: the mob stands at the ground point (else at its target) at once, short of a wall as a player's blink; then its endeffect there.</summary>
    private static void Blink(MobHit c, SpellTemplate spell, XElement node, int index)
    {
        var to = PositionOf(c.Target is { } t && t != c.Caster ? t : null) ?? c.Point;
        var end = (string?)node.Attribute("endeffect") is { } name ? c.World.Spells?.Template(name) : null;
        SpellMovement.MobTeleport(c.World, c.Caster, spell, index, to, c.Ticks, end is null ? null : (at, ticks) =>
        {
            if (!c.Caster.Dead && c.Caster.Map == c.Map) Execute(c with { Target = null, Point = at, Ticks = ticks, Depth = c.Depth + 1, ListHits = false, Cast = null }, end);
        });
    }

    /// <summary>
    /// castspellaftermoving on <paramref name="unit"/> (the avalon construct's tremors, the giant's pool, the stump that gives itself away, the caltrops under
    /// a player's feet): once it has moved at minmovespeed or faster for movetimetocast its spell is cast on it, and once it has stood for
    /// standtimetoendspell that spell comes off and the next walk casts it anew, as the mounts' speed buff (<see cref="Mounts"/>); while the sub-effect is in force.
    /// </summary>
    private static void AfterMoving(MobHit c, ActiveSpell entry, SubEffect sub, IUnit unit)
    {
        var node = sub.Node;
        if (Sub(c, node) is not { } spell || !Kind(spell, unit)) return;
        var world = c.World;
        var generation = ++sub.Generation;
        var slowest = Math.Max(0.05f, SpellTemplate.Float(node, "minmovespeed"));
        var (toCast, toEnd) = (SpellCasts.Seconds(SpellTemplate.Float(node, "movetimetocast")), SpellCasts.Seconds(SpellTemplate.Float(node, "standtimetoendspell")));
        var (at, when) = (PositionOf(unit)!.Value, world.GameNow);
        long? moving = null, standing = null;
        var on = false;
        void Step()
        {
            var now = world.GameNow;
            if (unit.Map != c.Map || unit is Mob { Dead: true } or Player { Combat.Down: not null } || sub.Generation != generation || !unit.Effects.Contains(entry) || !entry.On(sub, now)) return;
            var here = PositionOf(unit)!.Value;
            if (now > when)
            {
                if (Vector2.Distance(at, here) / ((now - when) / (double)TimeSpan.TicksPerSecond) >= slowest)
                {
                    (moving, standing) = (moving ?? when, null);
                    if (!on && now - moving >= toCast)
                    {
                        on = true;
                        Execute(c with { Target = unit, Point = here, Ticks = now, Depth = c.Depth + 1, ListHits = false, Cast = null }, spell);
                    }
                }
                else
                {
                    (moving, standing) = (null, standing ?? when);
                    if (on && now - standing >= toEnd)
                    {
                        on = false;
                        TakeOff(world, unit, spell, c.Caster);
                    }
                }
                (at, when) = (here, now);
            }
            c.Map.Timers.At(world.Clock.Now + world.Config.TickTime, Step);
        }
        c.Map.Timers.At(world.Clock.Now + world.Config.TickTime, Step);
    }

    /// <summary>healonhit in force on <paramref name="mob"/> (MOB_DEMON_MAULER_LIFELEECH, the spawn spell of 17 maulers: 10 % of its swings): percentage × the <paramref name="damage"/> it has dealt.</summary>
    internal static void OnHit(Mob mob, double damage, HitOrigin origin, long ticks)
    {
        if (damage <= 0 || mob.Dead || mob.Map is not { } map || mob.Effects.Count == 0) return;
        foreach (var (entry, sub) in mob.Effects.On(ticks).Where(x => x.Sub.Tag == "healonhit").ToList())
        {
            if ((string?)sub.Node.Attribute("damagetype") == "autoattack" && origin is not (HitOrigin.MeleeAutoAttack or HitOrigin.RangedAutoAttack)) continue;
            if (sub.Node.Attribute("chance") is not null && map.Random.NextDouble() >= SpellTemplate.Float(sub.Node, "chance", 1)) continue;
            var factor = SpellTemplate.Bool(sub.Node, "usehealingmodifiers", true) ? SpellEffects.HealFactor(mob, ticks) : 1;
            Heal(mob, damage * SpellTemplate.Float(sub.Node, "percentage") * factor, HitOrigin.OnHitPassive, entry.Spell.Id, ticks);
        }
    }

    /// <summary>reflectdamageactive in force on <paramref name="mob"/> (the anniversary's frost shield: 15 %): that share of <paramref name="damage"/> goes back to its <paramref name="attacker"/>, as a player's (<see cref="SpellEffects.Reflect"/>).</summary>
    internal static void Reflect(Mob mob, Player attacker, double damage, long ticks)
    {
        if (damage <= 0 || mob.Dead || mob.Effects.Count == 0) return;
        foreach (var (entry, sub) in mob.Effects.On(ticks).Where(x => x.Sub.Tag == "reflectdamageactive").ToList())
        {
            var type = (string?)sub.Node.Attribute("astype") == "physical" ? EffectType.Physical : EffectType.Magic;
            var amount = damage * SpellTemplate.Float(sub.Node, "amountpercent") + SpellTemplate.Float(sub.Node, "amountabsolute");
            if (amount > 0) Combat.DamagePlayer(mob, attacker, amount * Combat.ResistanceOf(attacker, type), type, HitOrigin.Reflected, entry.Spell.Id, ticks, reflectable: false);
        }
    }
}
