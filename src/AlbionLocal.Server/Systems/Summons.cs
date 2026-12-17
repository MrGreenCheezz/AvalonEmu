using System.Globalization;
using System.Numerics;
using System.Xml.Linq;
using AlbionLocal.Photon;
using AlbionLocal.Server.Data;
using AlbionLocal.Server.Entities;

namespace AlbionLocal.Server.Systems;

/// <summary>
/// spawnmob (stageD effects batch 3, 614 uses; most in mob spells: the necromancer's and the Morgana bosses' adds, the keepers'
/// elementals, the vanity pets of players): the mob of <c>type</c> is put on the map as a server mob of its own (NewMob to the
/// players in view, its mobs.xml AI) with <see cref="Mob.Summoner"/> set, no spawn point (it never respawns) and:
/// <list type="bullet">
/// <item>where: target self / all / other the summoner, enemy the target, ground the point; + distancefromtarget along
/// anglefromcaster (degrees off the summoner's facing);</item>
/// <item>limit: at most that many of the type per summoner alive; one more takes the oldest off, or with
/// limitreachedbehavor="blockspawn" none spawns;</item>
/// <item>ttl s: then it is taken off (a Leave); ttlaftercasterdeath s after its summoner died (the summons of a dead boss go);</item>
/// <item>a mob's summon takes on its summoner's target (<see cref="AI.MobAI.AddThreat"/>), a player's (a vanity pet) runs its own AI.</item>
/// </list>
/// <item>ttlafterreset s after the summon itself reset, ttlaftercasterreset s after its summoner reset (<see cref="Reset"/>), unless
/// that mob fights again by then;</item>
/// <item>its summoner despawned (<see cref="SpawnManager.Despawn"/>), died or (a player) went down or left: <see cref="SummonerGone"/>.</item>
/// sharenewthreats (the keeper witch's spears, the dragon's managers): <see cref="Shared"/>. Not modelled: returnhomebehavior (all nine with one go at their own reset). Touched only under <see cref="World.Sync"/>.
/// </summary>
public static class Summons
{
    /// <summary>
    /// Runs spawnmob <paramref name="node"/> of <paramref name="summoner"/> at <paramref name="ticks"/>: <paramref name="target"/> is the
    /// node's unit (the summoner itself for self), <paramref name="point"/> the ground point. Returns the new mob; null when its type is
    /// unknown, the limit blocks it or the map has no grid.
    /// </summary>
    public static Mob? Spawn(World world, Map map, IUnit summoner, XElement node, IUnit? target, Vector2 point, long ticks)
    {
        var name = (string?)node.Attribute("type");
        if (world.Clusters?.Mobs.Find(name ?? "") is not { } type)
        {
            Combat.LogOnce("summon:" + name, $"spawnmob type {name} is not in mobs.xml: nothing spawns");
            return null;
        }
        // inheritsummonerascaster: what a summon summons belongs to its own summoner (the rocks that fall off the tracked elemental's rocks).
        var owner = SpellTemplate.Bool(node, "inheritsummonerascaster") && summoner is Mob { Summoner: { } first } && first.Map == map ? first : summoner;
        var limit = (int)SpellTemplate.Float(node, "limit");
        if (limit > 0)
        {
            var alive = Of(map, owner).Where(m => m.Template == type).ToList();
            if (alive.Count >= limit)
            {
                if ((string?)node.Attribute("limitreachedbehavor") == "blockspawn") return null;
                foreach (var old in alive.Take(alive.Count - limit + 1)) Remove(world, old, "its summoner's limit");
            }
        }
        var facing = summoner switch { Player p => p.Facing, Mob m => m.Direction, _ => 0f };
        var origin = (string?)node.Attribute("target") switch
        {
            "ground" => point,
            "enemy" when target is not null => SpellMovement.PositionOf(target, ticks),
            _ => SpellMovement.PositionOf(summoner, ticks),
        };
        var distance = SpellTemplate.Float(node, "distancefromtarget");
        if (distance != 0) // a negative distance stands on the far side (the Morgana demon gates at −10 m)
            origin += SpellMovement.Facing(facing + SpellTemplate.Float(node, "anglefromcaster")) * distance;
        var mob = SpawnManager.SpawnAt(map, type, origin, facing, world);
        mob.Summoner = owner;
        mob.SummonNode = node;
        Log.Debug("combat", string.Create(CultureInfo.InvariantCulture, $"{summoner.Id} summoned {mob} at ({origin.X:0.##}, {origin.Y:0.##})"));
        var ttl = SpellTemplate.Float(node, "ttl");
        if (ttl > 0) map.Timers.At(world.Clock.Now + TimeSpan.FromSeconds(ttl), () => Remove(world, mob, "its ttl ran out"));
        // A mob's adds fight its target at once.
        if (summoner is Mob { TargetId: not 0 } boss && world.MobAi && map.Fighters.FirstOrDefault(p => p.Id == boss.TargetId) is { } victim)
            mob.AI.AddThreat(victim, 1);
        return mob;
    }

