using System.Numerics;
using System.Xml.Linq;
using AlbionLocal.Photon;
using AlbionLocal.Server.Data;
using AlbionLocal.Server.Entities;
using AlbionLocal.Server.Protocol;

namespace AlbionLocal.Server.Systems;

/// <summary>
/// A multispell in force on a CharacterSpellSlot (stageD effects batch 2): the follow-up <see cref="Spell"/> the slot casts, the spell
/// whose node set it (<see cref="Holder"/>, ReplaceSpellSlotWithMultiSpell key 0), until <see cref="End"/>; castableonlyonce ends it
/// with its cast. The rest of the node's fields: spell-check SPEC §2.13.
/// </summary>
public sealed record MultiSlot(SpellTemplate Spell, SpellTemplate Holder, long End, bool Once, byte Index = 0)
{
    /// <summary>timewindow, seconds.</summary>
    public float Window { get; init; }

    /// <summary>timeoutcooldown: the slot's cooldown in seconds when the window ends without the follow-up.</summary>
    public float Timeout { get; init; }

    /// <summary>refundlapsedtimewindowexpenditure: the part of the window gone by comes off the follow-up's cooldown.</summary>
    public bool Refund { get; init; }

    /// <summary>extendtimewindowaftersuccessfulcastbyseconds, for a window with more than one cast.</summary>
    public float Extend { get; init; }

    /// <summary>The spell the slot holds by itself, whose cooldown the window's is; 0 = not known.</summary>
    public short Base { get; init; }

    /// <summary>The slot it is on.</summary>
    public byte Slot { get; init; }

    /// <summary>blockspellslots: "others", "all" or slot names; empty = none.</summary>
    public string Blocking { get; init; } = "";

    /// <summary>Whether <paramref name="slot"/> cannot cast while it is open.</summary>
    public bool Blocks(byte slot) => Blocking switch
    {
        "" => false,
        "others" => slot != Slot,
        "all" => true,
        var names => names.Split([' ', ',', ';', '|'], StringSplitOptions.RemoveEmptyEntries).Any(n => Passives.SlotOf(n) == slot),
    };
}

/// <summary>
/// A stored target of storetargets (stageN spells2): its tag (null: none), the unit (null: a point), where and until a
/// GameTimeStamp, plus the client id/class and storage kind carried by StoredTargetsUpdate.
/// </summary>
public sealed record StoredTarget(string? Tag, IUnit? Unit, Vector2 Point, long Until,
    long TargetId = 0, byte TargetClass = 0, byte StoredType = 0)
{
    /// <summary>The spell area that was stored; null for a unit or a point.</summary>
    public SpellArea? Area { get; init; }

    /// <summary>Where it is: the unit, the middle of an area that flies (FLAME_ORB's, which its recast detonates and teleports to), or the point.</summary>
    public Vector2 At(long now) => Unit is { } unit ? SpellMovement.PositionOf(unit, now)
        : Area is { Gone: false } area && area.Shapes.FirstOrDefault(s => s.Moves) is { } shape
            ? shape.Frame(area.Origin, area.Yaw, Math.Max(0, (now - area.Start) / (double)TimeSpan.TicksPerSecond), area.Ends).Center : Point;
}

