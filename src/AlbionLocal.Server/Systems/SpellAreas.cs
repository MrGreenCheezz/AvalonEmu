using System.Globalization;
using System.Numerics;
using System.Xml.Linq;
using AlbionLocal.Photon;
using AlbionLocal.Server.Data;
using AlbionLocal.Server.Entities;
using AlbionLocal.Server.Protocol;

namespace AlbionLocal.Server.Systems;

/// <summary>
/// The area of a spelleffectarea node (stageD effects SPEC §4; ARCHITECTURE.md §4.1 DynamicArea): a world object in the
/// visibility grid, created by the cast with NewSpellEffectArea (113, au1) and left with the common Leave at its end. It has the
/// node's shapes placed at its origin and turned by its direction (<see cref="SpellAreas.Inside"/>), and applies the node's
/// effect spell to the targets that enter it (<see cref="SpellAreas"/>). Touched only under <see cref="World.Sync"/>.
/// </summary>
public sealed class SpellArea(long id, ClusterObject spawn) : WorldObject(id, spawn)
{
    public required Player Owner { get; init; }

    /// <summary>Key 4: the spell that holds the node (FIREWALL 3234, not FIREWALL_EFFECT).</summary>
    public required SpellTemplate Holder { get; init; }

    /// <summary>Key 5: the node's client effect index in <see cref="Holder"/> (THROWINGBLADES 1, 2, 3).</summary>
    public required byte Index { get; init; }

    public required XElement Node { get; init; }

    /// <summary>The effect spell (effect="…"); null for effect="NONE", a visual only (SPLITTINGSLASH's first area).</summary>
    public SpellTemplate? Effect { get; init; }

    /// <summary>
    /// Key 2 and where the node shapes are placed from: the caster (position="atcaster") or the target point. Not the origin + the
    /// node offset as SPEC §4 says: the client adds the offset itself (own FIREWALL casts: key 2 = the caster 5 of 5 times, the aim
    /// 3 m further at castrange 3), and the fears run away from it.
    /// </summary>
    public required Vector2 Origin { get; init; }

    /// <summary>The node shapes, read once (<see cref="SpellAreas.Inside"/>), and how far from the origin they reach at most.</summary>
    public required IReadOnlyList<SpellAreas.ShapeNode> Shapes { get; init; }

    public required float Reach { get; init; }

    /// <summary>Where its caster and its target were: the ends a positionnode travels between (keys 12 and 11, sent only for one).</summary>
    public SpellAreas.Ends Ends { get; init; }

    /// <summary>Key 3: the direction in degrees (castdirection: caster → aim); left out at 0.</summary>
    public required float Yaw { get; init; }

    /// <summary>Keys 6 / 7: the start (the hit) and the end (start + time; = start for time 0, removed by its owner only).</summary>
    public required long Start { get; init; }

    public required long End { get; init; }

    /// <summary>The first tick the effect applies at, after its visual projectile's OnSpellHit timeoffset when the data has one.</summary>
    public required long FirstHit { get; init; }

    /// <summary>Key 8: the cast's counter when the cast spell itself holds the node, else 0.</summary>
    public required byte Counter { get; init; }

    /// <summary>
    /// Key 9, with key 10 true: the counter of the cast whose nested spell holds the node (HAMMER_SHOVE_AREA, IMMUNEAREA_SEA,
    /// PYROBLAST_SKILLSHOT_HIT: 29 of 29 captured; spell-check SPEC §2.8); 0 for the cast spell's own.
    /// </summary>
    public byte Parent { get; init; }

    /// <summary>The way the cast went (<see cref="SpellCasts.SpellContext.Direction"/>).</summary>
    public Vector2? CastDirection { get; init; }

    /// <summary>The cast's ability power and crowd control power: the effect spell's entries carry them.</summary>
    public required double Ap { get; init; }

    public required double CcAp { get; init; }

    /// <summary>The channel the area is linked to (linktochanneling): it ends with it; null = none.</summary>
    public SpellCasts.ChannelState? Channel { get; init; }

    /// <summary>The units inside at the last tick with the spell of the shape that held each, and those it has applied its effect to (applyeffectonlyoncepertarget).</summary>
    internal Dictionary<long, SpellTemplate?> InsideLast { get; } = [];

    internal HashSet<long> Applied { get; } = [];

    /// <summary>Targets hit so far (maxeffectareatargets).</summary>
    internal int Hits { get; set; }

    /// <summary>Up to when its way was checked against the landscape (<see cref="SpellAreas.Struck"/>).</summary>
    internal long Swept { get; set; }

    /// <summary>Whether the client auto-aims this skillshot at a target circle rather than at raw ground coordinates.</summary>
    public required bool UsesTargetCircle { get; init; }

    /// <summary>Taken off its map (its end, deletewhenmaxtargetshit, its channel, its owner's knockdown).</summary>
    public bool Gone { get; internal set; }

    public override Vector2 Position => Origin;

    public override float Direction => Yaw;

    public override string Kind => "spell area";

    public override string TypeName => $"{Holder.Name}[{Index}]";

    public override bool LeaveOnRange => true;

    /// <summary>
    /// NewSpellEffectArea (113): 0 id, 1 owner, 2 centre, 3 direction (left out at 0), 4 the holding spell, 5 its client index,
    /// 6 start, 7 end, 8 the cast's counter, 9 byte 0 (sent, as all cast-made areas); of a spell the cast runs 8 0, 9 the cast's
    /// counter, 10 true. 11 the target's and 12 the caster's position for a positionnode only (the client's c0p ctor 0x180a17120; never captured).
    /// </summary>
    public override IEnumerable<AlbionEvent> BuildCreate(Player viewer)
    {
        yield return new NewSpellEffectAreaEvent
        {
            da6 = Id, da7 = Owner.Id, da8 = Origin, da9 = Yaw, dba = Holder.Id, dbb = Index, dbc = Start, dbd = End, dbe = Counter,
            dbh = Shapes.Any(s => s.Travels) ? Ends.Target : default, dbi = Shapes.Any(s => s.Travels) ? Ends.Caster : default,
            Extra = Parent == 0 ? new() { [9] = (byte)0 } : new() { [9] = Parent, [10] = true },
        };
    }
}

