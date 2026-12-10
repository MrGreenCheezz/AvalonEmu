using System.Numerics;
using AlbionLocal.Server;
using AlbionLocal.Server.Data;
using AlbionLocal.Server.Entities;
using AlbionLocal.Server.Game;
using AlbionLocal.Server.Protocol;
using AlbionLocal.Server.Systems;
using static AlbionLocal.SelfTest.AlbionTests;
using static AlbionLocal.SelfTest.CombatTest;

namespace AlbionLocal.SelfTest;

/// <summary>Day 6: the remaining spell kinds, hideout guards and the final coverage report.</summary>
public static class Day6EffectsTest
{
    public static IEnumerable<(string, Action)> All =>
    [
        ("day 6 effects: all 125 spell kinds are implemented (123 run, 2 unlock no-ops)", Coverage),
        ("day 6 effects: marker targeting, cannot-enter-hideout and instantaneous hideout entry", Guards),
        ("day 6 effects: standing, Conqueror objective and premium item spells", Progress),
        ("day 6 effects: drag, dragon turn, mob cleanup and teleport-home", CombatKinds),
        ("day 6 effects: glove ground pulses and Knuckle Counter follow-up", Gloves),
        ("day 6 effects: Backhand knockback collision damage", BackhandCollision),
    ];

    private static void Check(bool cond, string what) => AlbionTests.Check(cond, what);

    private static SpellTemplate T(string name) => Client.Spells!.Template(name) ?? throw new Exception($"{name} not in spells.xml");

    private static void Run(Player caster, SpellTemplate spell, IUnit? target = null, Vector2? point = null)
    {
        var world = caster.World;
        lock (world.Sync)
            SpellCasts.Execute(new SpellCasts.SpellContext(caster, caster.Map!, spell, 1, 200, target,
                point ?? (target is null ? caster.PositionAt(DateTime.UtcNow) : SpellMovement.PositionOf(target, world.GameNow)), world.GameNow), spell);
    }

    private static void Coverage()
    {
        var tags = Client.Spells!.EffectTags();
        var run = tags.Keys.Count(SpellCasts.Supported.Contains);
        var noOps = tags.Keys.Count(SpellCasts.NoOps.Contains);
        Check(tags.Count == 125 && run == 123 && noOps == 2 && tags.Keys.All(t => SpellCasts.Supported.Contains(t) || SpellCasts.NoOps.Contains(t)),
            $"spell effects: {run} run and {noOps} explicit no-ops of {tags.Count}; no unsupported kind remains");
    }

    private static void Guards()
    {
        using var arena = new Arena(config: new ServerConfig { JoinByCharacterId = true, PvpSpells = true, PremiumMode = PremiumMode.None },
            pvp: new ClusterPvp(PvpRule.PvpAllowed, PlayersAreLethal: false));
        var world = arena.World;
        var (_, _, me) = arena.Join("Marker", new InventoryItem("T4_MAIN_SWORD"));
        var (_, _, viewer) = arena.Join("Viewer", new InventoryItem("T4_MAIN_SWORD"));
        Run(me, T("IMMUNEAREA_SEA_EFFECT_SELF"));
        long now;
        lock (world.Sync) now = world.GameNow;
        Check(SpellEffects.NotTargetable(me, now, viewer), "targetableonlyfrommarker hides the unit from an unrelated viewer");

        lock (world.Sync)
        {
            var markerSpell = T("IMMUNEAREA_SEA_EFFECT");
            var node = markerSpell.Effects.Single();
            SpellEffects.Apply(world, viewer, markerSpell, viewer.Id, 100, 100, now,
                [SpellEffects.Make(world, viewer, 100, 100, node, 0, viewer, now)]);
        }
        Check(!SpellEffects.NotTargetable(me, now, viewer), "the matching marker makes the unit targetable");

        Run(me, T("CANNOT_ENTER_HIDEOUT"));
        Run(me, T("HIDEOUT_ENTER_DURATION_OVERRIDE"));
        lock (world.Sync) now = world.GameNow;
        Check(SpellEffects.CannotEnterHideout(me, now) && SpellEffects.EnterDuration(me, "hideout", now) == 0,
            "cannotenterhideout is enforced and enterobjecttimeoverride changes a hideout channel to 0 s");
    }

