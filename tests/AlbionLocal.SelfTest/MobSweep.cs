using System.Numerics;
using System.Text.Json;
using AlbionLocal.Photon;
using AlbionLocal.Server;
using AlbionLocal.Server.AI;
using AlbionLocal.Server.Data;
using AlbionLocal.Server.Entities;
using AlbionLocal.Server.Game;
using AlbionLocal.Server.Protocol;
using AlbionLocal.Server.Systems;
using static AlbionLocal.SelfTest.AlbionTests;
using static AlbionLocal.SelfTest.CombatTest;

namespace AlbionLocal.SelfTest;

/// <summary>
/// Every spell of the mobs on a test server (--sweep=&lt;file&gt; --sweep-mobs), not a test: each spell of a script, spawn or flight is cast by the first mob of
/// mobs.xml that has it, each death spell and kill reward by killing that mob, at a player 3 m away with a second player and two other mobs beside them;
/// once healthy, once with everyone hurt, once with the charges its conditions ask for on all, once 1 m and once 8 m away. Blows go both ways meanwhile. One JSON line per run says what came of
/// it, to be read against the client's data (analysis/work/mob-spell-check/SPEC.md). --sweep-only as with the items' sweep (<see cref="SpellSweep"/>).
/// </summary>
public static class MobSweep
{
    private sealed class Seen
    {
        public string Spell = "", Mob = "", How = "", Mode = "";
        public SortedDictionary<string, double> Damage = new(StringComparer.Ordinal), Heal = new(StringComparer.Ordinal), Energy = new(StringComparer.Ordinal), Moved = new(StringComparer.Ordinal);
        public SortedSet<string> Entries = new(StringComparer.Ordinal), Effects = new(StringComparer.Ordinal), Areas = new(StringComparer.Ordinal), Summons = new(StringComparer.Ordinal),
            Dead = new(StringComparer.Ordinal), Events = new(StringComparer.Ordinal);
        public List<string> Warnings = [];
        public string? Error;
    }

    public static int Run(string path, string? only)
    {
        var spells = Client.Spells!;
        var part = only?.Split('/').Select(s => int.TryParse(s, out var n) ? n : 0).ToArray() is [> 0, > 0] p ? p : null;
        if (part is not null) only = null;
        var runs = new List<(string Spell, MobTemplate Mob, string How)>();
        var done = new HashSet<(string, bool)>();
        using (var arena = new Arena())
            foreach (var mob in arena.World.Clusters!.Mobs.All.OrderBy(m => m.Name.Contains("TEST", StringComparison.Ordinal) ? 1 : 0))
            {
                var own = (mob.AI?.Descendants("Spell").Select(e => ((string?)e.Attribute("name") ?? "", "script")) ?? [])
                    .Concat(mob.SpawnSpells.Select(n => (n, "spawn"))).Concat(mob.EscapeSpells.Select(e => (e.Spell, "escape")))
                    .Concat(mob.DeathSpells.Select(d => (d.Spell, "death"))).Concat(mob.KillRewardBuffs.Select(b => (b.Spell, "reward")));
                foreach (var (name, how) in own)
                    if (spells.Template(name) is not null && (only is null || name.Contains(only, StringComparison.OrdinalIgnoreCase)) && done.Add((name, how is "death" or "reward")))
                        runs.Add((name, mob, how));
            }
        if (part is [var index, var count]) runs = [.. runs.Where((_, i) => i % count == index - 1)];
        Console.WriteLine($"{runs.Count} spells of {runs.Select(r => r.Mob.Name).Distinct().Count()} mobs");
        using var file = new StreamWriter(path);
        var options = new JsonSerializerOptions { IncludeFields = true };
        var n = 0;
        foreach (var (spell, mob, how) in runs)
        {
            foreach (var mode in new[] { "", "hurt", "primed", "near", "far" }) file.WriteLine(JsonSerializer.Serialize(One(spells.Template(spell)!, mob, how, mode), options));
            if (++n % 50 == 0) Console.WriteLine($"  {n}");
        }
        return 0;
    }