/// <summary>
/// spelleffectarea (stageD effects SPEC §4, batch 1 part B): <see cref="Create"/> puts the area on the map in the cast's hit
/// (NewSpellEffectArea right after CastSpell, to everyone who sees it, the caster included) and runs its first tick at once, unless
/// its effect has a delayed OnSpellHit VFX: then its first tick waits for that VFX's timeoffset (MULTISHOT2's arrows, 0.22 s);
/// every world tick after, a valid target (the area's class, stageJ pvp-spells SPEC §2.6: enemy the attackable mobs, friendall the owner and
/// its Friends, all and ground everyone but players protected from the owner, self the owner) that is inside and was not inside at the
/// last tick gets the effect spell applied (when its own class takes the unit's kind and one of its nodes acts on it, <see cref="SpellCasts.Reaches"/>)
/// (counter 0, the cast's Ap; at most once per target with
/// applyeffectonlyoncepertarget), its hit batch ForcedMovement → ActiveSpellEffectsUpdate → CastHits {0 target, 1 [owner…],
/// 2 [effect, the spells it applies…], 3 [1…], 4 [0…]} → HealthUpdate, or CastHit {3 2} when a spell immunity blocks it
/// (FIREWALL re-entries within 3 s). removeonleave takes the effect spell off a target that leaves. The area leaves at its end,
/// in the tick its maxeffectareatargets-th target is hit with deletewhenmaxtargetshit (SEARING_FLAME), with its channel
/// (linktochanneling) and at its owner's knockdown (removeoncasterdeath). Static: no UpdateSpellEffectArea (114).
/// </summary>
public static class SpellAreas
{
    private sealed record AreaSpawn : ClusterObject;

    private static int _spawns;

    /// <summary>
    /// The area of node <paramref name="node"/> (client index <paramref name="index"/>) of <paramref name="spell"/> in the hit
    /// <paramref name="c"/>: origin the caster (position="atcaster") or the target point, direction castdirection (caster → aim),
    /// casterrotation (its facing), targetrotation (the target's; <see cref="Rotation"/>); time × 1000 ms from the hit. A spell aimed with
    /// targetingtype="positionthenrotation" (SKULLCURSE, FIREPHOENIX, FROST_LANCE, ICESTORM2, SPIRITANIMAL) puts every area of its own on the
    /// place the player picked, turned from there to the aim, whatever the node says (the client's dw.a 0x1808cce10; spell-check SPEC §2.16).
    /// </summary>
    public static SpellArea? Create(SpellCasts.SpellContext c, SpellTemplate spell, XElement node, int index)
    {
        var world = c.Caster.World;
        var map = c.Map;
        if (map.Grid is null || c.Caster.Map != map) return null;
        var castEnd = c.CastEnd > 0 ? c.CastEnd : c.Ticks;
        var caster = c.Stand?.At ?? (c.Caster.IsBot
            ? SpellMovement.PositionOf(c.Caster, castEnd)
            : c.Caster.PositionAt(DateTime.UtcNow + TimeSpan.FromTicks(castEnd - world.GameNow)));
        var aim = c.Point;
        var placed = spell == c.Root ? c.Place : null;
        var origin = placed ?? ((string?)node.Attribute("position") == "atcaster" ? caster : aim);
        var yaw = placed is { } place ? AI.MotionMaster.Facing(place, aim)
            : Rotation(node, caster, c.Stand?.Yaw ?? c.Caster.Facing, aim, c.Target switch { Mob m => m.Direction, Player q => q.Facing, _ => 0f });
        var effectName = (string?)node.Attribute("effect");
        var effect = effectName is null or "NONE" ? null : world.Spells?.Template(effectName);
        if (effect is null && effectName is not (null or "NONE"))
            Combat.LogOnce("spell:" + effectName, $"spell {effectName} of {spell.Name}'s area is not in spells.xml: the area applies nothing");
        var shapes = Nodes(node).ToList();
        var ends = new Ends(caster, c.Target is { } at ? SpellMovement.PositionOf(at, c.Ticks) : aim);
        var seconds = SpellTemplate.Float(node, "time");
        var firstHitDelay = FirstHitDelay(effect, node);
        var area = new SpellArea(world.ObjectIds.Next(), new AreaSpawn
        {
            Key = new SpawnKey(map.Cluster, "area", _spawns++), Tile = "", Position = origin, Component = new XElement("spelleffectarea"),
        })
        {
            Owner = c.Caster, Holder = spell, Index = (byte)index, Node = node, Effect = effect, Origin = origin, Shapes = shapes,
            Reach = ReachOf(node, shapes, origin, ends), Ends = ends, Swept = c.Ticks,
            Yaw = (float)Math.Round(yaw, 3), Start = c.Ticks, End = c.Ticks + SpellCasts.Seconds(seconds), Counter = c.CounterOf(spell),
            Parent = spell == c.Root ? (byte)0 : c.Counter, CastDirection = c.Direction, Ap = c.AbilityPower,
            CcAp = c.CcAbilityPower, Channel = SpellTemplate.Bool(node, "linktochanneling") ? c.Channel : null,
            FirstHit = c.Ticks + SpellCasts.Seconds(firstHitDelay),
            UsesTargetCircle = node.Attribute("skillshotindicatormin") is not null || node.Attribute("skillshotindicatormax") is not null,
        };
        map.AddObject(area);
        world.Modules.AreaCreated(area); // the modules' Spells.OnAreaCreate
        Log.Debug("combat", string.Create(CultureInfo.InvariantCulture,
            $"'{c.Caster.Character.Name}' {spell}: area #{area.Id} [{index}] at ({origin.X:0.##}, {origin.Y:0.##}) facing {area.Yaw:0.#} for {seconds:0.##} s"));
        if (area.FirstHit <= c.Ticks) Tick(world, area);
        else map.Timers.At(world.ClockAt(area.FirstHit), () => Tick(world, area));
        return area;
    }

