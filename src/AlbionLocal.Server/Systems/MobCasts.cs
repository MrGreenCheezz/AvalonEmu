using System.Globalization;
using System.Numerics;
using System.Xml.Linq;
using AlbionLocal.Photon;
using AlbionLocal.Server.Data;
using AlbionLocal.Server.Entities;
using AlbionLocal.Server.Protocol;

namespace AlbionLocal.Server.Systems;

/// <summary>What a mob's cast tells its AI (<see cref="AI.BehaviourAI"/>): the node events and the end of the cast or its channel.</summary>
public interface IMobCaster
{
    /// <summary>Spell event <paramref name="name"/> of the cast's node (onCastStart, onCastSuccessful, onCastInterrupted, onChannelingHit; SPEC R9).</summary>
    void OnCastEvent(MobCast cast, string name);

    /// <summary>The cast has finished (CastFinished sent, its channel started if it has one): cooldowns and the stand time.</summary>
    void OnCastFinished(MobCast cast);

    /// <summary>The cast is over: finished without a channel, its channel ended, or interrupted.</summary>
    void OnCastOver(MobCast cast);
}

/// <summary>
/// A mob's cast (stageD mobspells SPEC §3, §4.3): the spell, its AI node and slot, the cast's counter, its target (a player, the
/// mob itself, or none for a ground spell) and point, start and end, the energy it costs, and once it has finished its channel.
/// Touched only under <see cref="World.Sync"/>.
/// </summary>
public sealed class MobCast
{
    public required Mob Caster { get; init; }

    public required SpellTemplate Spell { get; init; }

    public AiSpell? Node { get; init; }

    public byte Slot { get; init; }

    public byte Counter { get; init; }

    /// <summary>The unit it is cast on: a player (enemy spells), the mob (self spells); null for a ground spell.</summary>
    public IUnit? Target { get; init; }

    /// <summary>CastStart key 2: the ground point, else the mob's position.</summary>
    public Vector2 Point { get; init; }

    public bool Ground => Spell.Target == "ground";

    /// <summary>
    /// CastStart / CastSpell key 2: the ground point of a ground spell; left out for a spell at a unit (the captured ghoul bite, HOWL:
    /// key 7 only). Sending the mob's own position there made the client draw the telegraph from the mob towards itself, i.e. along
    /// its stale facing, while the shot flew at the player (stageN spells-bosses, the user's report).
    /// </summary>
    public System.Numerics.Vector2 WirePoint => Ground ? Point : default;

    public long Start { get; init; }

    public long End { get; init; }

    public int Cost { get; init; }

    /// <summary>The mob's abilitypower: the damage and energy scaling, ActiveSpellEffectsUpdate keys 2 and 3.</summary>
    public double Ap { get; init; }

    public IMobCaster? Owner { get; init; }

    /// <summary>CastFinished went out.</summary>
    public bool Finished { get; internal set; }

    /// <summary>Over: no tick, hit or end of it runs any more (it ended, was cancelled, or the mob died or reset).</summary>
    public bool Over { get; internal set; }

    /// <summary>Its channel spell (the next id) and when the channel ends; null without one.</summary>
    public SpellTemplate? Channel { get; internal set; }

    public long? ChannelEnd { get; internal set; }

    /// <summary>The areas linked to its channel (linktochanneling): they leave with it.</summary>
    internal List<MobArea> Areas { get; } = [];

    public override string ToString() => $"{Spell.Name} #{Counter}";
}

/// <summary>
/// The area a mob's spelleffectarea makes (stageD mobspells SPEC §3 NewSpellEffectArea row, §4.4 item 6): as the players'
/// <see cref="SpellArea"/>, with the mob as owner and the players as its targets. Touched only under <see cref="World.Sync"/>.
/// </summary>
public sealed class MobArea(long id, ClusterObject spawn) : WorldObject(id, spawn)
{
    public required Mob Owner { get; init; }

    /// <summary>Key 4: the spell that holds the node (a channel's area: the _CHANNELING spell).</summary>
    public required SpellTemplate Holder { get; init; }

    public required byte Index { get; init; }

    public required XElement Node { get; init; }

    public SpellTemplate? Effect { get; init; }

    public required Vector2 Origin { get; init; }

    public required IReadOnlyList<SpellAreas.ShapeNode> Shapes { get; init; }

    public required float Reach { get; init; }

    /// <summary>The ends of a positionnode's way, as a player's area's (<see cref="SpellArea.Ends"/>).</summary>
    public SpellAreas.Ends Ends { get; init; }

    public required float Yaw { get; init; }

    public required long Start { get; init; }

    /// <summary>Key 7: start + time; a channel's area: its planned end (it leaves with the channel).</summary>
    public required long End { get; init; }

    public required byte Counter { get; init; }

    /// <summary>Key 9, with key 10 true: the counter of the cast whose nested spell holds the node, as a player's (<see cref="SpellArea.Parent"/>); 0 for the cast spell's own.</summary>
    public byte Parent { get; init; }

    /// <summary>The way the cast went (<see cref="MobCasts.MobHit.Direction"/>).</summary>
    public Vector2? CastDirection { get; init; }

    public required double Ap { get; init; }

    /// <summary>The player that instigated the death spell it comes from (<see cref="MobCasts.MobHit.Instigator"/>); null = none.</summary>
    public Player? Instigator { get; init; }

    /// <summary>Whom it looks for, read at its first check.</summary>
    internal SpellTargets.Cls? Class { get; set; }

    /// <summary>The cast whose channel it is linked to; null = not linked.</summary>
    public MobCast? Channel { get; init; }

    internal Dictionary<long, SpellTemplate?> InsideLast { get; } = [];

    internal HashSet<long> Applied { get; } = [];

    internal int Hits { get; set; }

    internal long Swept { get; set; }

    public bool Gone { get; internal set; }

    public override Vector2 Position => Origin;

    public override float Direction => Yaw;

    public override string Kind => "mob spell area";

    public override string TypeName => $"{Holder.Name}[{Index}]";

    public override bool LeaveOnRange => true;

    /// <summary>NewSpellEffectArea (113): 0 id, 1 the mob, 2 centre, 3 direction (left out at 0), 4 holder, 5 index (also 0), 6 start, 7 end, 8 the cast's counter, 9 byte 0.</summary>
    public override IEnumerable<AlbionEvent> BuildCreate(Player viewer)
    {
        yield return new NewSpellEffectAreaEvent
        {
            da6 = Id, da7 = Owner.Id, da8 = Origin, da9 = Yaw, dba = Holder.Id, dbb = Index, dbc = Start, dbd = End, dbe = Counter,
            Extra = Parent == 0 ? new() { [5] = Index, [9] = (byte)0 } : new() { [5] = Index, [9] = Parent, [10] = true },
        };
    }
}

/// <summary>
/// The cast pipeline and effect runner of mob spells (analysis/work/stageD/mobspells/SPEC.md §3, §4.4; ARCHITECTURE.md §6.4),
/// in the captured wire format, the same for every observer: CastStart {0 mob, 1 start, 2 point, 4 end, 5 spell, 6 -1, 7 target
/// (absent for ground spells; the mob for self spells), 8 counter, 9 0}; at the end EnergyUpdate {2 -cost (left out at 0), 3, 4 7,
/// 5 mob, 6 spell}, CastFinished {1 target, 2 spell, 3 slot, 4 counter, 5 start + castingtime; no key 6} and CastSpell {1 target,
/// 2 point, 3 spell, 4 end, 5 hit, 6 counter, 7 0}; the hit hitdelay (+ the projectile's flight) later; a channel's ticks (CastSpell
/// of the _CHANNELING spell, its effects, the self CastHits) while before its end, then ChannelingEnded {1 3, 2 counter}.
/// The effects run as the players' runner does (<see cref="SpellCasts.Execute"/>, stageD effects batch 1, whose list, crowd
/// control, buff scaling and area shapes this shares: <see cref="SpellEffects"/>, <see cref="SpellAreas.Inside(IReadOnlyList{SpellAreas.ShapeNode}, float, Vector2, float, long, Vector2, float, long, SpellAreas.Ends, out SpellAreas.ShapeNode?)"/>),
/// in the mob → player direction: first the timed sub-effects into the lists (ActiveSpellEffectsUpdate), then the CastHits
/// (target, then self), then the instant effects in document order: directattributechange (damage on players through
/// <see cref="Combat.DamagePlayer"/>, heals on the mob; effectarearadius: every player within it, origin 3),
/// attributechangeovertime, applyspell, pulsingspell, removeactivespell / removeactiveeffects, spelleffectarea and aura.
/// Every other tag is a no-op logged once. Touched only under <see cref="World.Sync"/>.
/// </summary>
public static partial class MobCasts
{
    // ---- the cast ----

    /// <summary>The players' and mobs' valid targets: on the map, alive, not knocked down or invulnerable, selectable.</summary>
    public static bool Valid(Player p, Map map, long now) =>
        p.Map == map && !p.Combat.Untouchable && p.Health.At(now) > 0 && !SpellEffects.NotTargetable(p, now);

