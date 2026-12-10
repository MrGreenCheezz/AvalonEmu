using System.Numerics;
using System.Xml.Linq;
using AlbionLocal.Server.Data;
using AlbionLocal.Server.Entities;
using AlbionLocal.Server.Game;
using AlbionLocal.Server.Protocol;

namespace AlbionLocal.Server.Systems;

/// <summary>The remaining normal-play spell kinds of the 1.32.030.345319 data.</summary>
public static partial class SpellCasts
{
    /// <summary>TRIPLE_KICK's hostile-player drag: enemies in the area go along the cast direction.</summary>
    private static void Drag(SpellContext c, SpellTemplate spell, XElement node, int index)
    {
        var p = c.Caster;
        if (p.Map is not { } map) return;
        var here = SpellMovement.PositionOf(p, c.Ticks);
        var aim = c.Point;
        var line = aim - here;
        var dir = line.LengthSquared() > 0.0001f ? Vector2.Normalize(line) : new Vector2(MathF.Sin(p.Facing * MathF.PI / 180), MathF.Cos(p.Facing * MathF.PI / 180));
        var distance = Math.Max(SpellTemplate.Float(node, "mindistance"), line.Length()) + SpellTemplate.Float(node, "dragpositionoffset");
        distance = Math.Min(distance, spell.CastRange > 0 ? spell.CastRange : distance);
        var to = here + dir * distance;
        var speed = SpellTemplate.Float(node, "movespeed", 10);
        var seconds = (string?)node.Attribute("ruleset") == "constanttime"
            ? Math.Max(0.05, SpellTemplate.Float(node, "mindistance", distance) / Math.Max(0.01f, speed))
            : Vector2.Distance(here, to) / Math.Max(0.01f, speed);
        var victims = Targets(c, node).OfType<Player>()
            .Where(q => q != p && !BlockedForDay6(c, spell, q))
            .Distinct()
            .ToList();
        // A spell with damage pulses drags on its last pulse, so the victim remains in the impact area for every hit.
        var delay = spell.Effects
            .Where(e => e.Name.LocalName == "pulsingspell" && (string?)e.Attribute("target") == "self")
            .Select(e => SpellTemplate.Float(e, "initialinterval")
                + (Math.Max(1, (int)SpellTemplate.Float(e, "count", 1)) - 1) * SpellTemplate.Float(e, "interval"))
            .DefaultIfEmpty(0)
            .Max();
        var start = c.Ticks + SpellCasts.Seconds(delay);
        SpellMovement.DragCaster(c.Caster.World, p, to, speed, spell.Id, index, c.Ticks, seconds);
        void Apply()
        {
            if (p.Map != map) return;
            foreach (var victim in victims.Where(q => q.Map == map))
            {
                if (Pvp.Refusal(p, victim, start) is not null) continue;
                Pvp.Engage(p, victim, start);
                SpellMovement.DragVictim(c.Caster.World, victim, to, speed, spell.Id, index, start, seconds);
            }
        }
        if (delay <= 0) Apply();
        else At(c.Caster.World, map, start, Apply);
    }

    /// <summary>MOB_DRAGON_GENERAL_TURN90L/R and their attack variants.</summary>
    private static void Turn(SpellContext c, SpellTemplate spell, XElement node, int index)
    {
        foreach (var target in Targets(c, node))
            if (UnitOf(c, target) is Mob mob && !BlockedForDay6(c, spell, mob))
                SpellMovement.Turn(mob, SpellTemplate.Float(node, "rotation"), SpellTemplate.Float(node, "turnduration"), spell.Id, index, c.Ticks);
    }

    /// <summary>awardstanding, triggerpvpchallenge and awardpremiumdays item spells.</summary>
    private static void AwardProgress(SpellContext c, XElement node)
    {
        var tag = node.Name.LocalName;
        foreach (var target in Targets(c, node))
        {
            if (UnitOf(c, target) is not Player p || p.IsBot) continue;
            switch (tag)
            {
                case "awardstanding":
                    StandingAwards.Award(p, (string?)node.Attribute("type") ?? "", (long)SpellTemplate.Float(node, "amount"));
                    break;
                case "triggerpvpchallenge":
                    Conqueror.OnObjective(p, (string?)node.Attribute("objective"));
                    break;
                case "awardpremiumdays":
                    var days = Math.Max(1, (int)SpellTemplate.Float(node, "amount", 1));
                    Premium.GrantDays(p, days, c.Ticks);
                    Expeditions.Tell(p, $"Premium granted: {days} day(s).");
                    break;
            }
        }
    }

    /// <summary>settargetforcasterownedmobs: send the caster's summons to the ground point or enemy.</summary>
    private static void CommandSummons(SpellContext c, XElement node)
    {
        var target = (string?)node.Attribute("target") ?? "";
        var summons = c.Map.Objects.Values.OfType<Mob>().Where(m => m.Summoner == c.Caster && !m.Dead && !m.Removed).ToList();
        if (target == "ground")
        {
            foreach (var mob in summons)
            {
                mob.TargetId = 0;
                foreach (var p in mob.Threat.Keys.ToList()) mob.AI.Forget(p);
                mob.Motion.MoveTo(c.Point, Math.Max(1, mob.Template.AttackMoveSpeed));
            }
            return;
        }
        if (c.Target is not IUnit enemy) return;
        foreach (var mob in summons)
        {
            mob.TargetId = enemy.Id;
            mob.Motion.MoveTo(SpellMovement.PositionOf(enemy, c.Ticks), Math.Max(1, mob.Template.AttackMoveSpeed));
        }
    }

