using System.Numerics;
using System.Text.Json;
using AlbionLocal.Photon;
using AlbionLocal.Server;
using AlbionLocal.Server.Data;
using AlbionLocal.Server.Entities;
using AlbionLocal.Server.Game;
using AlbionLocal.Server.Protocol;
using AlbionLocal.Server.Systems;
using static AlbionLocal.SelfTest.AlbionTests;
using static AlbionLocal.SelfTest.CombatTest;

namespace AlbionLocal.SelfTest;

/// <summary>
/// Every spell of every wearable item on a test server (--sweep=&lt;file&gt;), not a test: each active spell is cast from its slot through the
/// request's checks, once among mobs and a friendly player and once at a hostile one, each with everyone healthy and with everyone hurt and the
/// caster hit and stunned right after the cast, and once more with every charge its spells ask for (IfSpellActive, IfConsumeCharges, …) on both sides; with its multispell follow-ups and auto attacks. Each passive is worn through the same.
/// The shapeshifter forms' own spells and passives come after a shapeshift. One JSON line per run says what came of it (damage and heals per unit and
/// spell, the entries listed with their effects in force, moves, areas, shields, refusals, warnings, exceptions), to be read against the client's
/// descriptions (analysis/work/spell-check/SPEC.md §3). --sweep-only=&lt;text&gt;: the spells whose name contains it, or a part of all
/// of them (2/6: every sixth, from the second), or the forms' own (forms), to run several processes at once.
/// </summary>
public static class SpellSweep
{
    private sealed class Seen
    {
        public string Spell = "", Item = "", Mode = "", Press = "";
        public int Slot;
        public bool Passive;
        public List<string> Multi = [];
        public SortedDictionary<string, double> Damage = new(StringComparer.Ordinal), Heal = new(StringComparer.Ordinal), Energy = new(StringComparer.Ordinal);
        public SortedSet<string> Entries = new(StringComparer.Ordinal), Effects = new(StringComparer.Ordinal), Areas = new(StringComparer.Ordinal), Events = new(StringComparer.Ordinal);
        public SortedDictionary<string, double> Moved = new(StringComparer.Ordinal);
        public List<string> Warnings = [];
        public string? Error;
    }

    public static int Run(string path, string? only)
    {
        var spells = Client.Spells!;
        var part = only?.Split('/').Select(s => int.TryParse(s, out var n) ? n : 0).ToArray() is [> 0, > 0] p ? p : null;
        if (part is not null) only = null;
        var forms = only == "forms"; // the shapeshifter forms' own
        if (forms) only = "SHAPESHIFT_";
        var done = new HashSet<string>(StringComparer.Ordinal);
        var runs = new List<(ItemTemplate Item, int List, SpellTemplate Spell, SpellTemplate? Shift)>();
        foreach (var item in Client.Items.All.Where(i => i.Enchantment == 0 && i.SpellLists.Length > 0 && i.Slot is "mainhand" or "offhand" or "head" or "armor" or "shoes" or "cape")
                     .OrderBy(i => i.Tier == 4 ? 0 : 1).ThenBy(i => i.Tier).ThenBy(i => i.Index))
            for (var list = 0; list < item.SpellLists.Length; list++)
                foreach (var name in item.SpellLists[list])
                    if (spells.Template(name) is { } spell && (only is null || name.Contains(only, StringComparison.OrdinalIgnoreCase)) && done.Add(name))
                        runs.Add((item, list, spell, null));
        foreach (var (item, list, shift, _) in runs.ToList())
            if (shift.Effects.FirstOrDefault(e => e.Name.LocalName == "transformation") is { } node && Client.Shapes!.Find((string?)node.Attribute("type")) is { Full: true } shape)
                foreach (var name in shape.Spells.Concat(shape.Passives))
                    if (spells.Template(name) is { } own && done.Add(own.Name)) runs.Add((item, list, own, shift));
        if (forms) runs.RemoveAll(r => r.Shift is null);
        if (part is [var index, var count]) runs = [.. runs.Where((_, i) => i % count == index - 1)];
        Console.WriteLine($"{runs.Count} spells of {runs.Select(r => r.Item.Name).Distinct().Count()} items");
        using var file = new StreamWriter(path);
        var options = new JsonSerializerOptions { IncludeFields = true };
        var n = 0;
        foreach (var (item, list, spell, shift) in runs)
        {
            foreach (var hostile in new[] { false, true })
                foreach (var state in new[] { "", "hurt", "primed" })
                    file.WriteLine(JsonSerializer.Serialize(One(item, list, spell, hostile, state, shift), options));
            if (++n % 50 == 0) Console.WriteLine($"  {n}");
        }
        return 0;
    }