    /// <summary>
    /// The delay before an area effect acts when the area starts a visible projectile: the client's effect spell has an
    /// OnSpellHit spellvfx timeoffset (MULTISHOT2_EFFECT 0.22 s). Areas without their own SpellEffectAreaInit visual keep the
    /// immediate first tick.
    /// </summary>
    private static double FirstHitDelay(SpellTemplate? effect, XElement area)
    {
        if (effect is null || !area.DescendantsAndSelf().Any(e =>
                e.Name.LocalName == "spellvfx" && (string?)e.Attribute("event") == "SpellEffectAreaInit"))
            return 0;
        return effect.OnSpellHitTimeOffset;
    }

    /// <summary>One tick of <paramref name="area"/>: its end, else the next tick, then the targets that entered and left.</summary>
    private static void Tick(World world, SpellArea area)
    {
        if (area.Gone || area.Map is not { } map) return;
        var now = world.GameNow;
        if (area.Owner.Map != map || (area.End > area.Start && now >= area.End) || area.Channel is { Over: true })
        {
            Remove(area);
            return;
        }
        var node = area.Node;
        if (Collides(node))
        {
            var struck = Struck(world, map, area.Shapes, area.Origin, area.Yaw, area.Start, area.Swept, now, area.Ends);
            area.Swept = now;
            if (struck is { } wall)
            {
                // The effect first: it may look for its area (ICEROCK_COLLISION_EFFECT takes ICEROCK_EXPLODE's off itself).
                if (world.Spells?.Template((string?)node.Attribute("landscapecollisioneffect")) is { } burst)
                    SpellCasts.Execute(new SpellCasts.SpellContext(area.Owner, map, area.Holder, 0, area.Ap, null, wall, now)
                        { CcAbilityPower = area.CcAp, Source = wall, Direction = area.CastDirection, Depth = 1 }, burst);
                Remove(area);
                return;
            }
        }
        var once = SpellTemplate.Bool(node, "applyeffectonlyoncepertarget");
        var max = (int)SpellTemplate.Float(node, "maxeffectareatargets");
        var inside = new Dictionary<long, SpellTemplate?>();
        // The next tick first: an effect that throws (the timer catches it) must not leave an area that never leaves.
        var next = world.Clock.Now + world.Config.TickTime;
        if (area.End > area.Start) next = TimeSpan.FromTicks(Math.Min(next.Ticks, world.ClockAt(area.End).Ticks));
        map.Timers.At(next, () => Tick(world, area));
        // A list first: a kill drops loot onto the map (and an effect may make objects) while the effects run.
        bool There(IUnit unit, out SpellTemplate? acts)
        {
            acts = area.Effect;
            if (unit.Map != map || unit is Mob { Attackable: false }
                || !Inside(area.Shapes, area.Reach, area.Origin, area.Yaw, area.Start, SpellMovement.PositionOf(unit, now), HitRadius(area, unit, world), now, area.Ends, out var shape)) return false;
            if (shape?.Override is { } other) acts = Other(world, other);
            return true;
        }
        bool Takes(SpellTemplate acts, IUnit unit) => SpellTargets.Kind(acts, unit) && (unit == area.Owner || SpellCasts.Reaches(area.Owner, acts, unit, now));
        var candidates = Candidates(area, map, now).ToList();
        TargetCount? reached = null; // those the area acts on now, counted at its first hit of the tick
        foreach (var unit in candidates)
        {
            if (!There(unit, out var acts)) continue;
            inside[unit.Id] = acts;
            if (acts is not { } effect) continue;
            // A unit in a shape of another spell than before has come into that one (overridespell, spell-check SPEC §2.15).
            if ((area.InsideLast.TryGetValue(unit.Id, out var was) && was == effect && !unit.Effects.Reclaim(effect, area.Owner.Id))
                || (once && area.Applied.Contains(unit.Id)) || (max > 0 && area.Hits >= max)) continue;
            // Nothing of the effect acts on this unit (its kind; for a unit but the owner, its nodes' classes, SpellCasts.Reaches): no hit, no
            // CastHits, not one of maxeffectareatargets. The owner keeps the reading of before (its radius nodes act around it).
            if (!Takes(effect, unit)) continue;
            area.Applied.Add(unit.Id);
            reached ??= AoeEscalation.OfArea(node, candidates.Count(u => There(u, out var on) && on is not null && Takes(on, u)));
            if (!SpellEffects.Immune(unit, effect, now) && unit is not Mob { Immune: true }) area.Hits++;
            var target = unit == area.Owner ? null : unit;
            SpellCasts.Execute(new SpellCasts.SpellContext(area.Owner, map, area.Holder, 0, area.Ap, target, target is null ? area.Origin : SpellMovement.PositionOf(target, now), now)
            {
                CcAbilityPower = area.CcAp, Source = area.Origin, Direction = area.CastDirection, FromArea = true, Depth = 1, Channel = area.Channel, Reached = reached.Value,
            }, effect);
            if (area.Gone) return;
        }
        if (SpellTemplate.Bool(node, "removeonleave", true)) // true without one (the client's bm3.oh; spell-check SPEC §2.2)
            foreach (var (id, left) in area.InsideLast)
            {
                if (left is null || inside.TryGetValue(id, out var still) && still == left) continue;
                IUnit? unit = map.Objects.GetValueOrDefault(id) as Mob;
                unit ??= map.FindPlayer(id); // the owner or a Friend (a bot too)
                if (unit is null || !SpellEffects.Remove(world, unit, s => s.Spell == left && s.Caster == area.Owner.Id)) continue;
                SpellEffects.Send(world, unit);
                SpellEffects.Refresh(world, unit);
            }
        if (world.Modules.WantsAreaTick(area)) world.Modules.AreaTicked(area, inside.Keys); // the modules' Spells.OnAreaTick
        area.InsideLast.Clear();
        foreach (var (id, with) in inside) area.InsideLast[id] = with;
        if (max > 0 && area.Hits >= max && SpellTemplate.Bool(node, "deletewhenmaxtargetshit")) Remove(area);
    }