/// <summary>
/// The instant effects of stageD effects batch 2 and 3 (SPEC §7) that the effect tree runs (<see cref="Run"/>): multispell and
/// cancelmultispell, teleport, resetcooldowns and setcooldowns, the threat effects (changeaggro, maketargettopthreat, matchhighestthreatlevel),
/// interruptcast, chainspell, applyrandomspell, endtransformation, terminatetogglespells, setcrowdcontroldiminishingreturns, spawnmob
/// (<see cref="Summons"/>), removespelleffectareasinarea (<see cref="SpellAreas.RemoveInArea"/>); generateloot runs with the other
/// inventory item tags (<see cref="Consumables.Award"/>). The passive tags (buff, weightbonus, resourcegatheringbuff,
/// applyeffectoneventpassive, pulsingspellpassive, healonhitpassive, dummypassive) run through <see cref="Passives"/>.
/// </summary>
public static partial class SpellCasts
{
    /// <summary>TRIPLE_KICK's hostile-player drag: enemies in the area go along the cast direction after the damage pulses.</summary>
    private static void Drag(Plan plan, SpellContext c, SpellTemplate spell, XElement node, int index)
    {
        var p = c.Caster;
        if (p.Map is not { } map) return;
        var here = SpellMovement.PositionOf(p, c.Ticks);
        var line = c.Point - here;
        var dir = line.LengthSquared() > 0.0001f
            ? Vector2.Normalize(line)
            : new Vector2(MathF.Sin(p.Facing * MathF.PI / 180), MathF.Cos(p.Facing * MathF.PI / 180));
        var distance = Math.Max(SpellTemplate.Float(node, "mindistance"), line.Length()) + SpellTemplate.Float(node, "dragpositionoffset");
        distance = Math.Min(distance, spell.CastRange > 0 ? spell.CastRange : distance);
        var to = here + dir * distance;
        var speed = SpellTemplate.Float(node, "movespeed", 10);
        var seconds = (string?)node.Attribute("ruleset") == "constanttime"
            ? Math.Max(0.05, SpellTemplate.Float(node, "mindistance", distance) / Math.Max(0.01f, speed))
            : Vector2.Distance(here, to) / Math.Max(0.01f, speed);
        var victims = Targets(c, node).OfType<Player>()
            .Where(q => q != p && !Blocked(plan, c, spell, q))
            .Distinct()
            .ToList();
        var delay = spell.Effects
            .Where(e => e.Name.LocalName == "pulsingspell" && (string?)e.Attribute("target") == "self")
            .Select(e => SpellTemplate.Float(e, "initialinterval")
                + (Math.Max(1, (int)SpellTemplate.Float(e, "count", 1)) - 1) * SpellTemplate.Float(e, "interval"))
            .DefaultIfEmpty(0)
            .Max();
        var start = c.Ticks + Seconds(delay);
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

    /// <summary>
    /// leaveisland (LEAVE_ISLAND) teleports the caster on an island to the island's home point; smartclusterqueuejoin only tells the
    /// player: this server has no cluster queue. By the effect's tag, not the spell's name.
    /// </summary>
    private static void Journey(SpellContext c, SpellTemplate spell, string tag)
    {
        var p = c.Caster;
        if (p.Map is null || p.IsBot) return;
        if (tag == "leaveisland")
        {
            if (p.World.Islands.Find(p.Map.Cluster) is { } island)
                p.Session.Teleport(p.World.Islands.HomeOf(island, p.Character), $"spell:{spell.Name}");
            return;
        }
        Combat.LogOnce("smartqueue", "JOIN_SMART_CLUSTER_QUEUE: this server has no cross-cluster queue");
        Expeditions.Tell(p, "Smart cluster queue is not used on this server.");
    }

    /// <summary>The passivespell tags: they act through the worn items (<see cref="Passives"/>), never in an effect tree.</summary>
    public static readonly IReadOnlySet<string> PassiveTags = new HashSet<string>(StringComparer.Ordinal)
    {
        "buff", "weightbonus", "resourcegatheringbuff", "applyeffectoneventpassive", "pulsingspellpassive", "healonhitpassive", "dummypassive",
    };

    // ---- stored targets (stageN spells2: storetargets, removestoredtargets, target="storedtarget") ----

    /// <summary>
    /// storetargets target maxtargets tag time targettype: the node's units (enemy, friendall, enemyunmounted: the context's unit) or, for
    /// target="ground" (targettype spelleffectarea), the centre of the caster's newest live area of this spell (AFTER_IMAGE's image where it
    /// was cast, ICE_SCULPTURE's, FLAME_ORB's on its way), else the cast's point; kept under the tag for <c>time</c> seconds, at most maxtargets per tag (the oldest go).
    /// </summary>
    private static void Store(SpellContext c, SpellTemplate spell, XElement node)
    {
        var p = c.Caster;
        var tag = (string?)node.Attribute("tag") is { Length: > 0 } t ? t : null;
        var until = c.Ticks + Seconds(SpellTemplate.Float(node, "time", 1));
        var most = Math.Max(1, (int)SpellTemplate.Float(node, "maxtargets", 1));
        p.Combat.Stored.RemoveAll(s => s.Until <= c.Ticks);
        var cls = (byte)SpellTargets.Parse((string?)node.Attribute("target"));
        if ((string?)node.Attribute("target") == "ground")
        {
            var area = c.Map.Objects.Values.OfType<SpellArea>().Where(a => a.Owner == p && a.Holder == spell && !a.Gone).MaxBy(a => a.Start);
            p.Combat.Stored.Add(new StoredTarget(tag, null, area?.Origin ?? c.Point, until, area?.Id ?? 0, cls, 1) { Area = area });
        }
        else
            foreach (var target in Targets(c, node))
            {
                var unit = target ?? p;
                p.Combat.Stored.Add(new StoredTarget(tag, unit, SpellMovement.PositionOf(unit, c.Ticks), until, unit.Id, cls, 0));
            }
        var mine = p.Combat.Stored.Where(s => s.Tag == tag).ToList();
        var old = mine.Take(Math.Max(0, mine.Count - most)).ToList();
        foreach (var removed in old) p.Combat.Stored.Remove(removed);
        SendStored(p, mine.Except(old), old.Select(s => s.TargetId));
    }

    /// <summary>removestoredtargets numberoftargets tag: the oldest stored targets of the tag (none: of any tag) go.</summary>
    private static void RemoveStored(SpellContext c, XElement node)
    {
        var tag = (string?)node.Attribute("tag") is { Length: > 0 } t ? t : null;
        var count = Math.Max(1, (int)SpellTemplate.Float(node, "numberoftargets", 1));
        var removed = c.Caster.Combat.Stored.Where(s => tag is null || s.Tag == tag).Take(count).ToList();
        foreach (var s in removed) c.Caster.Combat.Stored.Remove(s);
        SendStored(c.Caster, [], removed.Select(s => s.TargetId));
    }

    /// <summary>Sends the added stored targets and the ids this update removed to the caster's client (event 23).</summary>
    private static void SendStored(Player p, IEnumerable<StoredTarget> added, IEnumerable<long> removed)
    {
        var targets = added.ToList();
        var gone = removed.Where(id => id != 0).Distinct().ToArray();
        if (targets.Count == 0 && gone.Length == 0) return;
        p.Session.Send(new StoredTargetsUpdateEvent
        {
            ddn = p.Id,
            d0j = [.. targets.Select(s => s.TargetId)],
            d0k = [.. targets.Select(s => s.Until)],
            d0l = [.. targets.Select(s => s.TargetClass)],
            d0m = [.. targets.Select(s => s.StoredType)],
            d0n = [.. targets.Select(s => s.Tag ?? "")],
            d0o = gone,
        });
    }

    /// <summary>
    /// The newest live stored target of <paramref name="p"/> for <paramref name="spell"/>'s storedtargettag (none: any tag): a unit still on
    /// its map and alive (a mob not dead, a player not knocked down), else a point; null when there is none.
    /// </summary>
    public static StoredTarget? Stored(Player p, SpellTemplate spell, long now)
    {
        p.Combat.Stored.RemoveAll(s => s.Until <= now);
        return p.Combat.Stored.LastOrDefault(s => (spell.StoredTargetTag is null || s.Tag == spell.StoredTargetTag)
            && s.Unit switch { null => true, Mob m => !m.Dead && !m.Removed && m.Map == p.Map, Player q => q.Map == p.Map && q.Combat.Down is null, _ => false });
    }

    // ---- multispell (ReplaceSpellSlotWithMultiSpell 457) ----

    /// <summary>
    /// multispell spell slot timewindow castableonlyonce (bow E SPEEDARCHER_KITE → SPEEDARCHER_KITE_MULTI_DASH): the slot casts
    /// <c>spell</c> until hit + timewindow; the caster gets ReplaceSpellSlotWithMultiSpell (457) {0 the holding spell, 1 the node's client
    /// effect index, 2 Int64 the window's end} (114814: 5 of 5 captured {0 SPEEDARCHER_KITE, 1 0, 2 = CastFinished key 5 + 8.08 s}; key 1
    /// read as the index, as NewSpellEffectArea key 5: the captured node is index 0). The client swaps the slot itself, turns it back at the
    /// end and puts it on timeoutcooldown then (ct4.c 0x1809b0a60), which holds here too (<see cref="Lapse"/>; spell-check SPEC §2.13).
    /// preservepreviousmultispelltimewindow (DUAL_NATURE_FLIP/FLOP) keeps the end of the window the slot has. autoactivatenextmultispell is the
    /// client's own (it aims the follow-up at once) [assume].
    /// </summary>
    private static void Multi(SpellContext c, SpellTemplate spell, XElement node, int index)
    {
        var p = c.Caster;
        if (Passives.SlotOf((string?)node.Attribute("slot")) is not { } slot || p.World.Spells?.Template((string?)node.Attribute("spell")) is not { } next)
        {
            Combat.LogOnce("multi:" + spell.Name, $"multispell of {spell.Name} on slot {(string?)node.Attribute("slot")} is not supported (unknown slot or spell)");
            return;
        }
        // A successful Knuckle Counter ends its defensive channel so the client leaves the channel state and accepts W2.
        if (spell.Name == "KNUCKLE_COUNTER_MULTI" && p.Combat.Channel is { Template.Name: "KNUCKLE_COUNTER_CHANNELING" })
            EndChannel(p, ChannelEnd.Completed);
        var window = SpellTemplate.Float(node, "timewindow", 20);
        var end = SpellTemplate.Bool(node, "preservepreviousmultispelltimewindow") && p.Combat.Multi.TryGetValue(slot, out var running) ? running.End : c.Ticks + Seconds(window);
        p.Combat.Multi[slot] = new MultiSlot(next, spell, end, SpellTemplate.Bool(node, "castableonlyonce"), (byte)index)
        {
            Window = window, Timeout = SpellTemplate.Float(node, "timeoutcooldown", 1), Refund = SpellTemplate.Bool(node, "refundlapsedtimewindowexpenditure"),
            Extend = SpellTemplate.Float(node, "extendtimewindowaftersuccessfulcastbyseconds", 1), Base = OwnSpell(p, slot), Slot = slot,
            Blocking = ((string?)node.Attribute("blockspellslots") ?? "").Trim().ToLowerInvariant(),
        };
        p.Session.Send(new ReplaceSpellSlotWithMultiSpellEvent { dva = spell.Id, dvb = (byte)index, dvc = end, Extra = new() { [1] = (byte)index } }); // key 1 sent at 0 too, as captured
        if (spell.Name == "KNUCKLE_COUNTER_MULTI")
            Log.Info("combat", $"'{p.Character.Name}' Knuckle Counter ready: stored target "
                + $"{Stored(p, next, c.Ticks)?.Unit?.Id ?? 0}, W2 -> {next} for {(end - c.Ticks) / (double)TimeSpan.TicksPerSecond:0.#} s");
        Log.Debug("combat", $"'{p.Character.Name}' slot {slot}: {next} until its window ends");
    }

    /// <summary>
    /// cancelmultispell slot withcooldown (stageD effects batch 3; DASHKICK_FOLLOW_UP mainhand1, AFTER_IMAGE_REMOVE shoes; the client's defaults: every
    /// slot, with the cooldown): the multispell window on that slot of the caster ends now; CancelMultiSpellSlots (511) {0 [slots], 1 with the
    /// cooldown, 2 the window's rest on top of it, 3 the cooldown factor, 4 now}, read from its handler (ctp.af 0x180995030, a48.u 0x1808f2170;
    /// not captured). Key 2 true [infer]: the slot is then ready when it would have been, had the window run out, as after an item change (a48.u
    /// 0x1808f2060); spell-check SPEC §2.13.
    /// </summary>
    private static void CancelMulti(SpellContext c, XElement node)
    {
        var p = c.Caster;
        var name = (string?)node.Attribute("slot") ?? "all";
        var now = p.World.GameNow;
        Lapse(p, now);
        var slots = p.Combat.Multi.Keys.Where(s => name == "all" || Passives.SlotOf(name) == s).ToList();
        if (slots.Count == 0) return;
        var cooldown = SpellTemplate.Bool(node, "withcooldown", true);
        var factor = CooldownFactorOf(p);
        foreach (var slot in slots)
        {
            p.Combat.Multi.Remove(slot, out var m);
            var span = (long)((Math.Max(0, m!.End - now) + Seconds(m.Timeout)) * (double)factor);
            if (cooldown) Cooldown(p, m.Base > 0 ? m.Base : m.Holder.Id, now + span, span);
        }
        p.Session.Send(new CancelMultiSpellSlotsEvent { bt8 = [.. slots.Select(s => (int)s)], bt9 = cooldown, bua = cooldown, bub = factor, buc = now });
    }

    /// <summary>The spell <paramref name="slot"/> holds by its item (no multispell); 0 = none.</summary>
    private static short OwnSpell(Player p, byte slot) =>
        Shapes.Slots(p) is var slots && slot < slots.Length && slots[slot] > 0 ? (short)slots[slot] : (short)0;

    /// <summary>
    /// The multispell windows of <paramref name="p"/> that ran out before <paramref name="now"/> (150 ms late allowed; not while their follow-up is
    /// being cast, ct4.c 0x1809b0a60), or whose item has gone: the slot is its own spell's again, on cooldown until the window's end +
    /// timeoutcooldown × the cooldown factor (HOLYSHIELD: recastdelay 0, 4 s, then 21 s). The client does it by itself; nothing is sent.
    /// </summary>
    internal static void Lapse(Player p, long now)
    {
        if (p.Combat.Multi.Count == 0) return;
        foreach (var (slot, m) in p.Combat.Multi.ToList())
        {
            if (p.Combat.Cast?.Slot == slot || now <= m.End + Early.Ticks && (m.Base == 0 || m.Base == OwnSpell(p, slot))) continue;
            p.Combat.Multi.Remove(slot);
            var span = Seconds(m.Timeout * CooldownFactorOf(p));
            Cooldown(p, m.Base > 0 ? m.Base : m.Holder.Id, m.End + span, span);
        }
    }

    /// <summary>
    /// refundlapsedtimewindowexpenditure ("elapsed time before recasting is refunded", HOLYSHIELD): the seconds of the window gone by at the end of
    /// <paramref name="cast"/>, its follow-up, at most its cooldown; 0 for any other cast.
    /// </summary>
    private static double MultiRefund(Player p, PendingCast cast)
    {
        if (!p.Combat.Multi.TryGetValue(cast.Slot, out var m) || m.Spell != cast.Spell || !m.Refund) return 0;
        var lapsed = m.Window - Math.Max(0, m.End - cast.End) / (double)TimeSpan.TicksPerSecond;
        return Math.Clamp(lapsed, 0, RecastOf(p, cast.Spell, cast.Source));
    }

    /// <summary>The spell slot <paramref name="slot"/> casts at <paramref name="now"/>: its multispell window's follow-up while that is open, else its own; -1 = none.</summary>
    internal static int SlotSpell(Player p, int[] slots, int slot, long now) =>
        p.Combat.Multi.TryGetValue((byte)slot, out var m) && now <= m.End ? m.Spell.Id : slot < slots.Length ? slots[slot] : -1;

    /// <summary>Whether the window on <paramref name="slot"/> still takes <paramref name="spellId"/>, its follow-up (150 ms late allowed).</summary>
    internal static bool MultiAllows(Player p, byte slot, int spellId, long start) =>
        p.Combat.Multi.TryGetValue(slot, out var m) && m.Spell.Id == spellId && start <= m.End + Early.Ticks;

    /// <summary>
    /// A finished cast of a multispell's follow-up (ct4.c 0x1809b0310): its window ends when it is castableonlyonce or over (its own
    /// multispell, if any, sets the next one at its hit), else it goes on, extendtimewindowaftersuccessfulcastbyseconds longer.
    /// </summary>
    private static void MultiCast(Player p, PendingCast cast)
    {
        if (!p.Combat.Multi.TryGetValue(cast.Slot, out var m) || m.Spell != cast.Spell) return;
        if (m.Once || cast.End > m.End && m.Extend <= 0) p.Combat.Multi.Remove(cast.Slot);
        else if (m.Extend > 0) p.Combat.Multi[cast.Slot] = m with { End = Math.Max(m.End, cast.End) + Seconds(m.Extend) };
    }

    // ---- teleport (blink, SPEC §5.2) ----

    /// <summary>
    /// teleport (MOUNTSPELL_BAT_BLINK, the blink shoes) at client index <paramref name="index"/>: the caster stands at the aim point (a
    /// ground spell) or its target, pulled in to castrange; Teleport (event 4) to the caster and its observers
    /// (<see cref="SpellMovement.Teleport"/>: the client's own handler cyl.aft puts its player there), then the node's endeffect
    /// runs there. The caster lands on open ground (<see cref="SpellMovement.Landing"/>, public issue #27): at the aim when no tile
    /// blocks it — whatever lies in between, a blink is not a path — else on the near edge of the water, rock or cluster border it
    /// was aimed into; a blink with no open ground on its line is dropped together with its endeffect, so one into a rock mass does
    /// nothing instead of putting the caster inside it.
    /// </summary>
    private static void Blink(SpellContext c, SpellTemplate spell, XElement node, int index)
    {
        var p = c.Caster;
        var from = SpellMovement.PositionOf(p, c.Ticks);
        var to = spell.Target == "ground" || c.Target is null ? c.Point : SpellMovement.PositionOf(c.Target, c.Ticks);
        var d = Vector2.Distance(from, to);
        if (spell.CastRange > 0 && d > spell.CastRange) to = from + (to - from) * (spell.CastRange / d);
        if (p.Map is { } map)
        {
            if (SpellMovement.Landing(p.World, map, from, to) is not { } spot) return;
            to = spot;
        }
        if (Vector2.Distance(from, to) < 0.01f) return;
        SpellMovement.Teleport(c, spell, to, index);
        if ((string?)node.Attribute("endeffect") is { } name && p.World.Spells?.Template(name) is { } end)
            Execute(c with { Point = to, Target = null, Depth = c.Depth + 1 }, end);
    }

    // ---- resetcooldowns ----

    /// <summary>
    /// resetcooldowns slot amount relative (PASSIVE_CAPE_CAERLEON_EFFECT: mainhand1 fully; slot="all", the default, every spell slot): the cooldown of the
    /// slot's spell ends amount s earlier or, relative, earlier by that share of its whole length (a48.u 0x1808f29b0; WEAPON_SPRINT "refunds 15 % of
    /// the cooldown"; spell-check SPEC §2.11); SpellCooldownUpdate (249) {0 [slot], 1 [the new end], 2
    /// [new end − its length], 3 [its recast, ticks], 4 [0]} to the caster (the layout of the captured 249, 45 s of recast and 41.65 s between
    /// keys 2 and 1), one entry per changed slot. <paramref name="set"/>: setcooldowns (batch 3; PANTHER_CLAWS_COOLDOWN_PENALTY
    /// 15 s on offhandormainhand3, SHAPE_IMP_REBIRTH_EFFECT 60 s): the slot's cooldown is amount s (relative: × its recast) × the cooldown factor from now,
    /// running or not (a48.u 0x1808f1e90). Then key 2 is now and key 3 the time set before the factor (not captured).
    /// </summary>
    private static void ResetCooldowns(SpellContext c, XElement node, bool set = false)
    {
        var p = c.Caster;
        var name = (string?)node.Attribute("slot") ?? "all";
        var slots = Shapes.Slots(p);
        IEnumerable<byte> wanted = name == "all" ? Enumerable.Range(0, slots.Length).Select(i => (byte)i)
            : Passives.SlotOf(name) is { } one ? [one] : [];
        var now = p.World.GameNow;
        Lapse(p, now);
        var amount = Math.Max(0, SpellTemplate.Float(node, "amount", 1));
        var factor = CooldownFactorOf(p);
        var relative = SpellTemplate.Bool(node, "relative");
        List<byte> changed = [];
        List<long> ends = [], starts = [], spans = [];
        foreach (var slot in wanted)
        {
            if (slot >= slots.Length || p.World.Spells?.Template(slots[slot]) is not { } spell) continue;
            var span = Seconds(RecastOf(p, spell, Combat.SpellSource(p.Inventory, slot)));
            long left, whole;
            if (set)
            {
                span = relative ? (long)(span * (double)amount) : Seconds(amount); // setcooldowns: running or not
                left = whole = (long)(span * (double)factor);
            }
            else
            {
                if (!p.Combat.Cooldowns.TryGetValue(spell.Id, out var end) || end <= now) continue;
                whole = p.Combat.CooldownSpans.TryGetValue(spell.Id, out var known) && known > 0 ? known : Math.Max(end - now, (long)(span * (double)factor));
                left = Math.Max(0, end - now - (relative ? (long)(whole * (double)amount) : Seconds(amount)));
            }
            p.Combat.Cooldowns[spell.Id] = now + left;
            p.Combat.CooldownSpans[spell.Id] = whole;
            if (whole <= 0) continue; // nothing to show
            changed.Add(slot);
            ends.Add(now + left);
            starts.Add(now + left - whole);
            spans.Add(span > 0 ? span : whole);
        }
        if (changed.Count == 0) return;
        p.Session.Send(new SpellCooldownUpdateEvent { dy7 = [.. changed], dy8 = [.. ends], dy9 = [.. starts], dza = [.. spans], dzb = new byte[changed.Count] });
    }

    /// <summary>
    /// The spell cooldowns on entering a cluster (stageP SPEC §2.4, clustertype spellcooldownsonenteringseconds, 15 s in the yellow, red and
    /// black zones): every gear spell slot (0-5, not the potion and food slots [infer: "spell cooldowns"; capture R6]) whose spell runs no
    /// longer cooldown is put on <paramref name="seconds"/> from now; SpellCooldownUpdate (249) as <see cref="ResetCooldowns"/> sends it (key 3
    /// the larger of the recast and the time set). Returns the slots changed.
    /// </summary>
    public static int EnterCooldowns(Player p, double seconds)
    {
        if (seconds <= 0) return 0;
        var slots = p.Session.SpellSlots(p.Inventory);
        var now = p.World.GameNow;
        var left = Seconds(seconds);
        Lapse(p, now);
        List<byte> changed = [];
        List<long> ends = [], starts = [], spans = [];
        for (byte slot = 0; slot < Math.Min(6, slots.Length); slot++)
        {
            if (p.World.Spells?.Template(slots[slot]) is not { } spell) continue;
            if (p.Combat.Cooldowns.TryGetValue(spell.Id, out var end) && end >= now + left) continue;
            p.Combat.Cooldowns[spell.Id] = now + left;
            p.Combat.CooldownSpans[spell.Id] = left;
            var span = Math.Max(Seconds(RecastOf(p, spell, Combat.SpellSource(p.Inventory, slot))), left);
            changed.Add(slot);
            ends.Add(now + left);
            starts.Add(now + left - span);
            spans.Add(span);
        }
        if (changed.Count > 0)
            p.Session.Send(new SpellCooldownUpdateEvent { dy7 = [.. changed], dy8 = [.. ends], dy9 = [.. starts], dza = [.. spans], dzb = new byte[changed.Count] });
        return changed.Count;
    }

    /// <summary>
    /// The rate the cooldowns of <paramref name="p"/> run at has changed (<see cref="CooldownRateOf"/>: FLARE_EFFECT −0.66 for 5 s, "Cooldown Rate
    /// decreased"; a channelled SUMMONER_CD_REDUCTION; an off hand taken off, recorded at a harvest's tool; spell-check SPEC §2.19, §2.24): what is left of each one running takes old / new rate as long. The client gets SpellCooldownUpdate with the
    /// slots and the new ends alone: it keeps each sweep where it is and stretches the rest (cze.aft 0x180a0bb30 → a48.ab 0x1808f1a90). A cooldown
    /// started meanwhile is stretched by <see cref="CooldownFactorOf"/>.
    /// </summary>
    internal static void CooldownRate(Player p, long now)
    {
        var rate = CooldownRateOf(p, now);
        var stretch = p.Combat.CooldownRate / rate;
        if (stretch <= 0) p.Combat.CooldownRate = rate; // its first stats: the saved cooldowns are what is left already
        if (stretch <= 0 || Math.Abs(stretch - 1) < 1e-6) return;
        Lapse(p, now);
        p.Combat.CooldownRate = rate;
        long Later(long end) => end <= now ? end : now + (long)((end - now) * stretch);
        foreach (var (id, end) in p.Combat.Cooldowns.Where(c => c.Value > now).ToList())
        {
            p.Combat.Cooldowns[id] = Later(end);
            if (p.Combat.CooldownSpans.TryGetValue(id, out var span)) p.Combat.CooldownSpans[id] = (long)(span * stretch);
        }
        foreach (var (slot, cooldown) in p.Combat.SlotCooldowns.ToList()) p.Combat.SlotCooldowns[slot] = cooldown with { End = Later(cooldown.End) };
        var slots = Shapes.Slots(p);
        var running = Enumerable.Range(0, slots.Length).Where(i => p.Combat.Cooldowns.GetValueOrDefault((short)slots[i]) > now).ToList();
        if (running.Count > 0)
            p.Session.Send(new SpellCooldownUpdateEvent { dy7 = [.. running.Select(i => (byte)i)], dy8 = [.. running.Select(i => p.Combat.Cooldowns[(short)slots[i]])] });
    }

    // ---- threat ----

    /// <summary>
    /// The mobs a threat tag acts on (changeaggro, maketargettopthreat, matchhighestthreatlevel): target "self" means the caster's
    /// threat, on the context's mob (HAMMER_SHOVE_SWING_EFFECT, an enemy effect of an area: the hit mob) or, with aggroradius, on every
    /// attackable mob within it of the caster (PBAOE_PULL_EFFECT 7 m, TAUNT); "allmobs" with aggroradius the same (the
    /// POTION_MOB_RESET_P* value −999: off every threat list near); any other target as <see cref="Targets"/>. None for a bot caster.
    /// </summary>
    private static List<IUnit?> ThreatTargets(SpellContext c, XElement node)
    {
        if (c.Caster.IsBot && !c.Caster.IsCompanion) return []; // bots never fight mobs (a companion's TAUNT does pull) (stageJ pvp-spells SPEC §2.9): a bot's TAUNT pulls none onto it
        var target = (string?)node.Attribute("target") ?? "";
        if (target is not ("self" or "allmobs")) return Targets(c, node);
        var radius = SpellTemplate.Float(node, "aggroradius");
        if (radius <= 0)
            return target == "self" && c.Target is Mob { Attackable: true } mob ? [mob] : [];
        var at = SpellMovement.PositionOf(c.Caster, c.Ticks);
        return [.. c.Map.Objects.Values.OfType<Mob>().Where(m => m.Attackable && Vector2.Distance(m.Position, at) <= radius + m.Template.CollisionRadius)];
    }

    /// <summary>
    /// The threat effects on <paramref name="mob"/> (stageD effects batch 2): changeaggro value (+ value threat for the caster, the hammer
    /// and bear smashes; a negative value takes it off), maketargettopthreat factor (the caster's threat to the highest × factor, the
    /// client's default 1.31 (bmf.oh), plus one: it takes over the target), matchhighestthreatlevel factor (the caster's threat up to the
    /// highest × factor, the same default, bmg.oh: TAUNT and HAMMERWHIRLWIND2 name none; spell-check SPEC §2.6). An idle mob starts to
    /// fight the caster (<see cref="AI.MobAI.AddThreat"/>).
    /// </summary>
    private static void Threat(SpellContext c, XElement node, Mob mob)
    {
        const float ThreatFactor = 1.31f;
        var p = c.Caster;
        var top = mob.Threat.Count == 0 ? 0 : mob.Threat.Values.Max();
        var mine = mob.Threat.GetValueOrDefault(p);
        var add = node.Name.LocalName switch
        {
            "changeaggro" => SpellTemplate.Float(node, "value"),
            "maketargettopthreat" => Math.Max(0, top * SpellTemplate.Float(node, "factor", ThreatFactor) + 1 - mine),
            _ => Math.Max(0, top * SpellTemplate.Float(node, "factor", ThreatFactor) - mine),
        };
        if (add < 0 && !mob.Threat.ContainsKey(p)) return; // nothing to take off: an idle mob is not pulled by it
        mob.AI.AddThreat(p, add);
        if (node.Name.LocalName == "maketargettopthreat" && mob.Threat.ContainsKey(p)) mob.TargetId = p.Id;
    }

    /// <summary>interruptcast on a mob: its cast under way (not finished yet) is cancelled, CastCancel {1 true} (unless interruptiblebyspell="false").</summary>
    internal static void InterruptMob(Mob mob)
    {
        if (mob.AI is AI.BehaviourAI ai) ai.Interrupt();
    }

    /// <summary>
    /// interruptcast or an interruptscasting hit on player <paramref name="q"/> (stageJ pvp-spells SPEC §2.5, phase 2): unless notinterruptible,
    /// its cast under way is cancelled (CastCancel {1 true} to it, {1 true, 9 0} to its observers), its channel ends (ChannelingEnded {1 2}),
    /// and its flag cast and execute end (<see cref="Flagging.Interrupt"/>). A cast or channel whose spell (a channel's parent) has
    /// interruptiblebyspell="false" goes on (the client's descriptions of 18 of them: "can't be interrupted"; ICEBLOCK2 stuns its own caster in an
    /// "uninterruptable channel"; spell-check SPEC §2.25), and a castablewhenstunned one goes on in a stun. A module's interrupt ends any.
    /// </summary>
    internal const string ByModule = "a module";

    internal static void InterruptPlayer(Player q, long now, string why)
    {
        if (SpellEffects.NotInterruptible(q, now)) return;
        bool GoesOn(SpellTemplate spell) => why != ByModule && (!spell.InterruptibleBySpell || (why == "stunned" && spell.CastableWhenStunned));
        if (q.Combat.Cast is { } cast && !GoesOn(cast.Spell)) Cancel(q, cast, interrupted: true);
        if (q.Combat.Channel is { } channel && !GoesOn(channel.Parent)) EndChannel(q, ChannelEnd.Interrupted);
        Flagging.Interrupt(q, why);
    }

    // ---- batch 3: effects on a unit, chains, random picks ----

    /// <summary>
    /// The batch-3 effects on one <paramref name="unit"/> of the node's targets: endtransformation (SHAPESHIFT_HUMAN: every entry with a
    /// transformation in force goes, the list at once), terminatetogglespells (a player's toggles end, as TerminateToggleSpell) and
    /// setcrowdcontroldiminishingreturns (<see cref="SpellEffects.SetDiminishing"/>).
    /// </summary>
    private static void OnUnit(SpellContext c, XElement node, IUnit unit)
    {
        var world = c.Caster.World;
        var now = world.GameNow;
        switch (node.Name.LocalName)
        {
            case "endtransformation":
                if (!SpellEffects.Remove(world, unit, s => s.Subs.Any(sub => s.On(sub, now) && sub.Tag == "transformation"))) break;
                SpellEffects.Send(world, unit);
                SpellEffects.Refresh(world, unit);
                break;
            case "terminatetogglespells":
                if (unit is Player p) EndToggles(p, ToggleEnd.Terminated);
                break;
            case "setcrowdcontroldiminishingreturns":
                SpellEffects.SetDiminishing(unit, node, now);
                break;
        }
    }

    /// <summary>applyrandomspell: one of its applyspell children whose conditions hold, picked at random (the dice, the shrine buffs); null = none.</summary>
    private static SpellTemplate? PickRandom(SpellContext c, XElement node)
    {
        var options = node.Elements("applyspell").Where(e => Conditions(c, e)).ToList();
        return options.Count == 0 ? null : Sub(c, options[c.Map.Random.Next(options.Count)]);
    }

    /// <summary>
    /// chainspell spell chaintarget maxcount maxdistance interval onlyuniquetargets (stageD effects batch 3; DARKMATTER, ARCANE_CHAIN_MISSILE,
    /// CHAINDASH, PASSIVE_CAPE_THETFORD_CHAIN): <c>spell</c> runs on the first target (the context's unit when it matches chaintarget,
    /// else the unit nearest the caster within maxdistance that does), then every interval on the next, the matching unit nearest the last
    /// within maxdistance (not the last one; with onlyuniquetargets none hit before), maxcount times in all while one is found. chaintarget
    /// is a class (<see cref="SpellTargets.Effect"/>; absent = enemy; stageJ pvp-spells SPEC §2.6): enemy and all hop over the mobs, friendall
    /// (CELESTIAL_SPHERE) over the caster and its Friends; the chained spell's own class narrows by kind. NewChainSpell (115) creates
    /// the visual chain and UpdateChainSpell (116) adds each later target before its hit. <paramref name="allowed"/>: whether the parent spell reaches the first target (its spellimmunity, as
    /// <see cref="Blocked"/>); the hops after it check only their own spell.
    /// </summary>
    private static void Chain(SpellContext c, XElement node, int index, Func<IUnit, bool> allowed)
    {
        if (Sub(c, node) is not { } spell) return;
        var cls = SpellTargets.Parse((string?)node.Attribute("chaintarget"));
        if (cls == SpellTargets.Cls.None) cls = SpellTargets.Cls.Enemy;
        bool Fits(IUnit u, long now) => SpellTargets.Effect(cls, SpellTargets.Of(c.Caster, u, now)) && SpellTargets.Kind(spell, u);
        var max = Math.Max(1, (int)SpellTemplate.Float(node, "maxcount", 1));
        var reach = SpellTemplate.Float(node, "maxdistance");
        var interval = SpellTemplate.Float(node, "interval");
        var unique = SpellTemplate.Bool(node, "onlyuniquetargets", true);
        var first = Fits(c.Unit, c.Ticks) ? c.Unit : Nearest(c, SpellMovement.PositionOf(c.Caster, c.Ticks), reach, null, [], Fits);
        if (first is null || !allowed(first)) return;
        var hit = new HashSet<long>();
        var chainId = c.Caster.World.ObjectIds.Next();
        var origin = SpellMovement.PositionOf(c.Caster, c.Ticks);
        c.Caster.SendAround(new NewChainSpellEvent
        {
            cvp = chainId,
            cvq = origin,
            cvr = spell.Id,
            cvs = (byte)index,
            cvt = 0,
            cvu = c.Caster.Id,
            cvv = c.Ticks,
            cvw = [first.Id],
        });
        void Hop(int k, IUnit target, long ticks)
        {
            if (c.Caster.Map != c.Map || c.Caster.Combat.Down is not null || target.Map != c.Map || !Fits(target, ticks)) return;
            hit.Add(target.Id);
            var at = SpellMovement.PositionOf(target, ticks);
            if (k > 0) c.Caster.SendAround(new UpdateChainSpellEvent { d2m = chainId, d2n = target.Id });
            Execute(c with { Target = target == c.Caster ? null : target, Point = at, Ticks = ticks, Depth = c.Depth + 1 }, spell);
            if (k + 1 >= max || Nearest(c, at, reach, target, unique ? hit : [], Fits) is not { } next) return;
            var later = ticks + Seconds(interval);
            At(c.Caster.World, c.Map, later, () => Hop(k + 1, next, later));
        }
        Hop(0, first, c.Ticks);
    }

    /// <summary>
    /// The unit nearest <paramref name="from"/> within <paramref name="reach"/> (+ its collision radius) that <paramref name="fits"/> the chain:
    /// a mob or a player or bot, not <paramref name="last"/> nor one of <paramref name="skip"/>.
    /// </summary>
    private static IUnit? Nearest(SpellContext c, Vector2 from, float reach, IUnit? last, HashSet<long> skip, Func<IUnit, long, bool> fits)
    {
        IUnit? best = null;
        var bestDistance = float.MaxValue;
        void Consider(IUnit u, Vector2 at, float radius)
        {
            var d = Vector2.DistanceSquared(at, from);
            if (u == last || skip.Contains(u.Id) || d >= bestDistance || Vector2.Distance(at, from) > reach + radius || !fits(u, c.Ticks)) return;
            best = u;
            bestDistance = d;
        }
        foreach (var m in c.Map.Objects.Values.OfType<Mob>()) Consider(m, m.Position, m.Template.CollisionRadius);
        foreach (var q in c.Map.Characters) Consider(q, SpellMovement.PositionOf(q, c.Ticks), c.Caster.World.CollisionRadius);
        return best;
    }
}