    private static Seen One(ItemTemplate item, int list, SpellTemplate spell, bool hostile, string state, SpellTemplate? shift)
    {
        var passive = spell.Kind == "passivespell";
        var seen = new Seen { Spell = spell.Name, Item = item.Name, Mode = ((hostile ? "foe " : "mobs ") + state).Trim(), Passive = passive };
        var log = Path.GetTempFileName();
        Log.SetFile(log);
        try
        {
            Cast(seen, item, list, spell, hostile, state, passive, shift);
        }
        catch (Exception e)
        {
            seen.Error = e.ToString();
        }
        finally
        {
            Log.SetFile(null);
        }
        seen.Warnings.AddRange(File.ReadAllLines(log).Where(l => !l.StartsWith("----", StringComparison.Ordinal) && (l.Contains("[combat]") || l.Contains("Error"))).Select(l => l[13..]).Distinct());
        foreach (var f in new[] { log, log + ".lock" })
            try { File.Delete(f); } catch (IOException) { }
        return seen;
    }

    /// <summary>The first active spell of an item's list.</summary>
    private static string? First(IReadOnlyList<string> list) => list.FirstOrDefault(n => Client.Spells!.Template(n)?.Kind is "activespell");

    /// <summary>The spells whose charges the conditions of <paramref name="spell"/> and of the spells it leads to ask for.</summary>
    internal static IReadOnlyCollection<SpellTemplate> Charges(SpellTemplate spell)
    {
        var spells = Client.Spells!;
        var (been, found, todo) = (new HashSet<string> { spell.Name }, new Dictionary<string, SpellTemplate>(), new Queue<SpellTemplate>([spell]));
        while (todo.TryDequeue(out var next) && been.Count < 60)
            foreach (var node in next.Effects.SelectMany(e => e.DescendantsAndSelf()))
                foreach (var name in node.Attributes().Select(a => a.Value))
                {
                    if (spells.Template(name) is not { } other) continue;
                    if (node.Name.LocalName is "IfSpellActive" or "IfConsumeCharges" or "IfCharge")
                    {
                        if (node.Parent?.Name.LocalName != "not") found[name] = other;
                    }
                    else if (been.Add(name)) todo.Enqueue(other);
                }
        if (spell.ChargesSpell is { } paid && spells.Template(paid) is { } own) found[paid] = own;
        return found.Values;
    }