    /// <summary>
    /// Who an area may hit (stageJ pvp-spells SPEC §2.6): the mobs, players and bots near it that match its class for the owner
    /// (<see cref="SpellTargets.Effect"/>; target absent = enemy). A ground area (SPIRITANIMAL's heal; MIGHTYSWING's damage wave, whose
    /// nested shape nodes <see cref="Nodes"/> does not read yet) hits whoever its effect spell's nodes take, read as all [inference: the
    /// client's table has Ground false, but these areas carry their effect to units].
    /// </summary>
    private static IEnumerable<IUnit> Candidates(SpellArea area, Map map, long now)
    {
        var cls = SpellTargets.Parse((string?)area.Node.Attribute("target") ?? "enemy");
        if (cls == SpellTargets.Cls.None) cls = SpellTargets.Cls.Enemy;
        if (cls == SpellTargets.Cls.Ground) cls = SpellTargets.Cls.All;
        // JUMPSHOT2's area is "self" and its effect's nodes are all "enemy", and its text has it hit "all enemies": the effect picks them.
        if (cls == SpellTargets.Cls.Self && area.Effect is { } effect && effect.Effects.Select(e => (string?)e.Attribute("target")).All(t => t is not (null or "self"))) cls = SpellTargets.Cls.All;
        var owner = area.Owner;
        foreach (var m in map.Objects.Values.OfType<Mob>())
            if (Vector2.Distance(m.Position, area.Origin) <= area.Reach + HitRadius(area, m, owner.World) + 1 // + 1: one on its way
                && SpellTargets.Effect(cls, SpellTargets.Of(owner, m, now))) yield return m;
        var reach = area.Reach + owner.World.CollisionRadius + 1;
        foreach (var q in map.Characters)
            if (Vector2.Distance(SpellMovement.PositionOf(q, now), area.Origin) <= reach && SpellTargets.Effect(cls, SpellTargets.Of(owner, q, now))) yield return q;
    }

    /// <summary>Takes <paramref name="area"/> off its map: a Leave to every client that knows it.</summary>
    public static void Remove(SpellArea area)
    {
        if (area.Gone) return;
        area.Gone = true;
        area.Map?.RemoveObject(area);
        Log.Debug("combat", $"area #{area.Id} of {area.Holder} left");
    }

    /// <summary>
    /// removespelleffectareasinarea spell removeradius ownedby (stageD effects batch 3; MOUNTSPELL_BEHEMOTH_STICKY_BARREL takes its own
    /// older barrels off): every area of <c>spell</c> (any without one) whose origin lies within removeradius of <paramref name="center"/>
    /// leaves; ownedby friendly = the players' areas, enemy = the mobs', all both. Returns how many left.
    /// </summary>
    public static int RemoveInArea(Player caster, Map map, Vector2 center, XElement node)
    {
        var name = (string?)node.Attribute("spell");
        var radius = SpellTemplate.Float(node, "removeradius");
        var owned = (string?)node.Attribute("ownedby") ?? "all";
        bool Fits(SpellTemplate holder, Vector2 origin) => (name is null || holder.Name == name) && Vector2.Distance(origin, center) <= radius;
        var n = 0;
        if (owned is "friendly" or "all")
            foreach (var area in map.Objects.Values.OfType<SpellArea>().Where(a => !a.Gone && Fits(a.Holder, a.Origin)).ToList())
            {
                Remove(area);
                n++;
            }
        if (owned is "enemy" or "all")
            foreach (var area in map.Objects.Values.OfType<MobArea>().Where(a => !a.Gone && Fits(a.Holder, a.Origin)).ToList())
            {
                MobCasts.Remove(area);
                n++;
            }
        if (n > 0) Log.Debug("combat", $"'{caster.Character.Name}' removed {n} area(s) of {name ?? "any spell"}");
        return n;
    }

    /// <summary>
    /// Whether an area of <paramref name="holder"/> with node <paramref name="node"/> fits a batch-3 removal's filters: <paramref name="spell"/>
    /// names its holding spell (null = any) and <paramref name="tags"/> its areatag (comma-separated; null = any).
    /// </summary>
    internal static bool Fits(SpellTemplate holder, XElement node, string? spell, string? tags) =>
        (spell is null || holder.Name == spell)
        && (tags is null || ((string?)node.Attribute("areatag") is { } tag && tags.Split(',', StringSplitOptions.TrimEntries).Contains(tag)));

    /// <summary>
    /// removespelleffectareasoftarget spell areatags target="self" (stageD effects batch 3; FLAME_ORB_COLLISION_EFFECT, AFTER_IMAGE_REMOVE,
    /// SHAPESHIFT_WEREWOLF_TO_HUMAN): every area of <paramref name="owner"/> whose holding spell and areatag fit leaves. Returns how many.
    /// </summary>
    public static int RemoveOf(Player owner, string? spell, string? tags)
    {
        if (owner.Map is not { } map) return 0;
        var gone = map.Objects.Values.OfType<SpellArea>().Where(a => a.Owner == owner && !a.Gone && Fits(a.Holder, a.Node, spell, tags)).ToList();
        foreach (var area in gone) Remove(area);
        return gone.Count;
    }