    private static void Progress()
    {
        using var arena = new Arena(config: new ServerConfig { JoinByCharacterId = true, PremiumMode = PremiumMode.None });
        var world = arena.World;
        var (_, peer, me) = arena.Join("Ritualist", new InventoryItem("T4_MAIN_SWORD"));
        Check(!Premium.Is(me), "the test starts without premium");
        var mark = peer.Events.Count;
        Run(me, T("QUESTITEM_STANDING_SMUGGLER_SPELL"));
        Run(me, T("QUESTITEM_STANDING_DRAGONS_FAME_BUFF"));
        Run(me, T("T3_PREMIUMITEM_3_NONTRADABLE_SPELL"));
        var events = Since(peer, mark);
        Check(arena.Characters.Save(me.Character), "the progress character saves");
        var saved = arena.Characters.Find(me.Character.Id);
        Check(me.Character.SmugglerStanding == 750 * 10000 && me.Character.DragonStanding == 1_000_000 && Premium.Is(me)
              && me.Character.Goals?.PremiumUntil > world.GameNow + TimeSpan.FromDays(2).Ticks
              && saved is { DragonStanding: 1_000_000 } && saved.Goals?.PremiumUntil == me.Character.Goals?.PremiumUntil
              && events.Count(e => e.Code == EventCodes.UpdateStanding) >= 2 && events.Any(e => e.Code == EventCodes.PremiumChanged),
              $"standing and premium item spells persist: smuggler {me.Character.SmugglerStanding / 10000}, dragon {me.Character.DragonStanding / 10000}, premium {Premium.Is(me)}");
    }