    private static void Cast(Seen seen, ItemTemplate item, int list, SpellTemplate spell, bool hostile, string state, bool passive, SpellTemplate? shift)
    {
        var hurt = state == "hurt";
        using var arena = new Arena(config: new ServerConfig { JoinByCharacterId = true, PvpMode = PvpMode.Official, PvpSpells = true, FactionWarfare = new FactionWarfareOptions { Outposts = false } },
            pvp: new ClusterPvp(PvpRule.PvpAllowed, PlayersAreLethal: false));
        var world = arena.World;
        var place = item.Slot switch { "mainhand" => 0, "offhand" => 1, "head" => 2, "armor" => 3, "shoes" => 4, _ => 6 };
        var names = new string?[Math.Max(3, list + 1)];
        names[list] = (shift ?? spell).Name;
        var worn = new InventoryItem(item.Name)
        {
            Active = passive && shift is null ? [.. item.SpellLists.Select(First)] : [.. names], Passive = passive && shift is null ? [.. names] : [],
        };
        arena.Setup = c =>
        {
            if (hostile) c.Flag = Pvp.Red;
            if (place != 0)
            {
                foreach (var (slot, name) in passive ? new[] { (0, "T4_MAIN_SWORD"), (2, "T4_HEAD_LEATHER_SET1"), (3, "T4_ARMOR_LEATHER_SET1"), (4, "T4_SHOES_LEATHER_SET1") } : [(0, "T4_MAIN_SWORD")])
                    c.Equipment[slot] = new InventoryItem(name) { Active = [.. Client.Items!.Find(name)!.SpellLists.Select(First)], Passive = [] };
                c.Equipment[place] = worn;
            }
        };
        var (session, peer, me) = arena.Join("Caster", worn);
        arena.Setup = c => { if (hostile) c.Flag = Pvp.Red; };
        var (_, _, other) = arena.Join("Other", new InventoryItem("T4_MAIN_SWORD") { Passive = [] });
        var map = me.Map!;
        var here = SpellMovement.PositionOf(me, world.GameNow);
        other.Teleport(here + (hostile ? new Vector2(2.5f, 0) : new Vector2(1.5f, -1.5f)), 0, DateTime.UtcNow);
        var mobs = hostile ? new List<Mob>() : [arena.Spawn("T4_MOB_UNDEAD_SOLDIER_VETERAN", new Vector2(2.5f, 0)), arena.Spawn("T4_MOB_UNDEAD_SOLDIER_VETERAN", new Vector2(4, 1.5f))];
        void Prime(IUnit unit)
        {
            foreach (var charge in Charges(spell))
                SpellEffects.Apply(world, unit, charge, me.Id, 100, 100, world.GameNow,
                    [.. charge.Effects.Select((node, i) => SpellEffects.Make(world, me, 100, 100, node, i, unit, world.GameNow)).Where(s => s is not null)], charges: 99);
            SpellEffects.Send(world, unit);
        }
        arena.Run(0.2);
        if (shift is not null)
        {
            lock (world.Sync)
            {
                if (state == "primed") Prime(me);
                if (SpellCasts.Check(me, SpellCheckTest.Slots(me), (byte)list, shift.Id, 0, here, 1, world.GameNow).Cast is { } change) SpellCasts.Start(me, change);
            }
            arena.Run(0.2);
        }
        lock (world.Sync)
        {
            foreach (var mob in mobs)
            {
                mob.Health.Max = 100000;
                mob.Health.Set(hurt ? 20000 : 60000, world.GameNow);
            }
            foreach (var p in new[] { me, other }) p.Health.Set(p.Health.Max * (hurt ? 0.2f : 0.6f), world.GameNow);
            me.Energy.Set(me.Energy.Max * 0.8f, world.GameNow);
            if (state == "primed")
                foreach (var unit in new IUnit[] { me, other }.Concat(mobs)) Prime(unit);
        }
        var units = new List<(string Name, IUnit Unit)> { ("me", me), (hostile ? "foe" : "friend", other) };
        units.AddRange(mobs.Select((m, i) => ("mob" + (i + 1), (IUnit)m)));
        var from = units.ToDictionary(u => u.Name, u => SpellMovement.PositionOf(u.Unit, world.GameNow));
        var mark = peer.Events.Count;
        var slots = Shapes.Slots(me);
        seen.Slot = passive ? -1 : Array.IndexOf(slots, spell.Id);
        if (!passive && seen.Slot < 0)
        {
            seen.Press = "not in a slot";
            return;
        }

        IUnit? TargetOf(SpellTemplate s) => SpellTargets.Parse(s.Target) switch
        {
            SpellTargets.Cls.Ground or SpellTargets.Cls.None => null,
            SpellTargets.Cls.Self => me,
            _ when s.Target.StartsWith("friend", StringComparison.Ordinal) => hostile ? me : other,
            _ => hostile ? other : mobs[0],
        };
        CastRefusal Press(byte slot, int id)
        {
            lock (world.Sync)
            {
                if (world.Spells!.Template(id) is not { } s) return CastRefusal.NoSpell;
                var now = world.GameNow;
                var target = TargetOf(s);
                var aim = SpellMovement.PositionOf(target is null || target == me ? hostile ? other : mobs[0] : target, now);
                var (cast, why) = SpellCasts.Check(me, slots, slot, id, target?.Id ?? 0, aim, 7, now, place: s.PlacedThenTurned ? aim : null);
                if (cast is not null) SpellCasts.Start(me, cast);
                return why;
            }
        }
        void Look()
        {
            lock (world.Sync)
            {
                var now = world.GameNow;
                foreach (var (name, unit) in units)
                {
                    foreach (var entry in unit.Effects.Spells)
                    {
                        seen.Entries.Add($"{name}:{entry.Spell.Name} x{entry.Stacks}");
                        foreach (var sub in entry.Subs)
                            if (sub.Active && entry.On(sub, now)) seen.Effects.Add($"{name}:{sub.CcType ?? sub.Tag}{(sub.Attribute is { Length: > 0 } a ? " " + a + (sub.Value < 0 ? " -" : " +") : "")}");
                    }
                    var moved = Vector2.Distance(from[name], SpellMovement.PositionOf(unit, now));
                    if (moved > 0.2 && moved > seen.Moved.GetValueOrDefault(name)) seen.Moved[name] = Math.Round(moved, 1);
                }
                foreach (var area in map.Objects.Values.OfType<SpellArea>()) seen.Areas.Add(area.Holder.Name);
            }
        }

        if (!passive) seen.Press = Press((byte)seen.Slot, spell.Id).ToString();
        for (var step = 1; step <= 240; step++) // 12 s
        {
            arena.Run(0.05);
            Look();
            lock (world.Sync)
            {
                var now = world.GameNow;
                var foe = hostile ? (IUnit)other : mobs[0];
                if (step % 30 == 20 && me.Combat.Down is null) // an auto attack every 1.5 s
                    Send(session, new AttackStartRequest { wf = now, co = foe.Id, cp = 0 });
                if ((hurt ? step is 8 or 12 or 16 or 45 : step is 45 or 65 or 85) && me.Map == map) // hits taken
                    if (hostile) Pvp.Damage(other, me, 40, EffectType.Physical, HitOrigin.Direct, -1, now, null);
                    else Combat.DamagePlayer(mobs[0], me, 40, EffectType.Physical, HitOrigin.Direct, -1, now);
                if (step == (hurt ? 20 : 130)) // and a stun
                    SpellEffects.Apply(world, me, world.Spells!.Template("KNOCKOUT")!, foe.Id, 100, 100, now,
                        [.. world.Spells!.Template("KNOCKOUT")!.Effects.Select((node, i) => SpellEffects.Make(world, foe, 100, 100, node, i, me, now))]);
                if (step % 20 == 10 && me.Combat.Multi.FirstOrDefault() is { Value: { } m } open && seen.Multi.Count < 6)
                    seen.Multi.Add($"{open.Key} {m.Spell.Name}: {Press(open.Key, m.Spell.Id)}");
                if (passive && step % 10 == 5)
                    for (var s = shift is null ? 0 : Shape.FirstSlot; s < (shift is null ? 6 : slots.Length); s++)
                        if (slots[s] > 0 && world.Spells!.Template(slots[s]) is { } next && !next.Name.StartsWith("SHAPESHIFT_", StringComparison.Ordinal) && me.Combat.Cooldowns.GetValueOrDefault((short)slots[s]) <= now && me.Combat.Cast is null)
                            Press((byte)s, slots[s]);
            }
        }
        string Who(long id) => units.FirstOrDefault(u => u.Unit.Id == id).Name ?? "someone";
        string What(Dictionary<byte, object?> p, byte key) => p.TryGetValue(key, out var v) && v is not null && world.Spells!.Template(Convert.ToInt32(v)) is { } s ? s.Name : "-";
        foreach (var (code, p) in Since(peer, mark))
        {
            switch (code)
            {
                case EventCodes.HealthUpdate:
                    if (!p.ContainsKey(2)) break; // no change (a fully absorbed hit)
                    var change = (double)F(p, 2);
                    var into = change < 0 ? seen.Damage : seen.Heal;
                    var key = $"{Who(L(p, 0))}:{What(p, 7)}";
                    into[key] = Math.Round(into.GetValueOrDefault(key) + change, 1);
                    break;
                case EventCodes.EnergyUpdate when p.ContainsKey(2):
                    var by = $"{Who(L(p, 0))}:{What(p, 6)}";
                    seen.Energy[by] = Math.Round(seen.Energy.GetValueOrDefault(by) + F(p, 2), 1);
                    break;
            }
            seen.Events.Add(code.ToString());
        }
    }
}