    /// <summary>
    /// removespelleffectareasaffectingtarget spell ownedby="caster" effectarearadius maxareasremoved (stageD effects batch 3): the areas of
    /// <paramref name="caster"/> (holding spell <c>spell</c>, any without one) that touch <paramref name="target"/> (its position with
    /// effectarearadius + its collision radius) leave, at most maxareasremoved (0 = all). Returns how many.
    /// </summary>
    public static int RemoveAffecting(Player caster, IUnit target, XElement node)
    {
        if (caster.Map is not { } map) return 0;
        var now = caster.World.GameNow;
        var at = SpellMovement.PositionOf(target, now);
        var radius = SpellTemplate.Float(node, "effectarearadius") + (target is Mob m ? m.Template.CollisionRadius : 0);
        var max = (int)SpellTemplate.Float(node, "maxareasremoved");
        var gone = map.Objects.Values.OfType<SpellArea>()
            .Where(a => a.Owner == caster && !a.Gone && Fits(a.Holder, a.Node, (string?)node.Attribute("spell"), null) && Inside(a, at, radius, now))
            .Take(max > 0 ? max : int.MaxValue).ToList();
        foreach (var area in gone) Remove(area);
        return gone.Count;
    }

    /// <summary>The areas of <paramref name="owner"/> on its map that end with it (removeoncasterdeath; its knockdown) or with <paramref name="channel"/>.</summary>
    public static void OwnerGone(Player owner, SpellCasts.ChannelState? channel = null)
    {
        if (owner.Map is not { } map) return;
        foreach (var area in map.Objects.Values.OfType<SpellArea>().Where(a => a.Owner == owner).ToList())
            if (channel is null ? SpellTemplate.Bool(area.Node, "removeoncasterdeath") || area.Channel is not null : area.Channel == channel)
                Remove(area);
    }

    // ---- aura (SPEC §3.5) ----

    /// <summary>
    /// An aura sub-effect of <paramref name="entry"/> on <paramref name="unit"/> (the caster itself, or a hostile/other carrier such as
    /// ARCANE_METEOR_EFFECT): while it is in force, every world tick each unit within auraradius (+ its collision radius) of the carrier's
    /// current position (on its dash path) that matches the class of the aura's spell (stageJ pvp-spells SPEC §2.6: its spell-level target;
    /// enemy, all and none the attackable mobs, friendall the owner and its Friends, as MOUNTSPELL_CHARIOT_DEFENSESTATION) and has just come in gets
    /// the aura's spell, with the original caster's AP and target relations (at most once per target with applyeffectonlyoncepertarget, at most maxauratargets). A
    /// re-application starts it anew.
    /// </summary>
    public static void Aura(SpellCasts.SpellContext c, ActiveSpell entry, SubEffect sub, IUnit unit)
    {
        var node = sub.Node;
        if (unit.Map is not { } map || unit is Player { Combat.Down: not null } || unit is Mob { Dead: true }) return;
        if (map.FindPlayer(entry.Caster) is not { } caster || caster.Map != map) return;
        var world = caster.World;
        if (world.Spells?.Template((string?)node.Attribute("spell")) is not { } spell)
        {
            Combat.LogOnce("spell:" + (string?)node.Attribute("spell"), $"aura spell {(string?)node.Attribute("spell")} of {entry.Spell.Name} is not in spells.xml");
            return;
        }
        var generation = ++sub.Generation;
        var radius = SpellTemplate.Float(node, "auraradius");
        var once = SpellTemplate.Bool(node, "applyeffectonlyoncepertarget");
        var removeOnLeave = SpellTemplate.Bool(node, "removeonleave", true); // the client's defaults (bjx.oh): true and 25 (spell-check SPEC §2.2)
        var max = (int)SpellTemplate.Float(node, "maxauratargets", 25);
        var applied = new HashSet<long>();
        var last = new HashSet<long>();
        // A spell-level all only says "wherever it is applied" (SPEC §1.3): the auras of class all (DASHDMG_EFFECT, QS_SLOWROPE, SPINNING_SMASH)
        // act on enemies, so they scan the attackable mobs as before; the owner is not its own target (DASHDMG_EFFECT's self node would
        // take SPIRITSPEAR_PENALTY off on every dash). A friend class (the mount auras, DUAL_NATURE) keeps the owner and its Friends.
        var cls = SpellTargets.Parse(spell.Target);
        if (cls is SpellTargets.Cls.None or SpellTargets.Cls.All) cls = SpellTargets.Cls.Enemy;
        void Tick()
        {
            var now = world.GameNow;
            if (unit.Map != map || unit is Player { Combat.Down: not null } || unit is Mob { Dead: true }
                || sub.Generation != generation || !unit.Effects.Contains(entry) || !entry.On(sub, now)) return;
            var here = SpellMovement.PositionOf(unit, now);
            var inside = new HashSet<long>();
            IEnumerable<(IUnit Unit, Vector2 At, float Radius)> near = [
                .. map.Objects.Values.OfType<Mob>().Select(m => ((IUnit)m, m.Position, m.Template.CollisionRadius)),
                .. map.Characters.Select(q => ((IUnit)q, SpellMovement.PositionOf(q, now), world.CollisionRadius))];
            foreach (var (u, at, size) in near.ToList())
            {
                if (Vector2.Distance(here, at) > radius + size || !SpellTargets.Effect(cls, SpellTargets.Of(caster, u, now))) continue;
                inside.Add(u.Id);
                if ((last.Contains(u.Id) && !u.Effects.Reclaim(spell, caster.Id)) || (once && applied.Contains(u.Id)) || (max > 0 && applied.Count >= max)) continue;
                applied.Add(u.Id);
                var target = u == caster ? null : u;
                SpellCasts.Execute(new SpellCasts.SpellContext(caster, map, entry.Spell, 0, entry.Ap, target, at, now)
                    { CcAbilityPower = entry.CcAp, Source = here, Direction = c.Direction, Depth = c.Depth + 1 }, spell);
            }
            if (removeOnLeave)
                foreach (var id in last.Except(inside))
                {
                    var left = map.Objects.GetValueOrDefault(id) as IUnit ?? map.Characters.FirstOrDefault(q => q.Id == id);
                    if (left is not null && SpellEffects.Remove(world, left, s => s.Spell == spell && s.Caster == caster.Id))
                        SpellEffects.Send(world, left);
                }
            last = inside;
            map.Timers.At(world.Clock.Now + world.Config.TickTime, Tick);
        }
        Tick();
    }