    private static void CombatKinds()
    {
        using var arena = new Arena(config: new ServerConfig
        {
            JoinByCharacterId = true, PvpSpells = true, PremiumMode = PremiumMode.None, FactionWarfare = new FactionWarfareOptions { Outposts = false },
        }, pvp: new ClusterPvp(PvpRule.PvpAllowed, PlayersAreLethal: false));
        arena.Setup = c => c.Flag = Pvp.Red;
        var world = arena.World;
        var (_, mePeer, me) = arena.Join("Kicker", new InventoryItem("T4_MAIN_SWORD"));
        var (_, victimPeer, victim) = arena.Join("Dragged", new InventoryItem("T4_MAIN_SWORD"));
        lock (world.Sync) victim.Teleport(arena.Stand + new Vector2(3, 0), 0, DateTime.UtcNow);
        var tripleMark = victimPeer.Events.Count;
        Run(me, T("TRIPLE_KICK"), point: victim.PositionAt(DateTime.UtcNow));
        arena.Run(0.6);
        var tripleHits = Since(victimPeer, tripleMark).Count(e =>
            e.Code == EventCodes.HealthUpdate && e.P.TryGetValue(0, out var id) && Convert.ToInt64(id) == victim.Id);
        Check(victim.Effects.Forced is { Kind: 6 } && tripleHits == 3,
              $"TRIPLE_KICK drags the hostile player with ForcedMovement kind 6 and lands 3 pulses "
              + $"(kind {victim.Effects.Forced?.Kind}, hits {tripleHits})");

        var mob = arena.Spawn("T4_MOB_UNDEAD_SOLDIER_VETERAN", new Vector2(0, 3));
        double mobHealth;
        lock (world.Sync) mobHealth = mob.Health.At(world.GameNow);
        Run(me, T("TRIPLE_KICK"), point: mob.Position);
        arena.Run(0.6);
        lock (world.Sync) mobHealth -= mob.Health.At(world.GameNow);
        Check(mobHealth > 0 && mob.Effects.Forced is null,
              $"TRIPLE_KICK damages a mob but leaves it in place (dragtarget enemyplayers): damage {mobHealth:0.#}, "
              + $"forced kind {mob.Effects.Forced?.Kind}");

        var counterMark = mePeer.Events.Count;
        Run(me, T("KNUCKLE_COUNTER"));
        double defendedAtStart, defendedAfter;
        lock (world.Sync)
            defendedAtStart = me.Effects.Sum("bonusdefensevsmobs", world.GameNow)
                + me.Effects.Sum("bonusdefensevsplayers", world.GameNow);
        arena.Run(2.1);
        lock (world.Sync)
            defendedAfter = me.Effects.Sum("bonusdefensevsmobs", world.GameNow)
                + me.Effects.Sum("bonusdefensevsplayers", world.GameNow);
        Check(defendedAtStart > 0 && defendedAfter == 0
              && Since(mePeer, counterMark).Any(e => e.Code == EventCodes.ActiveSpellEffectsUpdate),
              $"KNUCKLE_COUNTER lists 2 s of defence against mobs and players and expires "
              + $"(start {defendedAtStart:0.###}, after {defendedAfter:0.###})");

        Mob? pet;
        lock (world.Sync)
            pet = Summons.Spawn(world, me.Map!, me,
                System.Xml.Linq.XElement.Parse("<spawnmob type=\"MOB_FOX\" target=\"self\" />"), null,
                me.PositionAt(DateTime.UtcNow), world.GameNow);
        var petAt = arena.Stand + new Vector2(6, 0);
        Run(me, T("TEST_SUMMON_REPOSITION"), point: petAt);
        Check(pet is not null && pet.Motion.Moving && Vector2.Distance(pet.Movement.Target, petAt) < 0.2f,
            $"settargetforcasterownedmobs sends the summon to the ground point ({pet?.Movement.Target})");

        var dragon = arena.Spawn("T4_MOB_ROAMING_UNDEAD_GHOUL", new Vector2(0, 8));
        var before = dragon.Direction;
        lock (world.Sync)
            MobCasts.Execute(new MobCasts.MobHit(dragon, dragon.Map!, T("MOB_DRAGON_GENERAL_TURN90R"), 1, 100, dragon, dragon.Position, world.GameNow),
                T("MOB_DRAGON_GENERAL_TURN90R"));
        arena.Run(1.2);
        var delta = (dragon.Direction - before) % 360;
        if (delta < 0) delta += 360;
        Check(Math.Abs(delta - 90) < 0.1f, $"the dragon turn changed facing {before:0.#} -> {dragon.Direction:0.#}");

        var doomed = arena.Spawn("T4_MOB_ROAMING_UNDEAD_GHOUL", new Vector2(0, 10));
        var harvestables = me.Map!.Objects.Values.OfType<Harvestable>()
            .Where(h => Vector2.Distance(h.Position, me.PositionAt(DateTime.UtcNow)) <= 50).ToList();
        Run(me, T("MOB_DRAGON_FIRE_SPAWN_REMOVAL"));
        Check(doomed.Removed && pet!.Removed && harvestables.All(h => !me.Map.Objects.ContainsKey(h.Id)),
            $"MOB_DRAGON_FIRE_SPAWN_REMOVAL removes mobs and {harvestables.Count} harvestable(s) in its 50 m area");

        var boss = arena.Spawn("T6_MOB_DA_KEEPER_FIRE_DRAKE_BOSS", new Vector2(12, 0));
        lock (world.Sync) boss.Motion.MoveTo(arena.Stand + new Vector2(18, 0), 5);
        arena.Run(0.2);
        lock (world.Sync)
            MobCasts.Execute(new MobCasts.MobHit(boss, boss.Map!, T("MOB_DRAGON_RESET"), 1, 100, boss, boss.Position, world.GameNow),
                T("MOB_DRAGON_RESET"));
        Check(Vector2.Distance(boss.Position, boss.Home) < 0.1f, $"MOB_DRAGON_RESET teleports the boss home ({boss.Position} -> {boss.Home})");
    }