    private static Seen One(SpellTemplate spell, MobTemplate mob, string how, string mode)
    {
        var seen = new Seen { Spell = spell.Name, Mob = mob.Name, How = how, Mode = mode };
        var log = Path.GetTempFileName();
        Log.SetFile(log);
        try
        {
            Cast(seen, spell, mob, how, mode);
        }
        catch (Exception e)
        {
            seen.Error = e.ToString();
        }
        finally
        {
            Log.SetFile(null);
        }
        seen.Warnings.AddRange(File.ReadAllLines(log).Where(l => !l.StartsWith("----", StringComparison.Ordinal) && (l.Contains("[combat]") || l.Contains("Error") || l.Contains("Exception")))
            .Select(l => l.Length > 13 ? l[13..] : l).Distinct());
        foreach (var f in new[] { log, log + ".lock" })
            try { File.Delete(f); } catch (IOException) { }
        return seen;
    }

    private static void Cast(Seen seen, SpellTemplate spell, MobTemplate template, string how, string mode)
    {
        using var arena = new Arena(spells: true, config: new ServerConfig { JoinByCharacterId = true, FactionWarfare = new FactionWarfareOptions { Outposts = false } });
        var world = arena.World;
        var (_, peer, me) = arena.Join("Caster", new InventoryItem("T4_MAIN_SWORD"));
        var (_, _, other) = arena.Join("Other", new InventoryItem("T4_MAIN_SWORD"));
        var map = me.Map!;
        var (x, z) = ((int)arena.Stand.X, (int)arena.Stand.Y);
        MobNav.Use(map, WalkGrid.FromCells(x - 180, z - 180, x + 180, z + 180, [], [arena.Stand]));
        lock (world.Sync)
            foreach (var near in map.Objects.Values.OfType<Mob>().Where(m => Vector2.Distance(m.Position, arena.Stand) < 120).ToList()) SpawnManager.Despawn(near, world, respawn: false);
        var off = mode switch { "near" => 1, "far" => 8, _ => 3 };
        // The other one beside the first, else behind the mob or far in front of it: what its spells leave out or reach only there.
        var beside = mode switch { "near" => new Vector2(-12, 0.5f), "far" => new Vector2(off + 4, -0.5f), "primed" => new Vector2(off + 7, 4), _ => new Vector2(0.5f, 1.5f) };
        other.Teleport(SpellMovement.PositionOf(me, world.GameNow) + beside, 0, DateTime.UtcNow);
        var mob = SpawnManager.SpawnAt(map, template, arena.Stand + new Vector2(off, 0), 270, world, damageFactor: 0.05); // a boss's blow leaves the player standing for what follows it
        var friends = new[] { SpawnManager.SpawnAt(map, template, arena.Stand + new Vector2(off + 1, 2), 270, world), arena.Spawn("T4_MOB_UNDEAD_SOLDIER_VETERAN", new Vector2(1, -2)) }; // one of its kind
        arena.Run(0.5);
        var units = new List<(string Name, IUnit Unit)> { ("me", me), ("other", other), ("self", mob), ("mob1", friends[0]), ("mob2", friends[1]) };
        var share = mode == "hurt" ? 0.2f : 0.7f;
        Vector2 At(IUnit u) => SpellMovement.PositionOf(u, world.GameNow);
        lock (world.Sync)
        {
            foreach (var (_, unit) in units)
                if (unit is Player p) { p.Health.Set(p.Health.Max * share, world.GameNow); p.Energy.Set(p.Energy.Max * share, world.GameNow); }
                else if (unit is Mob m) { m.Health.Set(m.Health.Max * share, world.GameNow); m.Energy.Set(m.Energy.Max * share, world.GameNow); }
            mob.Threat[me] = 100;
            mob.Threat[other] = 10;
            mob.TargetId = me.Id;
            if (mode == "primed")
                foreach (var (_, unit) in units)
                {
                    foreach (var charge in SpellSweep.Charges(spell))
                        SpellEffects.Apply(world, unit, charge, mob.Id, 100, 100, world.GameNow,
                            [.. charge.Effects.Select((node, i) => SpellEffects.Make(world, mob, 100, 100, node, i, unit, world.GameNow)).Where(s => s is not null)], charges: 99);
                    SpellEffects.Send(world, unit);
                }
        }
        var from = units.ToDictionary(u => u.Name, u => At(u.Unit));
        var there = map.Objects.Values.OfType<Mob>().Select(m => m.Id).ToHashSet();
        var mark = peer.Events.Count;
        lock (world.Sync)
            if (how is "death" or "reward")
            {
                mob.Health.Set(1, world.GameNow);
                Combat.Damage(me, mob, 1e7, EffectType.Physical, HitOrigin.Direct, -1, world.GameNow);
            }
            else
            {
                IUnit? target = SpellTargets.Parse(spell.Target) switch
                {
                    SpellTargets.Cls.Ground or SpellTargets.Cls.None => null,
                    SpellTargets.Cls.FriendAll => mode is "near" or "far" ? friends[0] : mob,
                    SpellTargets.Cls.Self => mob,
                    _ when spell.Target.StartsWith("friend", StringComparison.Ordinal) || spell.Target == "allmobs" => friends[0],
                    _ => me,
                };
                var now = world.GameNow;
                MobCasts.Start(world, map, new MobCast
                {
                    Caster = mob, Spell = spell, Counter = (byte)(mob.CastCounter + 1), Target = target, Point = target is null ? At(me) : mob.Position,
                    Start = now, End = now + SpellCasts.Seconds(spell.CastingTime), Ap = template.AbilityPower,
                });
            }
        for (var step = 1; step <= 300; step++) // 15 s
        {
            arena.Run(0.05);
            lock (world.Sync)
            {
                var now = world.GameNow;
                foreach (var (name, unit) in units)
                {
                    foreach (var entry in unit.Effects.Spells)
                    {
                        seen.Entries.Add($"{name}:{entry.Spell.Name}");
                        foreach (var sub in entry.Subs)
                            if (sub.Active && entry.On(sub, now)) seen.Effects.Add($"{name}:{sub.CcType ?? sub.Tag}{(sub.Attribute is { Length: > 0 } a ? " " + a + (sub.Value < 0 ? " -" : " +") : "")}");
                    }
                    var moved = Vector2.Distance(from[name], At(unit));
                    if (moved > 0.2 && moved > seen.Moved.GetValueOrDefault(name)) seen.Moved[name] = Math.Round(moved, 1);
                    if (unit is Mob { Dead: true } || unit is Player { Combat.Down: not null }) seen.Dead.Add(name);
                    else if (unit is Player hit && hit.Health.At(now) < hit.Health.Max * 0.15f) hit.Health.Set(hit.Health.Max * share, Math.Max(now, hit.Health.Stamp)); // nobody goes down before the spell is over
                }
                foreach (var area in map.Objects.Values.OfType<MobArea>()) seen.Areas.Add(area.Holder.Name);
                foreach (var summon in map.Objects.Values.OfType<Mob>())
                    if (there.Add(summon.Id)) seen.Summons.Add(summon.Template.Name);
                if (step % 40 == 20 && !mob.Dead && !mob.Removed)
                {
                    SpellEffects.Trigger(mob, "AutoAttack", me, now);
                    if (me.Combat.Down is null) Combat.DamagePlayer(mob, me, 40, EffectType.Physical, HitOrigin.MeleeAutoAttack, -1, now);
                    Combat.Damage(me, mob, 10, EffectType.Physical, HitOrigin.MeleeAutoAttack, -1, now);
                }
            }
        }
        string Who(long id) => units.FirstOrDefault(u => u.Unit.Id == id).Name ?? "someone";
        string What(Dictionary<byte, object?> p, byte key) => p.TryGetValue(key, out var v) && v is not null && world.Spells!.Template(Convert.ToInt32(v)) is { } s ? s.Name : "-";
        foreach (var (code, p) in Since(peer, mark))
        {
            switch (code)
            {
                case EventCodes.HealthUpdate:
                    if (!p.ContainsKey(2)) break;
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