    // ---- shapes ----

    /// <summary>The ends of a positionnode's way besides the area's own place: where the caster and the target were (the client's dk).</summary>
    public readonly record struct Ends(Vector2 Caster, Vector2 Target)
    {
        internal Vector2 Of(string? name, Vector2 area) => name?.ToLowerInvariant() switch { "areaposition" => area, "casterposition" => Caster, _ => Target };
    }

    /// <summary>
    /// A &lt;positionnode&gt; (CRYSTAL_DAGGER_BLADE_RING_RECALL's six daggers): its place runs from startposition + its offset to targetposition +
    /// its offset, there after targetreachedat seconds (without one: the area's time); the offsets are turned with the area (the client's dt.dl
    /// 0x1808c9050, d2 0x1808c8b10; spell-check SPEC §2.15).
    /// </summary>
    public sealed record Way(string? From, string? To, double Reached, Curve FromDistance, Curve FromAngle, Curve ToDistance, Curve ToAngle)
    {
        internal Vector2 At(Vector2 origin, float yaw, double seconds, Ends ends) =>
            Vector2.Lerp(ends.Of(From, origin) + SpellMovement.Facing(yaw + (float)FromAngle.At(seconds)) * (float)FromDistance.At(seconds),
                ends.Of(To, origin) + SpellMovement.Facing(yaw + (float)ToAngle.At(seconds)) * (float)ToDistance.At(seconds),
                Reached > 0 ? (float)Math.Clamp(seconds / Reached, 0, 1) : 1);

        internal float Reach => (float)Math.Max(FromDistance.Far, ToDistance.Far);
    }

    /// <summary>
    /// One &lt;node angle distance&gt; of an &lt;area&gt;&lt;shape&gt; with its circle (Radius), rectangle (Width across × Height
    /// along) or arc (Opening, Inner, Outer); Kind null = none. Every number is a curve over the area's time, the node's angle too (the turning
    /// lasers of the Avalonian bosses; spell-check SPEC §2.15). Reach: how far from the origin it reaches at most.
    /// </summary>
    public sealed record ShapeNode(Curve Angle, Curve Distance, string? Kind, Curve Radius, Curve Width, Curve Height, Curve Opening, Curve Inner, Curve Outer)
    {
        public ShapeNode? Parent { get; init; }

        /// <summary>A positionnode's way; null for a plain node.</summary>
        public Way? Way { get; init; }

        /// <summary>overridespell: the spell this shape applies instead of the area's effect ("NONE" = nothing); null = the area's own.</summary>
        public string? Override { get; init; }

        /// <summary>overridespellpriority: of the shapes a unit stands in the highest counts, the first in the document of equal ones [infer].</summary>
        public int Priority { get; init; }

        /// <summary>Whether a positionnode moves it.</summary>
        public bool Travels => Way is not null || Parent is { Travels: true };

        /// <summary>Whether its centre moves.</summary>
        public bool Moves => Travels || Distance.Keys.Count > 1 || Parent is { Moves: true };

        private float OffsetReach => (float)Distance.Far + (Way?.Reach ?? 0) + (Parent?.OffsetReach ?? 0);

        public float Reach => OffsetReach + (Kind switch
        {
            "circle" => (float)Radius.Max,
            "rectangle" => new Vector2((float)Width.Max, (float)Height.Max).Length() / 2,
            "arc" => (float)Outer.Max,
            _ => 0f,
        });

        public (Vector2 Center, float Yaw) Frame(Vector2 origin, float direction, double seconds, Ends ends = default)
        {
            var (center, yaw) = Parent?.Frame(origin, direction, seconds, ends) ?? (origin, direction);
            if (Way is { } way) center = way.At(center, yaw, seconds, ends);
            yaw += (float)Angle.At(seconds);
            return (center + SpellMovement.Facing(yaw) * (float)Distance.At(seconds), yaw);
        }
    }

    /// <summary>
    /// The direction of an area (rotation; the client's bm3.SEARotation): castdirection caster → aim, targetrotation the target's, inworldrotation
    /// its worldrotation, casterrotation the caster's — and without one the caster's too, read as the way it casts since it turns to its aim
    /// (126 recorded areas: MOB_UNDEAD_MAGE_AOE_SLOW, PASSIVE_CAPE_DEMON_AREA and AMBUSH at the target carry a direction without a rotation; spell-check SPEC §2.16).
    /// </summary>
    internal static float Rotation(XElement node, Vector2 caster, float facing, Vector2 aim, float target) => (string?)node.Attribute("rotation") switch
    {
        "casterrotation" => facing,
        "targetrotation" => target,
        "inworldrotation" => SpellTemplate.Float(node, "worldrotation"),
        _ => Vector2.DistanceSquared(caster, aim) > 1e-4f ? AI.MotionMaster.Facing(caster, aim) : facing,
    };

    /// <summary>How far from its origin an area reaches at most: its shapes, a positionnode's ends counted; without shapes its effectarearadius.</summary>
    internal static float ReachOf(XElement node, IReadOnlyList<ShapeNode> shapes, Vector2 origin, Ends ends) =>
        shapes.Count == 0 ? SpellTemplate.Float(node, "effectarearadius")
            : shapes.Max(n => n.Reach) + (shapes.Any(n => n.Travels) ? Math.Max(Vector2.Distance(origin, ends.Caster), Vector2.Distance(origin, ends.Target)) : 0);