    /// <summary>
    /// Starts <paramref name="cast"/>: CastStart to the mob's observers; an instant spell finishes at once (the four events in one
    /// batch, SPEC §3), one with a cast time at its end (a map timer).
    /// </summary>
    public static void Start(World world, Map map, MobCast cast)
    {
        var mob = cast.Caster;
        mob.SendAround(new CastStartEvent
        {
            ddn = mob.Id, bwb = cast.Start, bwc = cast.WirePoint, bwe = cast.End, bwf = cast.Spell.Id, bwg = -1, bwh = cast.Ground ? 0 : cast.Target?.Id ?? mob.Id,
            Extra = new() { [8] = cast.Counter, [9] = (byte)0 },
        });
        Log.Debug("ai", $"{mob} casts {cast.Spell} #{cast.Counter}{(cast.Target is { } t && t != mob ? $" on #{t.Id}" : "")}");
        cast.Owner?.OnCastEvent(cast, "onCastStart");
        SpellEffects.Trigger(mob, "CastStarted", cast.Target == mob ? null : cast.Target, cast.Start);
        if (cast.End <= cast.Start)
        {
            Finish(world, map, cast);
            return;
        }
        SpellCasts.At(world, map, cast.End, () =>
        {
            if (!cast.Over && mob.Map == map && !mob.Dead && !mob.Removed) Finish(world, map, cast); // a despawned mob (.mob kill) casts no more
        });
    }

    /// <summary>
    /// The end of <paramref name="cast"/> (SPEC §3): an enemy spell whose target is gone is interrupted (CastCancel {1 true});
    /// otherwise the energy is charged and EnergyUpdate, CastFinished and CastSpell go out, the hit is scheduled and the channel starts.
    /// </summary>
    private static void Finish(World world, Map map, MobCast cast)
    {
        var mob = cast.Caster;
        if (!cast.Ground && cast.Target is Player p && !Valid(p, map, cast.End))
        {
            Cancel(cast, interrupted: true);
            cast.Owner?.OnCastEvent(cast, "onCastInterrupted");
            cast.Owner?.OnCastOver(cast);
            return;
        }
        cast.Finished = true;
        var spell = cast.Spell;
        var energy = Math.Max(0, mob.Energy.At(cast.End) - cast.Cost);
        mob.Energy.Set(energy, Math.Max(cast.End, mob.Energy.Stamp));
        mob.SendAround(new EnergyUpdateEvent { ddn = mob.Id, b5b = cast.End, b5c = -cast.Cost, b5d = energy, b5e = Combat.EnergyCast, b5f = mob.Id, b5g = spell.Id });
        var targetId = cast.Ground ? 0 : cast.Target?.Id ?? mob.Id;
        var aim = cast.Ground ? cast.Point : PositionOf(cast.Target) ?? mob.Position;
        var flight = spell.ProjectileSpeed is { } speed ? Vector2.Distance(mob.Position, aim) / speed : 0;
        var hit = cast.End + SpellCasts.Seconds(spell.HitDelay + flight);
        mob.SendAround(new CastFinishedEvent { ddn = mob.Id, bux = targetId, buy = spell.Id, bu1 = cast.End, Extra = new() { [3] = cast.Slot, [4] = cast.Counter } });
        mob.SendAround(new CastSpellEvent
        {
            ddn = mob.Id, bvw = targetId, bvx = cast.WirePoint, bvy = spell.Id, bvz = cast.End, bv0 = hit, Extra = new() { [6] = cast.Counter, [7] = (short)0 },
        });
        cast.Owner?.OnCastEvent(cast, "onCastSuccessful");
        world.Modules.MobCastDone(mob, spell, cast.Ground ? null : cast.Target, aim); // the modules' Spells.OnCast
        SpellEffects.Trigger(mob, "CastFinished", cast.Target == mob ? null : cast.Target, cast.End); // MOB_DEMON_SORCERER_ATTACK_READY
        SpellCasts.At(world, map, hit, () =>
        {
            if (mob.Map != map || mob.Dead || mob.Removed) return;
            var target = cast.Ground ? null : cast.Target;
            var point = cast.Ground ? cast.Point : PositionOf(target) ?? mob.Position;
            // The modules' Spells.OnBeforeHit (Cancel) and a scripted spell's OnHit (ReplaceEffects), then OnAfterHit.
            var unitsHit = world.Modules.MobBeforeHit(mob, spell, target, point, cast.Ap) ? Execute(new MobHit(mob, map, spell, cast.Counter, cast.Ap, target, point, hit)
                { Cast = cast, Direction = point - mob.Position }, spell) : 0;
            world.Modules.MobHitDone(mob, spell, target, point, unitsHit); // Spells.OnAfterHit
        });
        StartChannel(world, map, cast);
        cast.Owner?.OnCastFinished(cast);
        if (cast.Channel is null)
        {
            cast.Over = true;
            cast.Owner?.OnCastOver(cast);
        }
    }

    /// <summary>
    /// Drops <paramref name="cast"/>: before its end CastCancel {0 mob, 1 true when <paramref name="interrupted"/>, 2 counter, 9 0}
    /// (a reset or death: without key 1, as captured), during its channel ChannelingEnded {1 2} (SPEC §9 Q7: not captured); its
    /// channel's areas leave.
    /// </summary>
    public static void Cancel(MobCast cast, bool interrupted)
    {
        if (cast.Over) return;
        cast.Over = true;
        var mob = cast.Caster;
        if (!cast.Finished) mob.World?.Modules.MobCastCancelled(mob, cast.Spell, cast.Ground ? null : cast.Target, cast.Point, interrupted); // Spells.OnCancel
        if (!cast.Finished) mob.SendAround(new CastCancelEvent { ddn = mob.Id, buo = interrupted, bup = cast.Counter, Extra = new() { [9] = (byte)0 } });
        else if (cast.Channel is not null)
        {
            mob.SendAround(new ChannelingEndedEvent { ddn = mob.Id, bwu = 2, bwv = cast.Counter });
            Unlink(cast);
        }
        foreach (var area in cast.Areas.ToList()) Remove(area);
    }

    /// <summary>
    /// The linktochanneling sub-effects of <paramref name="cast"/>'s channel, on itself and on others, end with it as a player's (89 of the mobs': the blocks and shields, the
    /// flame tornado's invincible mages, the mauler's hold on its victim), the lists sent (mob-spell-check SPEC §2.5).
    /// </summary>
    private static void Unlink(MobCast cast)
    {
        var mob = cast.Caster;
        if (mob.Map is not { } map || mob.World is not { } world) return;
        foreach (var unit in map.Fighters.Cast<IUnit>().Concat(map.Objects.Values.OfType<Mob>().Where(m => m.ExistingEffects is { Count: > 0 })).ToList())
        {
            var changed = false;
            foreach (var entry in unit.Effects.Spells.Where(s => s.Caster == mob.Id && s.Start >= cast.End))
                foreach (var sub in entry.Subs.Where(s => s.Active && SpellTemplate.Bool(s.Node, "linktochanneling")))
                {
                    sub.Active = false;
                    changed = true;
                }
            if (!changed) continue;
            SpellEffects.Send(world, unit);
            SpellEffects.Refresh(world, unit);
        }
    }

    /// <summary>
    /// The channel of a finished cast whose spell has one (MOB_UNDEAD_SOLDIER_CHARGED_FRENZY): channelEnd = end +
    /// initialeffectinterval + (effectcount − 1) × effectinterval; ticks at end + initialeffectinterval + k × effectinterval while
    /// before channelEnd (all 3 captured frenzies had 3 ticks, SPEC §3, Q14), each a CastSpell of the channel spell and its effects;
    /// at channelEnd ChannelingEnded {0 mob, 1 3, 2 counter} with no tick, and its linked areas leave in the same batch.
    /// </summary>
    private static void StartChannel(World world, Map map, MobCast cast)
    {
        if (!cast.Spell.HasChannel || world.Spells?.Template(cast.Spell.Id + 1) is not { Channel: { } info } channel) return;
        var end = cast.End + SpellCasts.Seconds(info.Seconds);
        cast.Channel = channel;
        cast.ChannelEnd = end;
        var mob = cast.Caster;
        for (var k = 0; k < info.Count; k++)
        {
            var ticks = cast.End + SpellCasts.Seconds(info.Initial + k * info.Interval);
            if (ticks >= end && info.Count > 1) break;
            var first = k == 0;
            var tick = k + 1; // IfChannelTick counts from 1
            SpellCasts.At(world, map, ticks, () =>
            {
                if (cast.Over || mob.Map != map || mob.Dead || mob.Removed) return;
                mob.SendAround(new CastSpellEvent { ddn = mob.Id, bvx = cast.WirePoint, bvy = channel.Id, bvz = ticks, bv0 = ticks, Extra = new() { [6] = cast.Counter, [7] = (short)0 } });
                var target = cast.Ground ? null : cast.Target;
                if (world.Modules.MobChannelTick(mob, cast.Spell, channel, tick, info.Count, target, cast.Ground ? cast.Point : PositionOf(target) ?? mob.Position, cast.Ap)) // Spells.OnTick
                Execute(new MobHit(mob, map, channel, cast.Counter, cast.Ap, target, cast.Ground ? cast.Point : PositionOf(target) ?? mob.Position, ticks)
                    { Cast = cast, ListHits = true, FirstTick = first, ChannelTick = tick }, channel);
                cast.Owner?.OnCastEvent(cast, "onChannelingHit");
            });
        }
        SpellCasts.At(world, map, end, () =>
        {
            if (cast.Over || mob.Map != map || mob.Dead || mob.Removed) return;
            cast.Over = true;
            mob.SendAround(new ChannelingEndedEvent { ddn = mob.Id, bwu = 3, bwv = cast.Counter });
            Unlink(cast);
            foreach (var area in cast.Areas.ToList()) Remove(area);
            // The channel's endeffect (the crystal cobra's final bite, the dragon shaman's cone), as a player's: after its full time only, its interruption and cancel prevent it by default.
            if (info.EndEffect is { } name && world.Spells?.Template(name) is { } last)
            {
                var aimed = cast.Ground ? null : cast.Target;
                var hit = new MobHit(mob, map, channel, cast.Counter, cast.Ap, info.EndAtTarget ? aimed : null, PositionOf(aimed) ?? cast.Point, end) { Depth = 1 };
                mob.SendAround(new CastSpellEvent
                {
                    ddn = mob.Id, bvw = (hit.Target ?? mob).Id, bvx = PositionOf(hit.Target ?? mob)!.Value, bvy = last.Id, bvz = end, bv0 = end + SpellCasts.Seconds(Lag(hit, last)),
                    Extra = new() { [6] = (byte)0, [7] = (short)0 },
                });
                Execute(hit, last);
            }
            cast.Owner?.OnCastOver(cast);
        });
    }

    /// <summary>The current position of a unit; null for none.</summary>
    private static Vector2? PositionOf(IUnit? unit) => unit switch
    {
        Player p => p.PositionAt(DateTime.UtcNow),
        Mob m => m.Position,
        _ => null,
    };

    // ---- the effect tree ----

    /// <summary>
    /// What a mob spell's effects run with: the mob, the root spell (whose own CastHits carry <see cref="Counter"/>; every spell it
    /// triggers carries 0), the ability power, the unit it acts on (null: the ground) and point, and the effect time.
    /// </summary>
    public sealed record MobHit(Mob Caster, Map Map, SpellTemplate Root, byte Counter, double Ap, IUnit? Target, Vector2 Point, long Ticks)
    {
        public int Depth { get; init; }

        /// <summary>The cast (its channel links the areas); null for an area's or aura's hit.</summary>
        public MobCast? Cast { get; init; }

        /// <summary>
        /// A channel tick or an area's hit: one CastHits per unit listing every spell that reached it ({2 [channel, sub-spell…],
        /// 4 [counter, 0…]}); otherwise one CastHit per unit with the executed spell.
        /// </summary>
        public bool ListHits { get; init; }

        /// <summary>The first tick of a channel: its linked areas are made once.</summary>
        public bool FirstTick { get; init; }

        /// <summary>The channel tick, from 1 (IfChannelTick); 0 = not a tick.</summary>
        public int ChannelTick { get; init; }

        /// <summary>Where a knockback pushes away from: an area's origin; null = the mob.</summary>
        public Vector2? Source { get; init; }

        /// <summary>The way the root cast went, mob → aim (a knockback fromwhere castdirection or parentcastdirection); null = the mob's facing.</summary>
        public Vector2? Direction { get; init; }

        /// <summary>The nested spell whose own hit delay has passed (<see cref="Later"/>).</summary>
        public SpellTemplate? Landed { get; init; }

        /// <summary>The units the effect reaches at once (<see cref="AoeEscalation"/>), as a player's.</summary>
        public TargetCount Reached { get; init; }

        /// <summary>What an applyspell with <c>charges</c> applies, and how many, as a player's.</summary>
        public (SpellTemplate Spell, int Count)? Charged { get; init; }

        /// <summary>What this very hit has done to the lists so far, as a player's (<see cref="SpellCasts.Taken"/>).</summary>
        public SpellCasts.Taken? Taken { get; init; }

        /// <summary>Which application of its spell within one hit this is, as a player's.</summary>
        public int Visit { get; init; }

        /// <summary>A death spell's killerisinstigator: the player whose enemies and friends its classes mean, and who is credited with what it kills; null = the mob.</summary>
        public Player? Instigator { get; init; }

        /// <summary>Cast as the mob died, or by something its death left behind: it runs although the mob is dead or its corpse gone.</summary>
        public bool Posthumous { get; init; }

        public int ChargesOf(SpellTemplate spell) => Charged is { } c && c.Spell == spell ? c.Count : 0;

        public byte CounterOf(SpellTemplate spell) => spell == Root ? Counter : (byte)0;

        public World World => Caster.World!;
    }

    /// <summary>The decisions of one <see cref="Execute"/>, as the players' runner keeps them: conditions once per node and unit, the listings, who was reached.</summary>
    private sealed class Plan
    {
        public readonly Dictionary<(int Visit, XElement Node, long Unit), bool> Holds = [];

        private readonly Dictionary<(int Visit, XElement Node, long Unit), int> _visits = [];

        /// <summary>The number of the application an applyspell node makes on <paramref name="unit"/>, the same in both passes, as a player's.</summary>
        public int Visit(MobHit c, XElement node, long unit)
        {
            var key = (c.Visit, node, unit);
            if (!_visits.TryGetValue(key, out var visit)) _visits[key] = visit = _visits.Count + 1;
            return visit;
        }

        /// <summary>What the hit has done to the lists so far, for the conditions of the nodes after it.</summary>
        public readonly SpellCasts.Taken Taken = new();

        /// <summary>The removals that run before the listing, in document order: nothing listed before them is theirs to take.</summary>
        public readonly List<(MobHit Context, XElement Node, IUnit Unit)> Removals = [];
        public readonly HashSet<(int Visit, XElement Node, long Unit)> Early = [];

        public readonly List<(MobHit Context, SpellTemplate Spell, IUnit Unit, SubEffect?[] Subs)> Applications = [];
        public readonly List<(IUnit Unit, SpellTemplate Spell, int Order)> Reached = [];
        public readonly HashSet<(short Spell, long Unit)> Blocked = [];

        /// <summary>The entries listed but not in force yet, by the application they came with (<see cref="InForce"/>).</summary>
        public readonly Dictionary<(int Visit, short Spell), List<(IUnit Unit, ActiveSpell Entry)>> Pending = [];

        /// <summary>The spells the entries on a unit kept off (<see cref="SpellEffects.Kept"/>).</summary>
        public readonly HashSet<(short Spell, long Unit)> Kept = [];

        /// <summary>The applied spells with a hit delay of their own (<see cref="Lag"/>), by node and unit: they run at its end.</summary>
        public readonly Dictionary<(int Visit, XElement Node, long Unit), (MobHit Context, SpellTemplate Spell)> Late = [];

        /// <summary>How often a nested &lt;Event&gt; has run in this hit (<see cref="Events"/>).</summary>
        public readonly Dictionary<XElement, int> Events = [];
        public int Order;
    }

    /// <summary>The seconds from the start of a spell another one runs to its hit, as a player's (<see cref="SpellCasts.Lag"/>; the waves of the undead archers' arrow rain 0.4-2.2 s).</summary>
    private static double Lag(MobHit c, SpellTemplate spell) => spell == c.Root || spell == c.Landed ? 0
        : spell.HitDelay + (spell.ProjectileSpeed is { } speed && PositionOf(c.Target) is { } at ? Vector2.Distance(c.Caster.Position, at) / speed : 0);

    /// <summary>Runs <paramref name="spell"/> after its <paramref name="lag"/>, on its target or around the mob where they stand then; nothing once the mob is dead.</summary>
    private static void Later(MobHit c, SpellTemplate spell, double lag)
    {
        var at = c.Ticks + SpellCasts.Seconds(lag);
        var along = c.Target is null && Vector2.DistanceSquared(c.Point, c.Caster.Position) < 0.25f;
        SpellCasts.At(c.World, c.Map, at, () =>
        {
            if (Silent(c) || (c.Target is { } t && t.Map != c.Map)) return;
            Execute(c with { Ticks = at, Landed = spell, Point = PositionOf(c.Target) ?? (along ? c.Caster.Position : c.Point) }, spell);
        });
    }

    /// <summary>
    /// Runs <paramref name="spell"/> with <paramref name="c"/>: the listings (one ActiveSpellEffectsUpdate per changed unit), the
    /// CastHit(s) per reached unit in the order reached (the target before the mob itself, SPEC §3), then the instant effects.
    /// </summary>
    public static int Execute(MobHit c, SpellTemplate spell)
    {
        if (c.Depth > 8 || c.Caster.World is not { } world) return 0;
        if (Lag(c, spell) is > 0 and var lag)
        {
            Later(c, spell, lag);
            return 0;
        }
        if (c.Visit != 0) c = c with { Visit = 0 };
        var plan = new Plan();
        var reached = Collect(c, spell, plan);
        foreach (var (ctx, node, unit) in plan.Removals) RemoveEffects(ctx, node, unit);
        var changed = new List<IUnit>();
        var entries = new List<(MobHit Context, ActiveSpell Entry, SubEffect?[] Subs, IUnit Unit)>();
        foreach (var (ctx, s, unit, subs) in plan.Applications)
        {
            var entry = SpellEffects.Apply(world, unit, s, c.Caster.Id, ctx.Ap, ctx.Ap, ctx.Ticks, subs, pending: true, charges: ctx.ChargesOf(s));
            entries.Add((ctx, entry, subs, unit));
            if (SpellCasts.MovesOnly(subs))
            {
                unit.Effects.Remove(entry); // a push alone is not in the list
                continue;
            }
            if (entry.Pending)
            {
                if (!plan.Pending.TryGetValue((ctx.Visit, s.Id), out var list)) plan.Pending[(ctx.Visit, s.Id)] = list = [];
                list.Add((unit, entry));
            }
            if (!changed.Contains(unit)) changed.Add(unit);
        }
        // StageN spells-bosses: the knockbacks, pulls and fears go out as ForcedMovement before the lists, as a player's; the mob's own too
        // (the axe throwers', crossbowmen's and owls' leaps away, the wisps' dashes onto a target, the scouts' flight; mob-spell-check SPEC §2.8).
        foreach (var (ctx, entry, subs, unit) in entries)
            for (var i = 0; i < subs.Length; i++)
                if (subs[i] is { Tag: "knockback" or "pull" or "forcedmovement" })
                    SpellMovement.Push(world, ctx.Caster, entry.Spell, entry.Subs[i], unit, ctx.Source ?? ctx.Caster.Position, ctx.Ticks, ctx.ListHits,
                        (end, on, at, ticks) => Execute(ctx with { Target = on == ctx.Caster ? null : on, Point = at, Ticks = ticks, Depth = ctx.Depth + 1, ListHits = false, Cast = null }, end),
                        PullTo(ctx, subs[i]!.Node), ctx.Direction, ctx.Point);
        foreach (var u in changed)
        {
            SpellEffects.Send(world, u);
            SpellEffects.Refresh(world, u);
        }
        foreach (var (ctx, entry, subs, unit) in entries)
            for (var i = 0; i < subs.Length; i++)
                if (subs[i]?.Tag == "aura") Aura(ctx, entry, entry.Subs[i], unit);
                else if (subs[i]?.Tag == "castspellaftermoving") AfterMoving(ctx, entry, entry.Subs[i], unit);
        foreach (var group in plan.Reached.GroupBy(r => r.Unit))
        {
            var unit = group.Key;
            if (!c.ListHits)
            {
                unit.SendAround(Combat.CastHit(unit.Id, c.Caster.Id, spell.Id, c.CounterOf(spell)));
                continue;
            }
            var spells = group.OrderBy(r => r.Order).Select(r => r.Spell).Distinct().ToArray();
            unit.SendAround(spells.Length == 1
                ? Combat.CastHit(unit.Id, c.Caster.Id, spells[0].Id, c.CounterOf(spells[0]))
                : new CastHitsEvent
                {
                    ddn = unit.Id, bu7 = [.. spells.Select(_ => c.Caster.Id)], bu8 = [.. spells.Select(s => s.Id)], bu9 = [.. spells.Select(_ => (byte)1)],
                    bva = [.. spells.Select(c.CounterOf)],
                });
        }
        foreach (var (id, unitId) in plan.Blocked)
            if (UnitById(c, unitId) is { } unit)
                unit.SendAround(new CastHitEvent { ddn = unit.Id, bu3 = c.Caster.Id, bu4 = id, bu5 = 2, Extra = new() { [4] = (byte)0 } });
        Run(c, spell, plan);
        foreach (var key in plan.Pending.Keys.ToList()) InForce(world, plan, key);
        foreach (var unit in entries.Where(e => e.Subs.Any(s => s?.Tag == "damageshield")).Select(e => e.Unit).Distinct().ToList())
            SpellEffects.ShieldChanged(unit, world.GameNow); // its bar, as a player's: before, a mob's shield showed only once it was hit
        foreach (var (context, late) in plan.Late.Values) Execute(context, late);
        return reached.Count(id => id != c.Caster.Id);
    }

    /// <summary>
    /// What an application of a spell listed comes in force once its effects have run, as a player's (<see cref="ActiveSpell.Pending"/>; mob-spell-check
    /// SPEC §2.8): a hit's own damage neither breaks its stun (damagebreakseffect: the ore critter's sleep, the Avalonian wizard's bomb) nor meets the
    /// armour it takes (the axe smashes and sunders).
    /// </summary>
    private static void InForce(World world, Plan plan, (int Visit, short Spell) key)
    {
        if (!plan.Pending.Remove(key, out var entries)) return;
        foreach (var (unit, entry) in entries)
        {
            entry.Pending = false;
            if (!unit.Effects.Contains(entry)) continue; // dead, reset or taken off meanwhile
            SpellEffects.Refresh(world, unit);
            SpellEffects.Interrupt(unit, world.GameNow);
        }
    }

    private static Vector2 PullTo(MobHit c, XElement node) => SpellMovement.PullTo(node, c.Caster.Position, PositionOf(c.Target) ?? c.Caster.Position, c.Source);

    private static IUnit? UnitById(MobHit c, long id) =>
        id == c.Caster.Id ? c.Caster : Find(c.Map, id);

    /// <summary>
    /// The first pass over <paramref name="spell"/>: the conditions, the timed sub-effects to list and the units reached (any effect
    /// on a unit but pulses and areas; an applyspell reaches what its spell reaches). Returns whether it reached anything.
    /// </summary>
    private static HashSet<long> Collect(MobHit c, SpellTemplate spell, Plan plan)
    {
        var reached = new HashSet<long>();
        if (c.Depth > 8) return reached;
        var order = plan.Order++;
        var world = c.World;
        var own = new Dictionary<long, SubEffect?[]>();
        var applies = new List<(MobHit Child, SpellTemplate Spell, long Unit)>(); // after the spell's own nodes (SpellCasts.Taken)
        for (var i = 0; i < spell.Effects.Count; i++)
        {
            var node = spell.Effects[i];
            var tag = node.Name.LocalName;
            if (tag is "spelleffectarea" or "nop" or "spawnmob" or "dash") continue;
            var targets = Targets(c, node);
            var counted = Counted(c, node, targets.Count);
            foreach (var unit in targets)
            {
                if (!Holds(plan, c, node, unit)) continue;
                if (plan.Kept.Contains((spell.Id, unit.Id))) continue;
                if (!own.ContainsKey(unit.Id) && SpellEffects.Kept(unit, spell, c.Caster.Id, c.Ap, c.Ticks)) // the stacking rules
                {
                    plan.Kept.Add((spell.Id, unit.Id));
                    continue;
                }
                if (unit != c.Caster && SpellEffects.Immune(unit, spell, c.Ticks, c.Caster.Id))
                {
                    if (plan.Blocked.Add((spell.Id, unit.Id))) world.Modules.SpellAvoided(c.Caster, spell, unit, c.Ticks); // Combat.OnHitAvoided
                    continue;
                }
                if (tag == "applyspell")
                {
                    if (Own(node, unit)) continue;
                    if (Sub(c, node) is not { } applied || !Kind(applied, unit)) continue; // a spell for players or mobs only, as a player's
                    var child = Child(counted, unit) with { Charged = SpellCasts.Charges(node, applied), Visit = plan.Visit(c, node, unit.Id) };
                    if (Lag(child, applied) > 0) plan.Late[(c.Visit, node, unit.Id)] = (child, applied);
                    else applies.Add((child, applied, unit.Id));
                    continue;
                }
                if (tag != "pulsingspell") reached.Add(unit.Id);
                if (tag is "removeactivespell" or "removeactiveeffects")
                {
                    var takes = SpellCasts.RemovesSpell(node);
                    if (!plan.Applications.Any(a => a.Unit == unit && takes(a.Spell)))
                    {
                        plan.Removals.Add((c, node, unit));
                        plan.Early.Add((c.Visit, node, unit.Id));
                    }
                    plan.Taken.Take(unit, SpellCasts.Removes(node, c.Caster.Id), name => world.Spells?.Template(name) is { } put && takes(put), (int)SpellTemplate.Float(node, "charges"));
                    continue;
                }
                if (SpellEffects.Make(world, c.Caster, c.Ap, c.Ap, node, i, unit, c.Ticks, counted.Reached, tag == "pull" ? PullTo(c, node) : null) is not { } sub) continue;
                if (!own.TryGetValue(unit.Id, out var subs))
                {
                    own[unit.Id] = subs = new SubEffect?[spell.Effects.Count];
                    plan.Applications.Add((c, spell, unit, subs));
                    unit.Effects.Prune(world.GameNow);
                    plan.Taken.Put(spell, unit, c.Caster.Id, c.ChargesOf(spell));
                }
                subs[i] = sub;
                if ((string?)node.Attribute("effectname") is { } name) plan.Taken.Named.Add((spell.Name, unit.Id, name));
            }
        }
        foreach (var (child, applied, unit) in applies)
            if (Collect(child, applied, plan).Contains(unit)) reached.Add(unit);
        foreach (var id in reached)
            if (UnitById(c, id) is { } unit) plan.Reached.Add((unit, spell, order));
        return reached;
    }

    /// <summary>The second pass: the instant effects in document order.</summary>
    private static void Run(MobHit c, SpellTemplate spell, Plan plan)
    {
        if (c.Depth > 8) return;
        for (var i = 0; i < spell.Effects.Count; i++)
        {
            var node = spell.Effects[i];
            var tag = node.Name.LocalName;
            if (tag == "spelleffectarea")
            {
                CreateArea(c, spell, node, i);
                continue;
            }
            if (tag == "dash") // stageN spells-bosses: the mob's own charge or leap, at its target or the ground point
            {
                if (Holds(plan, c, node, c.Caster)) Dash(c, spell, node, i);
                continue;
            }
            if (tag == "changeaggro") // stageN spells2: the mob's own threat (and its friends'), not per target unit
            {
                if (Holds(plan, c, node, c.Caster)) ChangeAggro(c, node);
                continue;
            }
            if (RunOwnKind(c, plan, spell, node, i, tag)) continue; // stageR spell-effects: turn, teleporttohome, killmob, hideharvestable, destroybuilding
            var targets = Targets(c, node);
            var counted = Counted(c, node, targets.Count);
            foreach (var unit in targets)
            {
                if (!Holds(plan, c, node, unit)) continue;
                if (plan.Blocked.Contains((spell.Id, unit.Id)) || plan.Kept.Contains((spell.Id, unit.Id)))
                {
                    Events(c, node, unit, plan, Landed.Blocked);
                    continue;
                }
                // What its nested events are told: a listed effect lands when it is listed (MOB_DRAGON_DRAKE_DASH_AURA's knockback), an applied
                // spell unless the unit is immune to it, damage as it went (Change).
                var landed = !SpellEffects.Listed.Contains(tag) || plan.Applications.Any(a => a.Unit == unit && a.Spell == spell && a.Subs[i] is not null) ? Landed.Hit : Landed.Blocked;
                switch (tag)
                {
                    case "directattributechange":
                        landed = Change(counted, spell, node, unit, SpellTemplate.Float(node, "effectarearadius") > 0 ? HitOrigin.Area : HitOrigin.Direct);
                        break;
                    case "attributechangeovertime":
                        OverTime(counted, spell, node, i, unit);
                        break;
                    case "applyspell":
                        if (Own(node, unit))
                        {
                            // castspellas="spelltarget": the player casts it, on itself (the flame elemental's field gives it the bomb to throw as its first spell).
                            if (Holds(plan, c, node, unit) && c.World.Spells?.Template((string?)node.Attribute("spell")) is { } own && unit is Player thrower)
                                SpellCasts.Execute(new SpellCasts.SpellContext(thrower, c.Map, own, 0, c.Ap, thrower, PositionOf(thrower)!.Value, c.Ticks) { Depth = c.Depth + 1 }, own);
                            break;
                        }
                        if (Sub(c, node) is not { } applied || !Kind(applied, unit)) break;
                        if (!plan.Late.ContainsKey((c.Visit, node, unit.Id))) Run(Child(counted, unit) with { Visit = plan.Visit(c, node, unit.Id) }, applied, plan);
                        if (plan.Blocked.Contains((applied.Id, unit.Id))) landed = Landed.Blocked;
                        break;
                    case "pulsingspell":
                        if (Sub(c, node) is { } pulsed && Kind(pulsed, unit)) Pulses(c, spell, node, i, pulsed, unit);
                        break;
                    case "removeactivespell" or "removeactiveeffects":
                        if (!plan.Early.Contains((c.Visit, node, unit.Id))) RemoveEffects(c, node, unit);
                        break;
                    case "nop":
                        break;
                    case "spawnmob": // stageD effects batch 3: the adds (Systems.Summons)
                        Summons.Spawn(c.World, c.Map, c.Caster, node, unit, c.Point, c.Ticks);
                        break;
                    // Batch 3: threat, chains, random picks and the mob's own areas.
                    case "removefromthreatlist":
                        if ((string?)node.Attribute("target") == "allplayers")
                            foreach (var p in c.Caster.Threat.Keys.ToList()) c.Caster.AI.Forget(p);
                        else if (unit is Player p && c.Caster.Threat.ContainsKey(p)) c.Caster.AI.Forget(p);
                        break;
                    case "chainspell":
                        Chain(c, node, i, unit);
                        break;
                    case "maketargettopthreat" when unit is Player top: // stageN spells-bosses: the boss turns on its target (× factor of the top threat)
                    {
                        var most = c.Caster.Threat.Count == 0 ? 0 : c.Caster.Threat.Values.Max();
                        c.Caster.AI.AddThreat(top, Math.Max(0, most * SpellTemplate.Float(node, "factor", 1.31f) + 1 - c.Caster.Threat.GetValueOrDefault(top)));
                        if (c.Caster.Threat.ContainsKey(top)) c.Caster.TargetId = top.Id;
                        break;
                    }
                    case "interruptcast" when unit is Player cut: // stageN spells-bosses: a mob's interrupt ends the player's cast or channel
                        SpellCasts.InterruptPlayer(cut, c.Ticks, "interruptcast");
                        break;
                    case "interruptcast" when unit is Mob cut:
                        SpellCasts.InterruptMob(cut);
                        break;
                    case "applyrandomspell":
                        var options = node.Elements("applyspell").Where(e => e.Elements().Where(IsCondition).All(x => Holds(c, x, unit))).ToList();
                        if (options.Count > 0 && Sub(c, options[c.Map.Random.Next(options.Count)]) is { } picked) Execute(Child(c, unit), picked);
                        break;
                    case "removespelleffectareasoftarget":
                        if (unit == c.Caster) RemoveAreas(c.Caster, a => SpellAreas.Fits(a.Holder, a.Node, (string?)node.Attribute("spell"), (string?)node.Attribute("areatags")));
                        break;
                    case "removespelleffectareasaffectingtarget":
                        RemoveAffecting(c, node, unit);
                        break;
                    default:
                        if (SpellEffects.Listed.Contains(tag)) break; // listed in the first pass
                        Combat.LogOnce("mobtag:" + tag, $"mob spell effect <{tag}> is not supported yet: {spell.Name} skips it");
                        break;
                }
                Events(c, node, unit, plan, landed);
            }
        }
        InForce(c.World, plan, (c.Visit, spell.Id));
    }

    /// <summary>
    /// The nested &lt;Event type&gt;&lt;Spell name target&gt; entries of <paramref name="node"/> for <paramref name="unit"/> (spell-check SPEC §2.9), as
    /// a player's: 48 mob spells have them (MOB_BOAR_DASH_EFFECT's knockback, the dragons' stun when the hit cost health, the basilisk's
    /// broken resistance), each at most count times (default 1) per hit.
    /// </summary>
    private static void Events(MobHit c, XElement node, IUnit unit, Plan plan, Landed landed)
    {
        foreach (var trigger in node.Elements("Event"))
        {
            if (!SpellEvents.Wanted((string?)trigger.Attribute("type"), landed) || !trigger.Elements().Where(IsCondition).All(x => Holds(c, x, unit))) continue;
            var used = plan.Events.GetValueOrDefault(trigger);
            if (used >= Math.Max(1, (int)SpellTemplate.Float(trigger, "count", 1))) continue;
            plan.Events[trigger] = used + 1;
            foreach (var nested in trigger.Elements("Spell"))
                if (c.World.Spells?.Template((string?)nested.Attribute("name")) is { } spell && (!c.Caster.Dead || c.Posthumous))
                    Execute(Child(c, (string?)nested.Attribute("target") == "Caster" ? c.Caster : unit) with { ListHits = false }, spell);
        }
    }

    /// <summary>
    /// changeaggro of a mob's spell (stageN spells2, 42 uses): <c>value</c> threat (negative: taken off, never below 0) for players on mobs.
    /// The players: with effectarearadius the valid ones within it of the target (else the point), the nearest maxeffectareatargets of them;
    /// else the context's player. The mobs: the caster, and with aggroradius (not who="onlycaster") every living mob of its faction within
    /// it (the heretics' alarm traps call their camp). target friendother / self (the hellhounds' and the chests' alerts): the mobs of
    /// <c>faction</c> (self or missing: the caster's) within effectarearadius (else aggroradius), the caster too for self, take the
    /// value on the caster's threat list (else its target). An idle mob starts to fight (<see cref="AI.MobAI.AddThreat"/>) [inference: the
    /// tag's client class bjs has no server half].
    /// </summary>
    private static void ChangeAggro(MobHit c, XElement node)
    {
        var value = SpellTemplate.Float(node, "value");
        var target = ((string?)node.Attribute("target") ?? "enemy").ToLowerInvariant();
        var radius = SpellTemplate.Float(node, "effectarearadius");
        var aggro = SpellTemplate.Float(node, "aggroradius");
        var caster = c.Caster;
        var now = c.Ticks;
        var faction = (string?)node.Attribute("faction") is { Length: > 0 } f && !f.Equals("self", StringComparison.OrdinalIgnoreCase) ? f : caster.Template.Faction;
        bool Kin(Mob m) => !m.Dead && !m.Removed && m.Attackable && string.Equals(m.Template.Faction, faction, StringComparison.OrdinalIgnoreCase);
        List<Player> players;
        List<Mob> mobs;
        if (target is "friendother" or "self")
        {
            players = [.. caster.Threat.Keys.Where(p => Valid(p, c.Map, now))];
            if (players.Count == 0 && c.Target is Player t && Valid(t, c.Map, now)) players.Add(t);
            var reach = radius > 0 ? radius : aggro;
            mobs = [.. c.Map.Objects.Values.OfType<Mob>().Where(m => (m != caster || target == "self") && Kin(m)
                && Vector2.Distance(m.Position, caster.Position) <= reach + m.Template.CollisionRadius)];
        }
        else
        {
            if (radius > 0)
            {
                var center = PositionOf(c.Target) ?? c.Point;
                players = [.. c.Map.Fighters.Where(p => Valid(p, c.Map, now) && Vector2.Distance(p.PositionAt(DateTime.UtcNow), center) <= radius + c.World.CollisionRadius)
                    .OrderBy(p => Vector2.Distance(p.PositionAt(DateTime.UtcNow), center))];
                if (SpellTemplate.Float(node, "maxeffectareatargets") is > 0 and var most) players = [.. players.Take((int)most)];
            }
            else players = c.Target is Player p && Valid(p, c.Map, now) ? [p] : [];
            mobs = [caster];
            if (aggro > 0 && !string.Equals((string?)node.Attribute("who"), "onlycaster", StringComparison.OrdinalIgnoreCase))
                mobs.AddRange(c.Map.Objects.Values.OfType<Mob>().Where(m => m != caster && Kin(m) && Vector2.Distance(m.Position, caster.Position) <= aggro + m.Template.CollisionRadius));
        }
        foreach (var m in mobs)
            foreach (var p in players)
            {
                if (value < 0 && !m.Threat.ContainsKey(p)) continue; // nothing to take off: an idle mob is not pulled by it
                if (m.Attackable || m == caster) m.AI.AddThreat(p, value);
            }
    }

    /// <summary>A dash of the mob (<see cref="SpellMovement.MobDash"/>): to its target (not itself) or the point; the endeffect runs at the end point.</summary>
    private static void Dash(MobHit c, SpellTemplate spell, XElement node, int index)
    {
        var end = (string?)node.Attribute("endeffect") is { Length: > 0 } name ? c.World.Spells?.Template(name) : null;
        var target = c.Target is { } t && t != c.Caster ? t : null;
        SpellMovement.MobDash(c.World, c.Caster, spell, node, index, PositionOf(target) ?? c.Point, target is not null, c.Ticks,
            end is null ? null : (at, ticks) =>
            {
                if (!c.Caster.Dead && c.Caster.Map == c.Map) Execute(c with { Target = null, Point = at, Ticks = ticks, Depth = c.Depth + 1, Cast = null }, end);
            });
    }

    private static MobHit Counted(MobHit c, XElement node, int units) =>
        SpellTemplate.Float(node, "effectarearadius") > 0 ? c with { Reached = new TargetCount(units) } : c;

    private static MobHit Child(MobHit c, IUnit unit) => c with { Target = unit, Point = PositionOf(unit) ?? c.Point, Depth = c.Depth + 1 };

    /// <summary>
    /// One directattributechange on <paramref name="unit"/>, × <paramref name="stacks"/>: damage on a player = change × AP / 100 ×
    /// the mob's damage bonuses (relativemax/current/missing: × that part of the player's health, at most changevaluecap; ignoreabilitypowerscaling:
    /// the raw change) × its resistance against effecttype (magic when missing: FREEZE's HealthUpdate key 4
    /// is 2; ignorearmor: none), on a mob the same (<see cref="Combat.DamageMob"/>); attributestealfactor heals the mob by that share of the health
    /// lost; interruptscasting ends the cast or channel hit; a heal = change × (AP / 100)^0.6634 (bite: 0.05 relativemax, 19 on 385); energy as
    /// a player's spell changes it (mob-spell-check SPEC §2.2).
    /// </summary>
    private static Landed Change(MobHit c, SpellTemplate spell, XElement node, IUnit unit, HitOrigin origin, int stacks = 1) =>
        SpellEvents.OnDamage(node, () => ChangeNow(c, spell, node, unit, origin, stacks));

    private static Landed ChangeNow(MobHit c, SpellTemplate spell, XElement node, IUnit unit, HitOrigin origin, int stacks)
    {
        var change = SpellConditions.Value(node, "change", Facts(c, unit)) * stacks * AoeEscalation.Factor(c.World, node, AoeEscalation.Value, c.Reached);
        if (change == 0) return Landed.Hit;
        var attribute = (string?)node.Attribute("attribute") ?? "";
        var changeType = (string?)node.Attribute("changetype") ?? "";
        var raw = SpellTemplate.Bool(node, "ignoreabilitypowerscaling");
        var plain = SpellTemplate.Bool(node, "ignorebonusdamagescaling");
        double Relative(double scaled, float current, float max) => changeType switch
        {
            "relativemax" => SpellCasts.Capped(node, change * max, c.Ap),
            "relativecurrent" => SpellCasts.Capped(node, change * current, c.Ap),
            "relativemissing" => SpellCasts.Capped(node, change * Math.Max(0, max - current), c.Ap),
            _ => raw ? change : scaled,
        };
        if (attribute == "energy")
        {
            if (unit is Mob charged)
            {
                ChangeEnergy(charged, Relative(change * c.Ap / 100, charged.Energy.At(c.Ticks), charged.Energy.Max), spell, c.Caster.Id, c.Ticks, origin);
                return Landed.Hit;
            }
            if (unit is not Player drained) return Landed.Blocked;
            if (change > 0)
            {
                SpellCasts.GainEnergy(drained, Relative(change * c.Ap / 100, drained.Energy.At(c.Ticks), drained.Energy.Max), spell, c.Ticks, origin, c.Caster.Id);
                return Landed.Hit;
            }
            // An energy drain on a player (stageJ pvp-spells phase 3: UNDEAD_HARVESTER_ENERGY_DRAIN, SHADE_SPECTRALTOUCH_CHANNEL, the Avalon
            // drone's instability; −10 % of the maximum; the shadow mask's flat −5/−25/−125 × AP / 100, as a player's): EnergyUpdate {5 the mob}
            // to it and its observers. The same guards as a mob's
            // hit (Combat.DamagePlayer: no bot, same map, not untouchable, invincible or nothittable, alive) and the player is in combat.
            if (drained.IsBot && !drained.IsCompanion || drained.Map is null || drained.Map != c.Map || drained.Combat.Untouchable || SpellEffects.Invincible(drained, c.Ticks)
                || SpellEffects.NotHittable(drained, c.Ticks) || drained.Health.At(c.Ticks) <= 0) return Landed.Blocked;
            Combat.EnterCombat(drained, c.Caster, hit: true);
            SpellCasts.DrainEnergy(drained, -Relative(change * c.Ap / 100, drained.Energy.At(c.Ticks), drained.Energy.Max), spell, c.Caster.Id, c.Ticks, origin);
            return Landed.Hit;
        }
        if (attribute != "health")
        {
            Combat.LogOnce("mobattr:" + attribute, $"mob spell effect on attribute '{attribute}' is not supported yet: {spell.Name} skips it");
            return Landed.Blocked;
        }
        if (change < 0 && unit is Player p)
        {
            var type = SpellCasts.TypeOf(node);
            var value = Relative(Combat.SpellChange(change, c.Ap)
                * (plain ? 1 : SpellEffects.DealtFactor(c.Caster, spell: true, type, vsPlayer: true, c.Ticks)),
                p.Health.At(c.Ticks), p.Health.Max);
            var resistance = SpellTemplate.Bool(node, "ignorearmor") ? 1 : Combat.ResistanceOf(p, type);
            var modules = p.World.Modules; // Spells.OnBeforeDamage / OnAfterDamage
            if (modules.DamageEarly(c.Caster, spell, p, -value * resistance, heal: false, energy: false, origin == HitOrigin.OverTime, origin == HitOrigin.Area, type == EffectType.Magic) is not { } damage) return Landed.Blocked;
            var late = modules.WantsDamageLate(spell);
            var health = p.Health.At(c.Ticks);
            var open = health > 0 && p.Map == c.Map && !p.Combat.Untouchable && !SpellEffects.Invincible(p, c.Ticks) && !SpellEffects.NotHittable(p, c.Ticks);
            var before = late ? Modules.ModuleHost.HealthOf(p, p.World.GameNow) : 0;
            // reflectdamage="never" (321 nodes; stageJ pvp-spells phase 0): the player's reflectdamageactive does not answer this hit.
            Combat.DamagePlayer(c.Caster, p, damage, type, origin, spell.Id, c.Ticks, reflectable: (string?)node.Attribute("reflectdamage") != "never");
            if (late) modules.DamageLate(c.Caster, spell, p, before, heal: false, energy: false, origin == HitOrigin.OverTime, origin == HitOrigin.Area, type == EffectType.Magic);
            if (open && SpellTemplate.Bool(node, "interruptscasting")) SpellCasts.InterruptPlayer(p, c.Ticks, "interruptscasting"); // after the hit, as a player's
            var lost = health - p.Health.At(c.Ticks);
            Steal(c, spell, node, lost, origin);
            return !open ? Landed.Blocked : Landed.Hit | Landed.Damage | (lost > 0 ? Landed.Health : 0) | (p.Combat.Down is not null ? Landed.Kill : 0);
        }
        if (change < 0 && unit is Mob victim)
        {
            var type = SpellCasts.TypeOf(node);
            var value = Relative(Combat.SpellChange(change, c.Ap) * (plain ? 1 : SpellEffects.DealtFactor(c.Caster, spell: true, type, vsPlayer: false, c.Ticks)),
                victim.Health.At(c.Ticks), victim.Health.Max);
            var resistance = SpellTemplate.Bool(node, "ignorearmor") ? 1 : Combat.ResistanceOf(victim, type);
            var modules = c.World.Modules;
            if (modules.DamageEarly(c.Caster, spell, victim, -value * resistance, heal: false, energy: false, origin == HitOrigin.OverTime, origin == HitOrigin.Area, type == EffectType.Magic) is not { } damage) return Landed.Blocked;
            var late = modules.WantsDamageLate(spell);
            var health = victim.Health.At(c.Ticks);
            var before = late ? Modules.ModuleHost.HealthOf(victim, c.World.GameNow) : 0;
            var open = Combat.DamageMob(c.Caster, victim, damage, type, origin, spell.Id, c.Ticks, c.Instigator);
            if (late) modules.DamageLate(c.Caster, spell, victim, before, heal: false, energy: false, origin == HitOrigin.OverTime, origin == HitOrigin.Area, type == EffectType.Magic);
            if (open && victim != c.Caster && SpellTemplate.Bool(node, "interruptscasting")) SpellCasts.InterruptMob(victim);
            var lost = health - victim.Health.At(c.Ticks);
            if (victim != c.Caster) Steal(c, spell, node, lost, origin);
            return !open ? Landed.Blocked : Landed.Hit | Landed.Damage | (lost > 0 ? Landed.Health : 0) | (victim.Dead ? Landed.Kill : 0);
        }
        if (change > 0 && unit is Mob m)
        {
            var amount = Relative(Combat.Heal(change, c.Ap), m.Health.At(c.Ticks), m.Health.Max);
            if (SpellTemplate.Bool(node, "usehealingmodifiers", true)) amount *= SpellEffects.HealFactor(m, c.Ticks);
            Heal(m, amount, origin, spell.Id, c.Ticks, source: c.Caster.Id);
            return Landed.Hit;
        }
        if (unit is not Player healed) return Landed.Blocked;
        // The few that heal players: the demon miniboss's circle (10 % a second), the watcher's bouncing sphere.
        var gain = Relative(Combat.Heal(change, c.Ap), healed.Health.At(c.Ticks), healed.Health.Max);
        if (SpellTemplate.Bool(node, "usehealingmodifiers", true)) gain *= SpellEffects.HealFactor(healed, c.Ticks);
        Combat.HealPlayer(c.Caster, healed, gain, origin, spell.Id, c.Ticks);
        return Landed.Hit;
    }

    /// <summary>attributestealfactor (the harvesters' life drain, the soulstorm, the anniversary's lifesteal aura): that share of the health <paramref name="lost"/> heals the mob, after the hit.</summary>
    private static void Steal(MobHit c, SpellTemplate spell, XElement node, double lost, HitOrigin origin)
    {
        if (lost > 0 && !c.Caster.Dead && SpellTemplate.Float(node, "attributestealfactor") is > 0 and var factor) Heal(c.Caster, lost * factor, origin, spell.Id, c.Ticks);
    }

    /// <summary>
    /// A heal of <paramref name="mob"/> by itself or <paramref name="source"/>: up to the maximum, rounded; HealthUpdate {0 mob, 1 ticks, 2 +gain, 3 health,
    /// 4 2, 5 origin, 6 mob, 7 spell} to its observers (the bite's +19, SPEC §3).
    /// </summary>
    public static void Heal(Mob mob, double amount, HitOrigin origin, short spell, long ticks, long source = 0, bool linked = false)
    {
        if (!mob.Attackable || mob.Map is not { } map || SpellEffects.CannotBeHealed(mob, ticks)) return;
        var sourceId = source == 0 ? mob.Id : source;
        if (!linked && mob.World is { } linkWorld) amount *= SoulLinks.KeptHealing(linkWorld, mob, ticks);
        var before = mob.Health.At(ticks);
        var after = Math.Min(mob.Health.Max, before + Math.Max(0, origin == HitOrigin.OverTime ? (float)amount : Combat.Rounded(amount)));
        mob.Health.Set(after, Math.Max(ticks, mob.Health.Stamp));
        map.SendToObservers(mob, Combat.HealthUpdate(mob.Id, ticks, after - before, after, EffectType.Magic, origin, sourceId, spell));
        mob.World?.Modules.HealthChanged(mob, before, after, sourceId, spell, origin); // Units.OnHealthChange
        if (!linked && after > before && mob.World is { } world) SoulLinks.HealReceived(world, mob, after - before, ticks); // a share is never shared again
    }

    /// <summary>attributechangeovertime: count ticks from initialinterval after the hit, every interval, origin 5, while its entry on the unit stays (removeonleave, a reset, a death end it).</summary>
    private static void OverTime(MobHit c, SpellTemplate spell, XElement node, int index, IUnit unit)
    {
        var count = (int)SpellTemplate.Float(node, "count", 1);
        var first = SpellTemplate.Float(node, "initialinterval");
        var interval = SpellTemplate.Float(node, "interval", 1);
        var entry = unit.Effects.Find(spell.Id, c.Caster.Id);
        var sub = entry is not null && index < entry.Subs.Length && entry.Subs[index].Active ? entry.Subs[index] : null;
        var generation = sub is null ? 0 : ++sub.Generation;
        for (var k = 0; k < count; k++)
        {
            var ticks = c.Ticks + SpellCasts.Seconds(first + k * interval);
            SpellCasts.At(c.World, c.Map, ticks, () =>
            {
                if (unit.Map != c.Map || (sub is null && c.Caster.Removed && !c.Posthumous)) return; // its entry ends it, with the caster's end only where the data says so
                if (unit is Player { Combat.Down: not null } or Mob { Dead: true }) return;
                // Cancelled, not whether the list still has it: its time is up at the last tick, the list may have dropped it just before (mob-spell-check SPEC §2.8).
                if (sub is not null && (entry!.Cancelled || sub.Generation != generation)) return;
                Change(c with { Ticks = ticks }, spell, node, unit, HitOrigin.OverTime, entry?.Stacks ?? 1);
            });
        }
    }

    /// <summary>
    /// pulsingspell: the named spell count times, initialinterval after the hit and then every interval, on the node's unit, while
    /// the entry it listed stays (FRENZY_PULSE stops when the player leaves the arc, SPEC §4.4 item 6). A pulse on the mob itself
    /// goes out as a CastSpell {0 mob, 1 mob, 3 spell, 4 = 5 now, 6 0} first (HEROIC_STACK every 10 s, SPEC §7 item 5).
    /// </summary>
    private static void Pulses(MobHit c, SpellTemplate holder, XElement node, int index, SpellTemplate pulsed, IUnit unit)
    {
        var count = (int)SpellTemplate.Float(node, "count", 1);
        var first = SpellTemplate.Float(node, "initialinterval");
        var interval = SpellTemplate.Float(node, "interval", 1);
        var entry = unit.Effects.Find(holder.Id, c.Caster.Id);
        var sub = entry is not null && index < entry.Subs.Length && entry.Subs[index].Active ? entry.Subs[index] : null;
        var generation = sub is null ? 0 : ++sub.Generation; // a new application starts them anew, as a player's (spell-check SPEC §2.17)
        var mob = c.Caster;
        // Only the next pulse is waiting at a time: 999 pulses of HEROIC_STACK are not 999 timers.
        void Pulse(int k)
        {
            if (k >= count) return;
            var ticks = c.Ticks + SpellCasts.Seconds(first + k * interval);
            SpellCasts.At(c.World, c.Map, ticks, () =>
            {
                if (Silent(c) || unit.Map != c.Map || (unit is Mob { Dead: true } && unit != mob)) return;
                // As a tick over time: before, the last pulse was lost with the entry that ends at it, and with it every blow that comes once, late:
                // the rock critter's bomb, the high priest's pity, the dragon's claws (mob-spell-check SPEC §2.8).
                if (entry is not null && (entry.Cancelled || (sub is not null && sub.Generation != generation))) return;
                if (unit is Player p && !Valid(p, c.Map, ticks)) return;
                if (unit == mob && !mob.Dead)
                    mob.SendAround(new CastSpellEvent { ddn = mob.Id, bvw = mob.Id, bvx = mob.Position, bvy = pulsed.Id, bvz = ticks, bv0 = ticks, Extra = new() { [6] = (byte)0, [7] = (short)0 } });
                Execute(c with { Target = unit, Point = PositionOf(unit) ?? c.Point, Ticks = ticks, Depth = c.Depth + 1, ListHits = false, Cast = null }, pulsed);
                Pulse(k + 1);
            });
        }
        Pulse(0);
    }

    /// <summary>removeactivespell spell (charges, casterchargesonly) and removeactiveeffects category on <paramref name="unit"/>: the list goes out at once.</summary>
    private static void RemoveEffects(MobHit c, XElement node, IUnit unit)
    {
        if (!SpellEffects.Remove(c.World, unit, SpellCasts.Removes(node, c.Caster.Id), (int)SpellTemplate.Float(node, "charges"))) return;
        SpellEffects.Send(c.World, unit);
        SpellEffects.Refresh(c.World, unit);
    }

    /// <summary>The spell an applyspell/pulsingspell/aura names; logged once and null when spells.xml has none.</summary>
    private static SpellTemplate? Sub(MobHit c, XElement node)
    {
        var name = (string?)node.Attribute("spell");
        if (c.World.Spells?.Template(name) is { } sub) return sub;
        Combat.LogOnce("spell:" + name, $"spell {name} named by {c.Root.Name} is not in spells.xml");
        return null;
    }

    // ---- conditions of the effect nodes ----

    /// <summary>Whether <paramref name="node"/> runs on <paramref name="unit"/> in this Execute: its conditions and its chance, decided once.</summary>
    private static bool Holds(Plan plan, MobHit c, XElement node, IUnit unit)
    {
        var key = (c.Visit, node, unit.Id);
        if (plan.Holds.TryGetValue(key, out var holds)) return holds;
        c = c with { Taken = node.Attribute("effectarearadius") is null ? plan.Taken : plan.Taken.Before };
        holds = node.Elements().Where(IsCondition).All(e => Holds(c, e, unit))
            && (node.Attribute("chance") is null || c.Map.Random.NextDouble() < SpellTemplate.Float(node, "chance", 1));
        plan.Holds[key] = holds;
        return holds;
    }

    private static bool IsCondition(XElement e) => e.Name.LocalName is "not" or "and" or "or" or "Event" || e.Name.LocalName.StartsWith("If", StringComparison.Ordinal);

    /// <summary>
    /// One condition of a spell effect node (the players' runner's set, SpellCasts.Holds, for a mob caster): not/and/or, Event (a
    /// trigger: true), IfSpellActive / IfSpellCategoryActive (who: <see cref="SpellConditions.Who"/>), IfChance,
    /// IfTargetRange, IfTargetType, IfTargetCCEffect, IfSpellEffectActive, IfConsumeCharges; the shared ones (<see cref="SpellConditions"/>); every other one is false, logged once.
    /// </summary>
    private static bool Holds(MobHit c, XElement e, IUnit unit)
    {
        var now = c.Ticks;
        IUnit Who() => SpellConditions.Who(e, Facts(c, unit));
        switch (e.Name.LocalName)
        {
            case "not": return !e.Elements().Where(IsCondition).Any(x => Holds(c, x, unit)); // by3.tf: none of its children holds
            case "and": return e.Elements().Where(IsCondition).All(x => Holds(c, x, unit));
            case "or": return e.Elements().Where(IsCondition).Any(x => Holds(c, x, unit));
            case "Event": return true;
            case "IfChance": return c.Map.Random.NextDouble() < SpellTemplate.Float(e, "value", 1);
            case "IfTargetType": // as a player's, of the unit the effect acts on
                return ((string?)e.Attribute("type") ?? "") switch
                {
                    "mob" => unit is Mob,
                    "player" => unit is Player,
                    "self" => unit == c.Caster,
                    "enemy" => FactsOf(c, unit).Hostile,
                    "friendall" => FactsOf(c, unit).Friend,
                    _ => false, // a group, guild or alliance: no mob has one
                };
            case "IfTargetRange":
                return Compare(e, Vector2.Distance(c.Caster.Position, PositionOf(unit) ?? c.Caster.Position));
            case "IfSpellActive":
            {
                var who = Who();
                who.Effects.Prune(c.World.GameNow);
                var name = (string?)e.Attribute("spell");
                // MOB_IS_TIER_n: a hidden marker (dummy, time 0) of the mob's tier, never cast on our mobs: read from mobs.xml tier
                // (UNDEAD_NECROMANCER_SUMMON_*'s spawnmob nodes per tier, stageD effects batch 3).
                if (who is Mob tiered && name is { } marker && marker.StartsWith("MOB_IS_TIER_", StringComparison.Ordinal)
                    && int.TryParse(marker["MOB_IS_TIER_".Length..], out var wanted) && !tiered.Effects.Spells.Any(s => s.Spell.Name == marker))
                    return tiered.Template.Tier == wanted;
                var mine = SpellTemplate.Bool(e, "casterchargesonly");
                var charges = Math.Max(1, (int)SpellTemplate.Float(e, "atleastcharges", 1));
                if (name is not null && c.Taken?.Stacks.TryGetValue((name, who.Id), out var put) == true && put >= charges) return true; // the hit's own (SpellCasts.Taken)
                return who.Effects.Spells.Any(s => s.Spell.Name == name && (!mine || s.Caster == c.Caster.Id) && s.Live(now) && SpellCasts.Taken.Left(c.Taken, s) >= charges);
            }
            case "IfSpellCategoryActive":
            {
                var category = (string?)e.Attribute("category");
                return Who().Effects.Spells.Any(s => s.Spell.Category == category && s.Live(now) && SpellCasts.Taken.Left(c.Taken, s) > 0);
            }
            case "IfSpellEffectActive":
            {
                var (who, effect, name) = (Who(), (string?)e.Attribute("effectname"), (string?)e.Attribute("spell"));
                return Owned(c, e, who, name).Any(s => SpellCasts.Taken.Left(c.Taken, s) > 0 && s.Subs.Any(sub => s.On(sub, c.World.GameNow) && (string?)sub.Node.Attribute("effectname") == effect));
            }
            case "IfConsumeCharges": // the crystal beetle's token: it retaliates once for each
            {
                var (who, name, charges) = (Who(), (string?)e.Attribute("spell"), Math.Max(1, (int)SpellTemplate.Float(e, "charges", 1)));
                if (Owned(c, e, who, name).FirstOrDefault(s => SpellCasts.Taken.Left(c.Taken, s) >= charges) is not { } entry) return false;
                if (SpellEffects.Remove(c.World, who, s => s == entry, charges))
                {
                    SpellEffects.Send(c.World, who);
                    SpellEffects.Refresh(c.World, who);
                }
                return true;
            }
            case "IfOwnLoadPercent": return Compare(e, 0); // a mob carries nothing
            case "IfTargetCCEffect": // the unit is under that crowd control (stageD effects batch 3)
                return Who().Effects.On(c.World.GameNow).Any(x => x.Sub.CcType == (string?)e.Attribute("type"));
            default:
                if (SpellConditions.Holds(e, Facts(c, unit)) is { } known) return known;
                Combat.LogOnce("mobcond:" + e.Name.LocalName, $"mob spell condition <{e.Name.LocalName}> is not supported yet: read as false");
                return false;
        }
    }

    /// <summary>The live entries of spell <paramref name="name"/> on <paramref name="unit"/>, the mob's own with casterchargesonly.</summary>
    private static IEnumerable<ActiveSpell> Owned(MobHit c, XElement e, IUnit unit, string? name)
    {
        var mine = SpellTemplate.Bool(e, "casterchargesonly");
        unit.Effects.Prune(c.World.GameNow);
        return unit.Effects.Spells.Where(s => s.Spell.Name == name && (!mine || s.Caster == c.Caster.Id) && s.Live(c.Ticks)).ToList();
    }

    private static bool Compare(XElement e, float v) => SpellConditions.Compare(e, v);

    /// <summary>What the shared conditions are asked with: the hit's target as the spell's target, <paramref name="unit"/> as the effect's.</summary>
    private static SpellConditions.Facts Facts(MobHit c, IUnit unit) => new(c.Caster, c.Target ?? unit, unit, c.Map, c.Ticks, c.ChannelTick);

    // ---- areas (SPEC §4.4 item 6) ----

    private sealed record AreaSpawn : ClusterObject;

    private static int _spawns;

    /// <summary>
    /// The area of <paramref name="node"/> in the hit <paramref name="c"/> (SPEC §3 NewSpellEffectArea): origin the mob
    /// (position="atcaster") or the target point; direction castdirection = atan2(dx, dy) of mob → point in [0, 360) (also the default),
    /// casterrotation the mob's facing, else <see cref="SpellAreas.Rotation"/>; from the hit (a channel tick) for time s, a linktochanneling area for the
    /// channel's planned length and only on its first tick. Then a check every world tick and at its shapes' keyframes.
    /// </summary>
    private static void CreateArea(MobHit c, SpellTemplate spell, XElement node, int index)
    {
        var map = c.Map;
        var mob = c.Caster;
        var world = c.World;
        if (map.Grid is null || (mob.Map != map && !c.Posthumous)) return;
        var linked = SpellTemplate.Bool(node, "linktochanneling") && c.Cast is { ChannelEnd: not null } && spell == c.Cast.Channel;
        if (linked && !c.FirstTick) return;
        var here = mob.Position;
        var aim = PositionOf(c.Target) ?? c.Point;
        var origin = (string?)node.Attribute("position") == "atcaster" ? here : aim;
        var yaw = SpellAreas.Rotation(node, here, mob.Direction, aim, c.Target is Player tp ? tp.Facing : 0);
        var ends = new SpellAreas.Ends(here, aim);
        var effectName = (string?)node.Attribute("effect");
        var effect = effectName is null || effectName.Equals("NONE", StringComparison.OrdinalIgnoreCase) ? null : world.Spells?.Template(effectName);
        if (effect is null && effectName is not null && !effectName.Equals("NONE", StringComparison.OrdinalIgnoreCase))
            Combat.LogOnce("spell:" + effectName, $"spell {effectName} of {spell.Name}'s area is not in spells.xml: the area applies nothing");
        var shapes = SpellAreas.Nodes(node).ToList();
        var seconds = linked ? spell.Channel!.Seconds : SpellTemplate.Float(node, "time");
        var area = new MobArea(world.ObjectIds.Next(), new AreaSpawn
        {
            Key = new SpawnKey(map.Cluster, "mobarea", _spawns++), Tile = "", Position = origin, Component = new XElement("spelleffectarea"),
        })
        {
            Owner = mob, Holder = spell, Index = (byte)index, Node = node, Effect = effect, Origin = origin, Shapes = shapes,
            Reach = SpellAreas.ReachOf(node, shapes, origin, ends), Ends = ends, Swept = c.Ticks,
            Yaw = (float)Math.Round(yaw, 3), Start = c.Ticks, End = c.Ticks + SpellCasts.Seconds(seconds), Counter = c.CounterOf(spell),
            Parent = spell == c.Root ? (byte)0 : c.Counter, CastDirection = c.Direction, Ap = c.Ap, Instigator = c.Instigator,
            Channel = linked ? c.Cast : null,
        };
        map.AddObject(area);
        if (linked) c.Cast!.Areas.Add(area);
        Log.Debug("ai", string.Create(CultureInfo.InvariantCulture,
            $"{mob} {spell}: area #{area.Id} [{index}] at ({origin.X:0.##}, {origin.Y:0.##}) facing {area.Yaw:0.#} for {seconds:0.##} s"));
        // The shapes' keyframes (AOE_SLOW_EFFECT's radius 0 → 4 at 1.7 s hits exactly then, SPEC §4.4 item 6).
        foreach (var t in shapes.SelectMany(s => s.Radius.Keys.Concat(s.Outer.Keys).Concat(s.Opening.Keys).Concat(s.Width.Keys).Concat(s.Height.Keys))
            .Select(k => k.T).Where(t => t > 0 && t <= seconds).Distinct())
        {
            var at = area.Start + SpellCasts.Seconds(t);
            map.Timers.At(world.ClockAt(at), () => Tick(world, area, at, chain: false));
        }
        if (!linked && area.End > area.Start) map.Timers.At(world.ClockAt(area.End), () => TimeUp(area));
        Tick(world, area, c.Ticks, chain: true);
    }

    /// <summary>
    /// One check of <paramref name="area"/> at <paramref name="at"/>: a unit of its class (<see cref="AreaClass"/>: enemy the players, friendall the
    /// mobs, all both) inside (its collision radius counted) that its effect acts on (<see cref="Reaches"/>) and that was not there
    /// at the last check gets the effect spell (counter 0, the cast's AP; once per target with applyeffectonlyoncepertarget, at most
    /// maxeffectareatargets; with reapplyeffectifnecessary also one that has it no more), its hit's CastHits listing the spells that reached it; removeonleave takes the effect off a unit that
    /// left. It goes on after its mob's death unless removeoncasterdeath or a channel ends it (<see cref="OwnerGone"/>). <paramref name="chain"/>: the per-tick check, which sets the next one.
    /// </summary>
    private static void Tick(World world, MobArea area, long at, bool chain)
    {
        if (area.Gone || area.Map is not { } map) return;
        var mob = area.Owner;
        if ((!mob.Dead && (mob.Map != map || mob.Removed)) || (area.Channel is null && area.End > area.Start && at >= area.End) || area.Channel is { Over: true })
        {
            Remove(area);
            return;
        }
        if (chain) map.Timers.At(world.Clock.Now + world.Config.TickTime, () => Tick(world, area, world.GameNow, chain: true));
        var node = area.Node;
        if (SpellAreas.Collides(node) && at >= area.Swept)
        {
            var struck = SpellAreas.Struck(world, map, area.Shapes, area.Origin, area.Yaw, area.Start, area.Swept, at, area.Ends);
            area.Swept = at;
            if (struck is { } wall)
            {
                if (world.Spells?.Template((string?)node.Attribute("landscapecollisioneffect")) is { } burst)
                    Execute(Hit(null, wall) with { Source = wall }, burst);
                Remove(area);
                return;
            }
        }
        var once = SpellTemplate.Bool(node, "applyeffectonlyoncepertarget");
        var max = (int)SpellTemplate.Float(node, "maxeffectareatargets");
        var again = SpellTemplate.Bool(node, "reapplyeffectifnecessary");
        var inside = new Dictionary<long, SpellTemplate?>();
        MobHit Hit(IUnit? unit, Vector2 point) => new(mob, map, area.Holder, 0, area.Ap, unit, point, at)
            { ListHits = true, Depth = 1, Source = area.Origin, Direction = area.CastDirection, Instigator = area.Instigator, Posthumous = mob.Dead };
        bool There(IUnit u, out SpellTemplate? acts)
        {
            acts = area.Effect;
            if (!SpellAreas.Inside(area.Shapes, area.Reach, area.Origin, area.Yaw, area.Start, PositionOf(u)!.Value, SizeOf(world, u), at, area.Ends, out var shape)) return false;
            if (shape?.Override is { } other) acts = SpellAreas.Other(world, other);
            return true;
        }
        var bare = Hit(null, area.Origin);
        bool Takes(SpellTemplate acts, IUnit u) => u == mob ? Kind(acts, u) : Reaches(bare, acts, u);
        var units = UnitsOf(bare, area.Class ??= AreaClass(node, area.Effect, area.Instigator is not null)).ToList();
        TargetCount? reached = null; // those inside now, counted at its first hit of the check
        foreach (var u in units)
        {
            if (!There(u, out var acts)) continue;
            inside[u.Id] = acts;
            if (acts is not { } effect) continue;
            if ((area.InsideLast.TryGetValue(u.Id, out var was) && was == effect && !u.Effects.Reclaim(effect, mob.Id) && !(again && Faded(u, effect, mob.Id, at)))
                || (once && area.Applied.Contains(u.Id)) || (max > 0 && area.Hits >= max)) continue;
            if (!Takes(effect, u)) continue;
            area.Applied.Add(u.Id);
            if (u == mob || !SpellEffects.Immune(u, effect, at, mob.Id) && u is not Mob { Immune: true }) area.Hits++; // an immune one takes no place, as in a player's area
            reached ??= AoeEscalation.OfArea(node, units.Count(q => There(q, out var on) && on is not null && Takes(on, q)));
            if (SpellTemplate.Bool(node, "interruptscasting")) // the area itself ends the casts of who comes in
            {
                if (u is Player cut) SpellCasts.InterruptPlayer(cut, at, "interruptscasting");
                else if (u != mob) SpellCasts.InterruptMob((Mob)u);
            }
            Execute(Hit(u, PositionOf(u)!.Value) with { Reached = reached.Value }, effect);
            if (area.Gone) return;
        }
        if (SpellTemplate.Bool(node, "removeonleave", true)) // true without one, as a player's area (spell-check SPEC §2.2)
            foreach (var (id, left) in area.InsideLast)
                if (left is not null && !(inside.TryGetValue(id, out var still) && still == left))
                    TakeOff(world, Find(map, id), left, mob);
        area.InsideLast.Clear();
        foreach (var (id, with) in inside) area.InsideLast[id] = with;
        if (max > 0 && area.Hits >= max && SpellTemplate.Bool(node, "deletewhenmaxtargetshit")) Remove(area);
    }

    /// <summary>reapplyeffectifnecessary: <paramref name="unit"/> has none of <paramref name="spell"/> left and is not being pushed (the treasures push whoever stays at them again).</summary>
    private static bool Faded(IUnit unit, SpellTemplate spell, long caster, long now) =>
        !(unit.Effects.Forced is { } forced && forced.End > now) && !unit.Effects.Spells.Any(s => s.Spell == spell && s.Caster == caster && s.Live(now));

    /// <summary>Takes <paramref name="spell"/> by <paramref name="mob"/> off <paramref name="unit"/> (removeonleave): its list goes out.</summary>
    private static void TakeOff(World world, IUnit? unit, SpellTemplate spell, Mob mob)
    {
        if (unit is null || !SpellEffects.Remove(world, unit, s => s.Spell == spell && s.Caster == mob.Id)) return;
        SpellEffects.Send(world, unit);
        SpellEffects.Refresh(world, unit);
    }

    /// <summary>The areas of <paramref name="mob"/> that <paramref name="match"/> selects leave (removespelleffectareasoftarget, stageD effects batch 3).</summary>
    private static void RemoveAreas(Mob mob, Func<MobArea, bool> match)
    {
        if (mob.Map is not { } map) return;
        foreach (var area in map.Objects.Values.OfType<MobArea>().Where(a => a.Owner == mob && !a.Gone && match(a)).ToList()) Remove(area);
    }

    /// <summary>
    /// removespelleffectareasaffectingtarget ownedby="caster" spell effectarearadius maxareasremoved (stageD effects batch 3; the heretic
    /// crossbows and the ballista's mines): the mob's areas that touch <paramref name="unit"/> (its position + effectarearadius + the character's
    /// collision radius) leave, at most maxareasremoved (0 = all).
    /// </summary>
    private static void RemoveAffecting(MobHit c, XElement node, IUnit unit)
    {
        if (PositionOf(unit) is not { } at) return;
        var now = c.World.GameNow;
        var radius = SpellTemplate.Float(node, "effectarearadius") + c.World.CollisionRadius;
        var max = (int)SpellTemplate.Float(node, "maxareasremoved");
        var n = 0;
        RemoveAreas(c.Caster, a => (max <= 0 || n < max) && SpellAreas.Fits(a.Holder, a.Node, (string?)node.Attribute("spell"), null)
            && SpellAreas.Inside(a.Shapes, a.Reach, a.Origin, a.Yaw, a.Start, at, radius, now, a.Ends, out _) && ++n > 0);
    }

    /// <summary>
    /// chainspell (stageD effects batch 3; the chain lightnings of the undead archer boss, the keepers' axes and wisps): <c>spell</c> runs on
    /// <paramref name="first"/> (target self: the nearest of its chaintarget class within maxdistance), then every interval on the unit of that class (enemy without one:
    /// the players; all: the mobs too, MOB_HG_DEMON_WATCHER_CHAIN_SPHERE) nearest the last within maxdistance (not the last one; with onlyuniquetargets, the client's default, none hit before), maxcount times in all while one is found.
    /// times in all, as the players' chain (SpellCasts.Chain): the mob itself is a link of a chain over all or its friends when the spell does
    /// something to it (the statue's sphere), and the chain is drawn by the same NewChainSpell (115) and UpdateChainSpell (116); before, it
    /// had none (mob-spell-check SPEC §2.8). <paramref name="index"/>: the node's client index.
    /// </summary>
    private static void Chain(MobHit c, XElement node, int index, IUnit first)
    {
        if (Sub(c, node) is not { } spell) return;
        var max = Math.Max(1, (int)SpellTemplate.Float(node, "maxcount", 1));
        var reach = SpellTemplate.Float(node, "maxdistance");
        var interval = SpellTemplate.Float(node, "interval");
        var unique = SpellTemplate.Bool(node, "onlyuniquetargets", true);
        var cls = SpellTargets.Parse((string?)node.Attribute("chaintarget") ?? "enemy");
        var hit = new HashSet<long>();
        IUnit? Nearest(Vector2 from, IUnit? last, long now) => UnitsOf(c with { Ticks = now }, cls)
            .Where(u => u != last && !(u == c.Caster && (last is null || !Reaches(c, spell, u))) && !(unique && hit.Contains(u.Id)) && Kind(spell, u)
                && Vector2.Distance(PositionOf(u)!.Value, from) <= reach + SizeOf(c.World, u))
            .OrderBy(u => Vector2.DistanceSquared(PositionOf(u)!.Value, from)).FirstOrDefault();
        var start = first != c.Caster ? first : Nearest(c.Caster.Position, null, c.Ticks);
        if (start is null) return;
        var chain = c.World.ObjectIds.Next();
        c.Caster.SendAround(new NewChainSpellEvent
        {
            cvp = chain, cvq = c.Caster.Position, cvr = spell.Id, cvs = (byte)index, cvt = 0, cvu = c.Caster.Id, cvv = c.Ticks, cvw = [start.Id],
        });
        void Hop(int k, IUnit target, long ticks)
        {
            if (Silent(c) || target.Map != c.Map || target is Player p && !Valid(p, c.Map, ticks) || target is Mob { Dead: true }) return;
            hit.Add(target.Id);
            if (k > 0) c.Caster.SendAround(new UpdateChainSpellEvent { d2m = chain, d2n = target.Id });
            Execute(c with { Target = target, Point = PositionOf(target)!.Value, Ticks = ticks, Depth = c.Depth + 1, ListHits = false, Cast = null }, spell);
            if (k + 1 >= max || Nearest(PositionOf(target)!.Value, target, ticks) is not { } next) return;
            var at = ticks + SpellCasts.Seconds(interval);
            SpellCasts.At(c.World, c.Map, at, () => Hop(k + 1, next, at));
        }
        Hop(0, start, c.Ticks);
    }

    /// <summary>Takes <paramref name="area"/> off its map (a Leave to every client that knows it); a removeonleave area takes its effect off the players inside.</summary>
    public static void Remove(MobArea area)
    {
        if (area.Gone) return;
        area.Gone = true;
        if (area.Map is not { } map) return;
        if (SpellTemplate.Bool(area.Node, "removeonleave") && area.Owner.World is { } world)
            foreach (var (id, effect) in area.InsideLast)
                if (effect is not null) TakeOff(world, Find(map, id), effect, area.Owner);
        map.RemoveObject(area);
        Log.Debug("ai", $"area #{area.Id} of {area.Holder} left");
    }

    /// <summary>The area's time is up: it leaves, and a triggerspell for SpellEffectAreaRemoved_EndedNormally in its shape (the flame elemental's bubble nobody took) is cast where it was.</summary>
    private static void TimeUp(MobArea area)
    {
        if (area.Gone) return;
        var (mob, map) = (area.Owner, area.Map);
        Remove(area);
        if (map is null || mob.World is not { Spells: { } spells } world) return;
        foreach (var trigger in area.Node.Descendants("triggerspell").Where(t => (string?)t.Attribute("event") == "SpellEffectAreaRemoved_EndedNormally"))
            if (spells.Template((string?)trigger.Attribute("name")) is { } spell)
                Execute(new MobHit(mob, map, spell, 0, area.Ap, null, area.Origin, world.GameNow) { Depth = 1, Direction = area.CastDirection, Instigator = area.Instigator, Posthumous = mob.Dead }, spell);
    }

    /// <summary>
    /// The areas of <paramref name="mob"/> that end with it: at its death those with removeoncasterdeath, at a reset those with removeoncasterreset, both times
    /// a channel's. The others stay for their time, the client's default of both being false (bm3.oh; mob-spell-check SPEC §2.4): the earth mother's
    /// magma pools, the mines, the arrow rain under way.
    /// </summary>
    public static void OwnerGone(Mob mob, bool death)
    {
        if (mob.Map is not { } map) return;
        foreach (var area in map.Objects.Values.OfType<MobArea>().Where(a => a.Owner == mob).ToList())
            if (area.Channel is not null || SpellTemplate.Bool(area.Node, death ? "removeoncasterdeath" : "removeoncasterreset"))
                Remove(area);
    }

    /// <summary><paramref name="mob"/> leaves <paramref name="map"/> (<see cref="SpawnManager.Despawn"/>): a living one takes its areas with it, a corpse those with removewhencastergone; and what its spells left on units, the same way.</summary>
    internal static void Gone(Map map, Mob mob)
    {
        foreach (var area in map.Objects.Values.OfType<MobArea>().Where(a => a.Owner == mob).ToList())
            if (!mob.Dead || SpellTemplate.Bool(area.Node, "removewhencastergone")) Remove(area);
        if (mob.World is { } world) SpellEffects.CasterGone(world, map, mob.Id, mob.Dead ? s => s.EndsWhenCasterGone : s => s.EndsWhenCasterGone || s.EndsWithCasterDeath);
    }

    // ---- aura ----

    /// <summary>
    /// An aura sub-effect of <paramref name="entry"/> on <paramref name="unit"/> (the mob itself, BURNAURA; a player, MOB_MORGANA_INFESTOR; another mob,
    /// MOB_AVALON_HIGHPRIEST_SHADOW_PING): while it is in force, every world tick each unit of its spell's class (none and all: whoever one of its nodes
    /// acts on) within auraradius (+ its collision radius) of the carrier, and within auraconeangle of its facing, that has just come in gets the
    /// aura's spell (counter 0), at most maxauratargets (25) at a time, once with applyeffectonlyoncepertarget, again with reapplyeffectifnecessary
    /// once it has none left; removeonleave takes it off a unit that leaves, and off all at its end; deletewhenmaxtargetshit: the aura ends with its last target.
    /// </summary>
    private static void Aura(MobHit c, ActiveSpell entry, SubEffect sub, IUnit unit)
    {
        var node = sub.Node;
        var world = c.World;
        if (Sub(c, node) is not { } spell) return;
        var mob = c.Caster;
        var map = c.Map;
        var generation = ++sub.Generation;
        var radius = SpellTemplate.Float(node, "auraradius", 5);
        var cone = SpellTemplate.Float(node, "auraconeangle");
        var leave = SpellTemplate.Bool(node, "removeonleave", true); // the client's defaults (bjx.oh; spell-check SPEC §2.2)
        var most = (int)SpellTemplate.Float(node, "maxauratargets", 25);
        var once = SpellTemplate.Bool(node, "applyeffectonlyoncepertarget");
        var again = SpellTemplate.Bool(node, "reapplyeffectifnecessary");
        var cls = SpellTargets.Parse(spell.Target);
        if (cls is SpellTargets.Cls.None or SpellTargets.Cls.Ground) cls = SpellTargets.Cls.All;
        var last = new HashSet<long>();
        var applied = new HashSet<long>();
        void Tick()
        {
            var now = world.GameNow;
            var on = unit.Map == map && unit is not (Mob { Dead: true } or Player { Combat.Down: not null }) && sub.Generation == generation && unit.Effects.Contains(entry) && entry.On(sub, now);
            var inside = new HashSet<long>();
            if (on)
            {
                var hit = new MobHit(mob, map, entry.Spell, 0, entry.Ap, null, PositionOf(unit)!.Value, now) { Depth = c.Depth + 1, Source = unit == mob ? null : PositionOf(unit), Instigator = c.Instigator, Posthumous = mob.Dead };
                var here = hit.Point;
                var facing = unit is Mob m ? m.Direction : ((Player)unit).Facing;
                foreach (var u in UnitsOf(hit, cls).ToList())
                {
                    var at = PositionOf(u)!.Value;
                    if (Vector2.Distance(here, at) > radius + SizeOf(world, u) || (cone > 0 && u != unit && Off(here, facing, at) > cone / 2)) continue;
                    if (most > 0 && inside.Count >= most) break;
                    if (!Reaches(hit, spell, u)) continue;
                    inside.Add(u.Id);
                    if ((last.Contains(u.Id) && !u.Effects.Reclaim(spell, mob.Id) && !(again && Faded(u, spell, mob.Id, now))) || (once && applied.Contains(u.Id))) continue;
                    applied.Add(u.Id);
                    Execute(hit with { Target = u, Point = at }, spell);
                    if (most <= 0 || applied.Count < most || !SpellTemplate.Bool(node, "deletewhenmaxtargetshit")) continue;
                    if (SpellEffects.Remove(world, unit, s => s == entry))
                    {
                        SpellEffects.Send(world, unit);
                        SpellEffects.Refresh(world, unit);
                    }
                    return;
                }
            }
            if (leave && (on || SpellTemplate.Bool(node, "removeonleave"))) // at its own end only where the data says so, as before
                foreach (var id in last.Where(id => !inside.Contains(id)))
                    TakeOff(world, Find(map, id), spell, mob);
            last = inside;
            if (on) map.Timers.At(world.Clock.Now + world.Config.TickTime, Tick);
        }
        Tick();
    }

    /// <summary>How many degrees <paramref name="at"/> lies off a unit's <paramref name="facing"/> at <paramref name="from"/>.</summary>
    private static double Off(Vector2 from, float facing, Vector2 at)
    {
        var d = at - from;
        if (d.LengthSquared() < 1e-6f) return 0;
        return Math.Abs(((Math.Atan2(d.X, d.Y) * 180 / Math.PI - facing) % 360 + 540) % 360 - 180);
    }
}