    /// <summary>
    /// The gloves through their real CastStart path: TRIPLE_KICK keeps its aimed ground point across all three self pulses,
    /// and KNUCKLE_COUNTER's direct-damage trigger stores the attacker and swaps W2 for the stored-target dash.
    /// </summary>
    private static void Gloves()
    {
        using (var arena = new Arena(config: new ServerConfig { JoinByCharacterId = true, PvpSpells = true, PremiumMode = PremiumMode.None }))
        {
            var world = arena.World;
            var weapon = new InventoryItem("T8_2H_KNUCKLES_SET1")
            {
                Active = ["CREATE_OPENING", "TRIPLE_KICK", "BLAZING_GEYSER"],
            };
            var (session, peer, me) = arena.Join("TripleKick", weapon);
            var target = arena.Spawn("T4_MOB_UNDEAD_SOLDIER_VETERAN", new Vector2(8, 0));
            arena.Run(0.1);
            var start = me.PositionAt(DateTime.UtcNow);
            double before;
            lock (world.Sync) before = target.Health.At(world.GameNow);
            var mark = peer.Events.Count;
            Send(session, new CastStartRequest
            {
                wf = world.GameNow, dx = 1, d0 = T("TRIPLE_KICK").Id, d2 = target.Position, d4 = 1,
            });
            arena.Run(0.6);
            var hits = Since(peer, mark).Count(e =>
                e.Code == EventCodes.HealthUpdate && e.P.TryGetValue(0, out var id) && Convert.ToInt64(id) == target.Id);
            double after;
            lock (world.Sync) after = target.Health.At(world.GameNow);
            var moved = Vector2.Distance(start, me.PositionAt(DateTime.UtcNow));
            Check(hits == 3 && after < before && moved > 5 && me.Effects.Forced is { Kind: 5 },
                $"TRIPLE_KICK keeps its ground aim and moves the caster with Drag kind 5 "
                + $"({hits} hits, {before:0.#} -> {after:0.#}, moved {moved:0.#} m)");
        }

        using (var arena = new Arena(config: new ServerConfig { JoinByCharacterId = true, PvpSpells = true, PremiumMode = PremiumMode.None }))
        {
            var world = arena.World;
            var weapon = new InventoryItem("T8_2H_KNUCKLES_SET1")
            {
                Active = ["CREATE_OPENING", "KNUCKLE_COUNTER", "BLAZING_GEYSER"],
            };
            var (session, peer, me) = arena.Join("Counter", weapon);
            var attacker = arena.Spawn("T4_MOB_UNDEAD_SOLDIER_VETERAN", new Vector2(8, 0));
            var mark = peer.Events.Count;
            Send(session, new CastStartRequest { wf = world.GameNow, dx = 1, d0 = T("KNUCKLE_COUNTER").Id, d4 = 1 });
            lock (world.Sync)
                Combat.DamagePlayer(attacker, me, 20, EffectType.Physical, HitOrigin.Direct, -1, world.GameNow);
            var replace = Since(peer, mark).FirstOrDefault(e => e.Code == EventCodes.ReplaceSpellSlotWithMultiSpell).P;
            var storedUpdate = Since(peer, mark).FirstOrDefault(e => e.Code == EventCodes.StoredTargetsUpdate).P;
            StoredTarget? stored;
            MultiSlot? multi;
            bool channelEnded;
            lock (world.Sync)
            {
                stored = me.Combat.Stored.LastOrDefault(s => s.Tag == "CNTR");
                multi = me.Combat.Multi.GetValueOrDefault((byte)1);
                channelEnded = me.Combat.Channel is null;
            }
            Check(replace is not null && Convert.ToInt16(replace[0]) == T("KNUCKLE_COUNTER_MULTI").Id
                  && storedUpdate is not null && Convert.ToInt64(storedUpdate[0]) == me.Id
                  && storedUpdate[1] is long[] ids && ids.Contains(attacker.Id)
                  && storedUpdate[3] is byte[] classes && classes.Contains((byte)SpellTargets.Cls.Enemy)
                  && storedUpdate[4] is byte[] kinds && kinds.Contains((byte)0)
                  && storedUpdate[5] is string[] tags && tags.Contains("CNTR")
                  && stored?.Unit == attacker && multi?.Spell == T("KNUCKLE_COUNTER_DASH") && channelEnded,
                $"KNUCKLE_COUNTER's hit stores the attacker, ends the channel and swaps W2 for the dash "
                + $"(stored {stored?.Unit}, multi {multi?.Spell}, channel ended {channelEnded}, "
                + $"events {Show(Since(peer, mark).Where(e => e.Code is EventCodes.ReplaceSpellSlotWithMultiSpell or EventCodes.ChannelingEnded))})");

            var dash = T("KNUCKLE_COUNTER_DASH");
            var from = me.PositionAt(DateTime.UtcNow);
            double health;
            lock (world.Sync) health = attacker.Health.At(world.GameNow);
            Send(session, new CastStartRequest { wf = world.GameNow, dx = 1, d0 = dash.Id, d4 = 2 });
            arena.Run(0.5);
            lock (world.Sync) health -= attacker.Health.At(world.GameNow);
            Check(Vector2.Distance(from, me.PositionAt(DateTime.UtcNow)) > 5 && health > 0 && !me.Combat.Multi.ContainsKey(1),
                $"the stored-target dash reaches the marked attacker and lands KNUCKLE_COUNTER_HIT "
                + $"(moved {Vector2.Distance(from, me.PositionAt(DateTime.UtcNow)):0.#} m, damage {health:0.#}, multi {me.Combat.Multi.ContainsKey(1)})");
        }
    }