    /// <summary>The spell an overridespell names; null for "NONE" (logged once and null when spells.xml has none).</summary>
    internal static SpellTemplate? Other(World world, string name)
    {
        if (name.Equals("NONE", StringComparison.OrdinalIgnoreCase)) return null;
        var spell = world.Spells?.Template(name);
        if (spell is null) Combat.LogOnce("spell:" + name, $"overridespell {name} is not in spells.xml: its shape applies nothing");
        return spell;
    }

    /// <summary>removeonlandscapecollision="true" (ICEROCK_EXPLODE, MAGMASPHERE, TREETRUNKS; the mobs' bolts): the area ends where it runs into the landscape.</summary>
    internal static bool Collides(XElement node) => SpellTemplate.Bool(node, "removeonlandscapecollision");

    /// <summary>
    /// Where the centre of a moving shape ran into ground a tile blocks between <paramref name="from"/> and <paramref name="now"/> (at the start
    /// from the origin on); null = nowhere, or the map has no grid (spell-check SPEC §2.17). A centre that is in such a cell already does not count:
    /// a caster right by a wall.
    /// </summary>
    internal static Vector2? Struck(World world, Map map, IReadOnlyList<ShapeNode> shapes, Vector2 origin, float yaw, long start, long from, long now, Ends ends)
    {
        if (AI.MobNav.Grid(world, map) is not { } grid) return null;
        double T(long ticks) => Math.Max(0, (ticks - start) / (double)TimeSpan.TicksPerSecond);
        foreach (var n in shapes)
        {
            if (!n.Moves) continue;
            var a = now <= start ? origin : n.Frame(origin, yaw, T(from), ends).Center;
            var b = n.Frame(origin, yaw, T(now), ends).Center;
            if (grid.Open(a) && grid.Ray(a, b, out var hit)) return hit;
        }
        return null;
    }

    /// <summary>
    /// The leaf shapes of a spelleffectarea node (also the mobs' areas, <see cref="MobCasts"/>), retaining nested node transforms.
    /// A shape without a node (AOE_SLOW, BLIZZARD) is at the origin. An attribute that is missing is 0, as the client's: an arc without an
    /// angle holds nobody (six mob areas that apply nothing).
    /// </summary>
    public static IEnumerable<ShapeNode> Nodes(XElement node)
    {
        var seconds = SpellTemplate.Float(node, "time");
        return node.Element("area")?.Element("shape") is { } shape ? Walk(shape, null) : [];

        IEnumerable<ShapeNode> Walk(XElement element, ShapeNode? parent)
        {
            Curve Read(XElement e, string name) => Curve.Of((string?)e.Attribute(name), seconds);
            var other = (string?)element.Attribute("overridespell") is { Length: > 0 } named ? named : null;
            var frame = new ShapeNode(Read(element, "angle"), Read(element, "distance"), null, Curve.Zero, Curve.Zero, Curve.Zero, Curve.Zero, Curve.Zero, Curve.Zero)
            {
                Parent = parent, Override = other ?? parent?.Override,
                Priority = other is null ? parent?.Priority ?? 0 : (int)SpellTemplate.Float(element, "overridespellpriority"),
                Way = element.Name.LocalName != "positionnode" ? null
                    : new Way((string?)element.Attribute("startposition"), (string?)element.Attribute("targetposition"),
                        SpellTemplate.Float(element, "targetreachedat", -1) is > 0 and var at ? at : seconds,
                        Read(element, "startoffsetdistance"), Read(element, "startoffsetangle"), Read(element, "targetoffsetdistance"), Read(element, "targetoffsetangle")),
            };
            foreach (var child in element.Elements())
            {
                if (child.Name.LocalName is "node" or "positionnode")
                {
                    foreach (var nested in Walk(child, frame)) yield return nested;
                }
                else if (child.Name.LocalName is "circle" or "rectangle" or "arc")
                    yield return frame with
                    {
                        Kind = child.Name.LocalName, Radius = Read(child, "radius"), Width = Read(child, "width"), Height = Read(child, "height"),
                        Opening = Read(child, "angle"), Inner = Read(child, "innerradius"), Outer = Read(child, "outerradius"),
                    };
            }
        }
    }

    /// <summary>
    /// Whether a unit at <paramref name="at"/> with <paramref name="radius"/> (its collision radius) touches the area at
    /// <paramref name="now"/>: inside any node shape (SPEC §4), each placed at the origin + its distance along direction + its
    /// angle and turned the same way: circle radius, rectangle width (across) × height (along), arc angle (its full opening)
    /// between innerradius and outerradius. An area without shapes: a circle of effectarearadius at the origin. Animated values
    /// ("A 0:0.5; 0.6:16.5") are read at the time since the start.
    /// </summary>
    public static bool Inside(SpellArea area, Vector2 at, float radius, long now) =>
        Inside(area.Shapes, area.Reach, area.Origin, area.Yaw, area.Start, at, radius, now, area.Ends, out _);

    /// <summary>The same for shapes without a positionnode.</summary>
    public static bool Inside(IReadOnlyList<ShapeNode> shapes, float reach, Vector2 origin, float direction, long start, Vector2 at, float radius, long now) =>
        Inside(shapes, reach, origin, direction, start, at, radius, now, default, out _);

    private static float HitRadius(SpellArea area, IUnit unit, World world) =>
        unit is Mob mob ? area.UsesTargetCircle ? mob.Template.TargetRadius : mob.Template.CollisionRadius : world.CollisionRadius;

