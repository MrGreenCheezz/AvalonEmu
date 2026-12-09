using System.Globalization;
using System.Numerics;
using System.Xml.Linq;
using AlbionLocal.Photon;
using AlbionLocal.Server.Data;
using AlbionLocal.Server.Entities;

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
    private static bool RunOwnKind(MobHit c, Plan plan, SpellTemplate spell, XElement node, string tag)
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
}