    private static void BackhandCollision()
    {
        using var arena = new Arena(config: new ServerConfig { JoinByCharacterId = true, PvpSpells = true, PremiumMode = PremiumMode.None });
        var world = arena.World;
        var (_, _, me) = arena.Join("Backhand", new InventoryItem("T8_2H_KNUCKLES_SET1"));
        var map = me.Map!;
        var p = me.PositionAt(DateTime.UtcNow);
        var (sx, sz) = ((int)Math.Floor(p.X), (int)Math.Floor(p.Y));
        var wall = Enumerable.Range(sz - 10, 21).Select(z => (sx + 3, z));
        var grid = WalkGrid.FromCells(sx - 10, sz - 10, sx + 10, sz + 10, wall, [p]);
        AlbionLocal.Server.AI.MobNav.Use(map, grid);

        var target = arena.Spawn("T4_MOB_UNDEAD_SOLDIER_VETERAN", new Vector2(1, 0));
        var collision = T("BACKHAND_KNOCKBACK_COLLISION");
        double before;
        lock (world.Sync) before = target.Health.At(world.GameNow);
        Run(me, T("BACKHAND_KNOCKBACK"), target, target.Position);
        arena.Run(0.4);
        double after;
        lock (world.Sync) after = target.Health.At(world.GameNow);
        Check(after < before && target.Position.X < sx + 3 - WalkGrid.UnitRadius + 0.01f
              && target.Effects.Find(collision.Id, me.Id) is { } hit
              && hit.Subs.Any(s => s is { Tag: "buffovertime", Active: true }),
            $"BACKHAND_KNOCKBACK stops at the wall and runs its collision spell "
            + $"({before:0.#} -> {after:0.#}, x {target.Position.X:0.##}, collision active {target.Effects.Find(collision.Id, me.Id) is not null})");
    }
}