    /// <summary>
    /// <see cref="Inside(SpellArea, Vector2, float, long)"/> for any area: its shapes, reach, origin, direction, start and a positionnode's ends;
    /// <paramref name="shape"/>: the one that holds the unit (of the highest <see cref="ShapeNode.Priority"/>, the first of equal ones; null without
    /// shapes). The client's own tests (dv.aa 0x1808c97c0, dr.dq 0x180864340, dp.dq, dq.dq, dn.dq 0x180860b70; spell-check SPEC §2.15): a shape
    /// without a size touches nothing (AOE_SLOW_EFFECT's "A 0:0;1.69:0;1.7:4", FROST_ULTIMATE's crystal before 1.01 s), a unit's circle touches a
    /// rectangle or an arc at its nearest point.
    /// </summary>
    public static bool Inside(IReadOnlyList<ShapeNode> shapes, float reach, Vector2 origin, float direction, long start, Vector2 at, float radius, long now,
        Ends ends, out ShapeNode? shape)
    {
        shape = null;
        if (shapes.Count == 0) return Vector2.Distance(at, origin) <= reach + radius;
        var t = Math.Max(0, (now - start) / (double)TimeSpan.TicksPerSecond);
        foreach (var n in shapes)
            if ((shape is null || n.Priority > shape.Priority) && Touches(n, origin, direction, t, at, radius, ends)) shape = n;
        return shape is not null;
    }

    private static bool Touches(ShapeNode n, Vector2 origin, float direction, double t, Vector2 at, float radius, Ends ends)
    {
        var (center, yaw) = n.Frame(origin, direction, t, ends);
        var along = SpellMovement.Facing(yaw);
        var d = at - center;
        switch (n.Kind)
        {
            case "circle":
                return n.Radius.At(t) is > 0 and var size && d.Length() <= size + radius;
            case "rectangle":
                if (n.Width.At(t) is not (> 0 and var width) || n.Height.At(t) is not (> 0 and var height)) return false;
                var ahead = Math.Max(0, Math.Abs(Vector2.Dot(d, along)) - height / 2);
                var aside = Math.Max(0, Math.Abs(Vector2.Dot(d, new Vector2(along.Y, -along.X))) - width / 2);
                return ahead * ahead + aside * aside <= radius * radius;
            case "arc":
                if (n.Opening.At(t) is not (> 0 and var opening) || n.Outer.At(t) is not (> 0 and var outer)) return false;
                var inner = n.Inner.At(t);
                var length = d.Length();
                if (length > outer + radius || length < inner - radius) return false;
                if (length < 0.01f || opening >= 360
                    || Math.Acos(Math.Clamp(Vector2.Dot(d / length, along), -1, 1)) * 180 / Math.PI <= opening / 2) return true;
                foreach (var side in (ReadOnlySpan<double>)[-opening / 2, opening / 2])
                {
                    var edge = SpellMovement.Facing(yaw + (float)side);
                    var on = Vector2.Dot(d, edge);
                    if (on > -radius && Vector2.Distance(d, edge * (float)Math.Min(Math.Max(on, inner), outer)) < radius) return true;
                }
                return false;
            default:
                return false;
        }
    }

    /// <summary>How a curve runs between two keys: S smooth (ease in and out), C the value before until the next key, else in a line (a7s.dv 0x180945560).</summary>
    public enum Easing { Linear, Smooth, Step }

    /// <summary>
    /// A number of a shape over its area's time, as the client reads it (dj.a0 0x18085cde0; spell-check SPEC §2.15): a constant, a start-end range over
    /// the area's whole time, or time:value keys — in seconds with a leading A, without it in fractions of the area's time (482 curves, none with a time
    /// over 1) — and an S or C after it (<see cref="Easing"/>). Held before the first and after the last key; one with a key that cannot be read is 0.
    /// </summary>
    public sealed record Curve(IReadOnlyList<(double T, double V)> Keys, Easing Easing = Easing.Linear)
    {
        public static readonly Curve Zero = new([(0, 0)]);

        public static Curve Of(string? text, double duration = 1)
        {
            static bool Read(string s, out double v) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v);
            if (string.IsNullOrWhiteSpace(text)) return Zero;
            var body = text.Trim();
            if (Read(body, out var constant)) return new([(0, constant)]);
            if (!body.Contains(':'))
                return body.IndexOf('-', 1) is > 0 and var dash && Read(body[..dash], out var from) && Read(body[(dash + 1)..], out var to)
                    ? new(duration > 0 ? [(0, from), (duration, to)] : [(0, to)]) : Zero;
            var seconds = body[0] == 'A';
            body = body.TrimStart('A').TrimStart();
            var easing = body[0] switch { 'S' => Easing.Smooth, 'C' => Easing.Step, _ => Easing.Linear };
            var keys = new SortedList<double, double>();
            foreach (var part in body.TrimStart('S', 'C', ':', ' ', '\t', '\r', '\n').Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var kv = part.Split(':');
                if (kv.Length != 2 || !Read(kv[0], out var k) || !Read(kv[1], out var v)) return Zero; // MOB_KEEPER_EARTHDAUGHTER_THUNDERSLAM's "1.19;12"
                keys[seconds ? k : k * duration] = v;
            }
            return keys.Count == 0 ? Zero : new([.. keys.Select(k => (k.Key, k.Value))], easing);
        }

        /// <summary>The largest value it takes.</summary>
        public double Max => Keys.Max(k => k.V);

        /// <summary>The furthest it gets from 0.</summary>
        public double Far => Keys.Max(k => Math.Abs(k.V));

        public double At(double t)
        {
            if (t <= Keys[0].T) return Keys[0].V;
            for (var i = 1; i < Keys.Count; i++)
                if (t <= Keys[i].T)
                {
                    var (t0, v0) = Keys[i - 1];
                    var (t1, v1) = Keys[i];
                    if (t == t1 || t1 <= t0) return v1;
                    var u = (t - t0) / (t1 - t0);
                    return Easing switch
                    {
                        Easing.Step => v0,
                        Easing.Smooth => v0 + (v1 - v0) * (u < 0.5 ? 2 * u * u : 1 - 2 * (1 - u) * (1 - u)),
                        _ => v0 + (v1 - v0) * u,
                    };
                }
            return Keys[^1].V;
        }
    }
}