    /// <summary>killmob, destroybuilding and hideharvestable: the map cleanup effects of the dragon-fire managers.</summary>
    private static void AlterWorld(SpellContext c, SpellTemplate spell, XElement node)
    {
        var tag = node.Name.LocalName;
        var radius = Math.Max(0, SpellTemplate.Float(node, "effectarearadius"));
        var center = c.Center;
        bool InRange(WorldObject o) => radius <= 0 || Vector2.Distance(o.Position, center) <= radius;
        switch (tag)
        {
            case "killmob":
                foreach (var mob in c.Map.Objects.Values.OfType<Mob>().Where(m => !m.Dead && InRange(m)).ToList())
                    SpawnManager.Despawn(mob, c.Caster.World, respawn: false);
                break;
            case "destroybuilding":
                foreach (var o in c.Map.Objects.Values.Where(InRange).ToList())
                {
                    if (o is FurnitureObject furniture) c.Caster.World.Islands.RemoveFurniture(furniture);
                    else if (o is Building { Template.Kind: "furniture" }) c.Map.RemoveObject(o);
                }
                break;
            case "hideharvestable":
                var seconds = Math.Max(1, SpellTemplate.Float(node, "duration", 3600));
                foreach (var h in c.Map.Objects.Values.OfType<Harvestable>().Where(InRange).ToList())
                {
                    c.Map.RemoveObject(h);
                    c.Map.Timers.At(c.Caster.World.Clock.Now + TimeSpan.FromSeconds(seconds), () =>
                    {
                        if (!c.Map.Unloaded && !c.Map.Objects.ContainsKey(h.Id)) c.Map.AddObject(h);
                    });
                }
                break;
        }
    }

    private static void TeleportHome(SpellContext c, Mob mob)
    {
        foreach (var p in mob.Threat.Keys.ToList()) mob.AI.Forget(p);
        mob.TargetId = 0;
        SpellMovement.Force(c.Caster.World, mob, SpellMovement.TeleportKind, mob.Home, 0, mob.Id);
    }

    private static void Journey(SpellContext c, SpellTemplate spell)
    {
        var p = c.Caster;
        if (p.Map is null) return;
        if (spell.Name == "LEAVE_ISLAND")
        {
            if (p.World.Islands.Find(p.Map.Cluster) is { } island)
                p.Session.Teleport(p.World.Islands.HomeOf(island, p.Character), $"spell:{spell.Name}");
            return;
        }
        if (spell.Name == "TOWN_PORTAL_TELEPORT")
        {
            var cluster = Death.RespawnCluster(p.World, p.Character);
            if (Death.RespawnPoint(p.World, cluster, p.Character.Name) is { } point)
            {
                if (!TownPortals.Charge(p))
                {
                    p.Session.Send(new SystemMessageEvent { d0p = "Journey Back unavailable: not enough silver", d0q = 1 });
                    return;
                }
                p.Session.Teleport(new Arrival(point.Cluster, point.At, p.Facing), $"spell:{spell.Name}");
            }
            return;
        }
        Combat.LogOnce("smartqueue", "JOIN_SMART_CLUSTER_QUEUE: this server has no cross-cluster matchmaking queue; the cast succeeds without a queue");
        Expeditions.Tell(p, "Smart cluster queue is not used on this server.");
    }

    private static bool BlockedForDay6(SpellContext c, SpellTemplate spell, IUnit unit) =>
        unit is Mob { Immune: true } || SpellEffects.Immune(unit, spell, c.Ticks);

    internal static void TurnForMob(Mob caster, SpellTemplate spell, XElement node, int index, long ticks) =>
        SpellMovement.Turn(caster, SpellTemplate.Float(node, "rotation"), SpellTemplate.Float(node, "turnduration"), spell.Id, index, ticks);

    internal static void AlterWorldForMob(Mob caster, Map map, XElement node, long ticks)
    {
        var tag = node.Name.LocalName;
        var radius = Math.Max(0, SpellTemplate.Float(node, "effectarearadius"));
        var center = caster.Position;
        bool InRange(WorldObject o) => radius <= 0 || Vector2.Distance(o.Position, center) <= radius;
        switch (tag)
        {
            case "killmob":
                foreach (var mob in map.Objects.Values.OfType<Mob>().Where(m => m != caster && !m.Dead && InRange(m)).ToList())
                    SpawnManager.Despawn(mob, caster.World!, respawn: false);
                break;
            case "destroybuilding":
                foreach (var o in map.Objects.Values.Where(InRange).ToList())
                {
                    if (o is FurnitureObject furniture) caster.World!.Islands.RemoveFurniture(furniture);
                    else if (o is Building { Template.Kind: "furniture" }) map.RemoveObject(o);
                }
                break;
            case "hideharvestable":
                var seconds = Math.Max(1, SpellTemplate.Float(node, "duration", 3600));
                foreach (var h in map.Objects.Values.OfType<Harvestable>().Where(InRange).ToList())
                {
                    map.RemoveObject(h);
                    map.Timers.At(caster.World!.Clock.Now + TimeSpan.FromSeconds(seconds), () =>
                    {
                        if (!map.Unloaded && !map.Objects.ContainsKey(h.Id)) map.AddObject(h);
                    });
                }
                break;
        }
    }

    internal static void TeleportHomeForMob(Mob mob)
    {
        if (mob.World is not { } world) return;
        foreach (var p in mob.Threat.Keys.ToList()) mob.AI.Forget(p);
        mob.TargetId = 0;
        SpellMovement.Force(world, mob, SpellMovement.TeleportKind, mob.Home, 0, mob.Id);
    }
}