    /// <summary>
    /// settargetforcasterownedmobs (SUMMON_REPOSITION_FOX, the fox crop's "Dressage": "Your summons will move towards a selected location"; stageR
    /// spell-effects): target ground: every living summon of <paramref name="summoner"/> on the map walks to <paramref name="point"/> at its
    /// movespeed and stays there (its home moves with it, so its idle AI does not walk it back) [infer]; target enemy (TEST_PASSIVE_MOBTARGET_EFFECT,
    /// a test spell): the summons that fight take <paramref name="target"/> as theirs when it is a player they may attack [infer]. Returns how many.
    /// </summary>
    public static int Reposition(World world, Map map, IUnit summoner, XElement node, IUnit? target, Vector2 point)
    {
        var moved = 0;
        var ground = (string?)node.Attribute("target") is "ground" or null;
        foreach (var mob in Of(map, summoner).ToList())
        {
            if (ground)
            {
                mob.Home = point;
                mob.HomeDirection = AI.MotionMaster.Facing(mob.Position, point);
                mob.Motion.MoveTo(point, Math.Max(0.1f, mob.Template.MoveSpeed), mob.HomeDirection);
                moved++;
            }
            else if (target is Player victim && world.MobAi && victim.Map == map && mob.FoeOf(victim))
            {
                mob.AI.AddThreat(victim, 1);
                moved++;
            }
        }
        if (moved > 0) Log.Debug("combat", string.Create(CultureInfo.InvariantCulture, $"{summoner.Id} sends {moved} summon(s) to ({point.X:0.##}, {point.Y:0.##})"));
        return moved;
    }

    /// <summary>
    /// <paramref name="mob"/> has a new enemy: the summons it made with sharenewthreats, or, for such a summon, its summoner and that one's other summons of
    /// the kind, take it on too [infer: the name].
    /// </summary>
    public static void Shared(Map map, Mob mob, Player enemy)
    {
        static bool Shares(Mob m) => m.SummonNode is { } node && SpellTemplate.Bool(node, "sharenewthreats");
        var head = Shares(mob) && mob.Summoner is Mob { Dead: false, Removed: false } summoner ? summoner : mob;
        foreach (var other in Of(map, head).Where(Shares).Append(head).ToList())
            if (other != mob && !other.Threat.ContainsKey(enemy) && other.FoeOf(enemy)) other.AI.AddThreat(enemy, 1);
    }

    /// <summary>The living summons of <paramref name="summoner"/> on <paramref name="map"/>, oldest first.</summary>
    public static IEnumerable<Mob> Of(Map map, IUnit summoner) =>
        map.Objects.Values.OfType<Mob>().Where(m => m.Summoner == summoner && !m.Dead && !m.Removed).OrderBy(m => m.Id);

    /// <summary>
    /// <paramref name="summoner"/> died, was despawned (another summon's ttl or limit, .mob), or its player went down or left: its summons go after their ttlaftercasterdeath (a killed
    /// mob's without one stay).
    /// </summary>
    public static void SummonerGone(World world, Map map, IUnit summoner)
    {
        foreach (var mob in Of(map, summoner).ToList())
        {
            // Without ttlaftercasterdeath (the client's −1; the castle lord's guards, the heretic mage's, the crystal lord's spawn) they outlive a killed summoner.
            if (summoner is Mob { Dead: true } && mob.SummonNode is { } own && own.Attribute("ttlaftercasterdeath") is null) continue;
            var delay = mob.SummonNode is { } node ? SpellTemplate.Float(node, "ttlaftercasterdeath") : 0;
            if (delay <= 0) Remove(world, mob, "its summoner is gone");
            else map.Timers.At(world.Clock.Now + TimeSpan.FromSeconds(delay), () => Remove(world, mob, "its summoner is gone"));
        }
    }

    /// <summary>
    /// <paramref name="mob"/> reset (a leash, <see cref="AI.AggressiveAI"/>): a summon with ttlafterreset goes that long after, the
    /// summons with ttlaftercasterreset go that long after, each only while the mob it waits on is still out of the fight. Without the
    /// attribute they stay.
    /// </summary>
    public static void Reset(World world, Map map, Mob mob)
    {
        if (mob.SummonNode?.Attribute("ttlafterreset") is not null)
            After(world, map, mob, SpellTemplate.Float(mob.SummonNode, "ttlafterreset"), mob, "it reset");
        foreach (var add in Of(map, mob).ToList())
            if (add.SummonNode?.Attribute("ttlaftercasterreset") is not null)
                After(world, map, add, SpellTemplate.Float(add.SummonNode, "ttlaftercasterreset"), mob, "its summoner reset");
    }

    /// <summary>Takes <paramref name="mob"/> off after <paramref name="seconds"/>, unless <paramref name="waiting"/> has a target again by then.</summary>
    private static void After(World world, Map map, Mob mob, float seconds, Mob waiting, string why)
    {
        if (seconds <= 0) Remove(world, mob, why);
        else map.Timers.At(world.Clock.Now + TimeSpan.FromSeconds(seconds), () =>
        {
            if (waiting.TargetId == 0) Remove(world, mob, why);
        });
    }

    /// <summary>Takes a living summon off its map (a Leave; a dead one goes with its corpse).</summary>
    private static void Remove(World world, Mob mob, string why)
    {
        if (mob.Dead || mob.Removed) return;
        Log.Debug("combat", $"{mob} unsummoned: {why}");
        SpawnManager.Despawn(mob, world, respawn: false);
    }
}
