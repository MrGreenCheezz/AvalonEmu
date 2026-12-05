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
        Check(me.Character.SmugglerStanding == 1_000_000 && me.Character.DragonStanding == 1_000_000 && Premium.Is(me)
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
        var (_, _, me) = arena.Join("Kicker", new InventoryItem("T4_MAIN_SWORD"));
        var (_, _, victim) = arena.Join("Dragged", new InventoryItem("T4_MAIN_SWORD"));
        lock (world.Sync) victim.Teleport(arena.Stand + new Vector2(3, 0), 0, DateTime.UtcNow);
        Run(me, T("TRIPLE_KICK"), point: victim.PositionAt(DateTime.UtcNow));
        Check(victim.Effects.Forced is { Kind: 6 }, $"TRIPLE_KICK drags the hostile player with ForcedMovement kind 6 (got {victim.Effects.Forced?.Kind})");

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
}
