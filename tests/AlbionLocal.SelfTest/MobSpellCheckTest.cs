using System.Numerics;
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

/// <summary>The mobs' spells against the client's data (analysis/work/mob-spell-check/SPEC.md, 2026-12), one focus each.</summary>
public static class MobSpellCheckTest
{
    public static IEnumerable<(string, Action)> All =>
    [
        ("mob spell check §2.1: a healer heals another mob and not the player, the necromancer's circle heals mobs and hurts the player, the watcher's sphere bounces through both", Friends),
        ("mob spell check §2.2: a mob's spell hurts and kills another mob for the player it fights, an imp's suicide is nobody's kill", Hurt),
        ("mob spell check §2.3: a dying summon hurts the necromancer in its first phase only, a barrel's blast hits mobs, a shade's energy goes to its killer by how much it had", Deaths),
        ("mob spell check §2.4: lava stays after its mob's death, the miniboss's circle heals players, a channel's area and removeoncasterdeath end with the mob", Left),
        ("mob spell check §2.5: a stun ends a mob's cast, a hit the healer's channel on a mob of another faction, a channel's own buffs and its last spell", Channels),
        ("mob spell check §2.6: a shade blinks, a mauler drinks from its swings, the frost shield throws damage back, tremors follow the walking construct, the elemental's field bursts", Rare),
        ("mob spell check §2.7: a mob says its line, a shield is threat, a killed mage's double outlives it, what a summon summons is its summoner's, the fleeing imp throws lava to three sides", Small),
        ("mob spell check §2.8: an axe thrower leaps away, a confused gibson runs this way and that, a mob's chain is drawn, the castle lord calls its guards", Moves),
        ("mob spell check §2.9: one late pulse comes, a blow neither wakes whom it stuns nor meets the armour it takes, a mob's shield shows at once", Blows),
    ];

    private static void Check(bool cond, string what) => AlbionTests.Check(cond, what);

    private static SpellTemplate T(string name) => Client.Spells!.Template(name) ?? throw new Exception($"{name} not in spells.xml");

    private static Vector2 At(IUnit u) => SpellMovement.PositionOf(u, (u is Player p ? p.World : ((Mob)u).World!).GameNow);

    /// <summary><paramref name="spell"/> of <paramref name="mob"/> hits <paramref name="target"/> (null: the ground at <paramref name="point"/>).</summary>
    private static void Run(Arena arena, Mob mob, string spell, IUnit? target, Vector2? point = null)
    {
        lock (arena.World.Sync)
            MobCasts.Execute(new MobCasts.MobHit(mob, arena.World.Maps.Find("0204")!, T(spell), 0, 100, target, point ?? At(target ?? mob), arena.World.GameNow), T(spell));
    }

    /// <summary>A player among mobs that stand still (no AI), each with half of its health, the player's full.</summary>
    private static (Player Me, FakePeer Peer, Mob[] Mobs) Scene(Arena arena, params (string Mob, Vector2 At)[] mobs)
    {
        var (_, peer, me) = arena.Join("Witness", new InventoryItem("T4_MAIN_SWORD"));
        var spawned = mobs.Select(m => arena.Spawn(m.Mob, m.At)).ToArray();
        arena.Run(0.1);
        foreach (var m in spawned) m.Health.Set(m.Health.Max / 2, arena.World.GameNow);
        return (me, peer, spawned);
    }

    private static float Health(IUnit u) => (u is Player p ? p.Health : ((Mob)u).Health).At((u is Player q ? q.World : ((Mob)u).World!).GameNow);

    private static void Friends()
    {
        using var arena = new Arena(spells: true, config: new ServerConfig { JoinByCharacterId = true, FactionWarfare = new FactionWarfareOptions { Outposts = false } });
        var (me, peer, mobs) = Scene(arena, ("T4_MOB_UNDEAD_SOLDIER_VETERAN", new(2, 0)), ("T4_MOB_UNDEAD_SOLDIER_VETERAN", new(4, 0)), ("T4_MOB_UNDEAD_SOLDIER_VETERAN", new(6, 0)));
        var half = Health(mobs[0]);
        Run(arena, mobs[0], "MOB_HERETIC_HEALER_BIGHEAL", mobs[1]);
        Check(Math.Abs(Health(mobs[1]) - half - 1000) < 1 && Health(mobs[0]) < half + 1, $"BIGHEAL gives the other mob 1000 ({half} → {Health(mobs[1])}), not the healer ({Health(mobs[0])})");
        me.Health.Set(me.Health.Max / 2, arena.World.GameNow);
        var mine = Health(me);
        Run(arena, mobs[0], "MOB_HERETIC_HEALER_BIGHEAL", me);
        Check(Math.Abs(Health(me) - mine) < 2, "and nothing to a player");

        Run(arena, mobs[0], "UNDEAD_NECROMANCER_AOE_HEAL", null, At(me) + new Vector2(2, 0));
        arena.Run(0.2);
        Check(Health(mobs[0]) >= half + 249 && Health(me) < mine - 20, $"the circle heals the mob in it ({Health(mobs[0])}) and hurts the player ({mine} → {Health(me)})");

        arena.Run(20);
        me.Health.Set(me.Health.Max / 4, arena.World.GameNow);
        foreach (var m in mobs) m.Health.Set(half, arena.World.GameNow);
        var before = (Health(me), Health(mobs[1]), Health(mobs[2]));
        Run(arena, mobs[0], "MOB_HG_DEMON_WATCHER_CHAIN_SPHERE", mobs[1]);
        arena.Run(3);
        Check(Health(me) - before.Item1 > 300 && Health(mobs[1]) - before.Item2 is > 89 and < 200 && Health(mobs[2]) - before.Item3 is > 89 and < 200,
            $"the sphere visits each once (their regeneration is 33 a second): the player +{Health(me) - before.Item1}, the mobs +{Health(mobs[1]) - before.Item2} and +{Health(mobs[2]) - before.Item3}");
    }

    private static void Hurt()
    {
        using var arena = new Arena(spells: true, config: new ServerConfig { JoinByCharacterId = true, FactionWarfare = new FactionWarfareOptions { Outposts = false } });
        var (me, peer, mobs) = Scene(arena, ("T4_MOB_UNDEAD_SOLDIER_VETERAN", new(2, 0)), ("T4_MOB_UNDEAD_SOLDIER_VETERAN", new(4, 0)), ("T6_MOB_MORGANA_CULTIST_IMP_SUMMON", new(6, 0)));
        Run(arena, mobs[0], "MOB_HERETIC_BARREL_BOMB_EFFECT", mobs[1]);
        var hit = mobs[1].Health.Max / 2 - Health(mobs[1]);
        Check(hit is > 500 and < 1201, $"the barrel's blast takes {hit} of 1200 from a mob, its resistance counted");
        var fame = me.Character.Fame;
        lock (arena.World.Sync) Combat.Damage(me, mobs[1], 10, EffectType.Physical, HitOrigin.Direct, -1, arena.World.GameNow);
        mobs[1].Threat.TryAdd(me, 10);
        for (var i = 0; i < 12 && !mobs[1].Dead; i++) Run(arena, mobs[0], "MOB_HERETIC_BARREL_BOMB_EFFECT", mobs[1]);
        Check(mobs[1].Dead && me.Character.Fame > fame, $"killed by it, it counts for the player it fought (fame {fame} → {me.Character.Fame})");
        fame = me.Character.Fame;
        Run(arena, mobs[2], "MOB_MORGANA_CULTIST_IMP_SUICIDE_EFFECT", mobs[2]);
        Check(mobs[2].Dead && me.Character.Fame == fame, "an imp's suicide: dead, no fame");
        arena.Run(mobs[2].Template.PostDeathLifetime + 1);
        Check(mobs[2].Removed, "and its body goes");
    }

    private static void Deaths()
    {
        using var arena = new Arena(spells: true, config: new ServerConfig { JoinByCharacterId = true, FactionWarfare = new FactionWarfareOptions { Outposts = false } });
        var (me, peer, mobs) = Scene(arena, ("T4_MOB_UNDEAD_SOLDIER_VETERAN", new(1, 3)), ("T4_MOB_UNDEAD_SOLDIER_VETERAN", new(5, 3)), ("T4_MOB_UNDEAD_SOLDIER_SUMMON", new(2, 0)),
            ("T2_MOB_RD_HERETIC_BARREL_BOMB", new(6, -8)), ("T4_MOB_UNDEAD_SOLDIER_VETERAN", new(8, -8)), ("T4_MOB_UNDEAD_SHADE_VETERAN", new(-2, 0)));
        Run(arena, mobs[1], "UNDEAD_NECROMANCER_PHASE_1", mobs[1]);
        void Slay(Mob mob)
        {
            lock (arena.World.Sync)
            {
                mob.Health.Set(1, arena.World.GameNow);
                Combat.Damage(me, mob, 50, EffectType.Physical, HitOrigin.Direct, -1, arena.World.GameNow);
            }
        }
        Slay(mobs[2]);
        arena.Run(0.2);
        float Share(Mob m) => Health(m) / m.Health.Max;
        Check(Share(mobs[0]) > 0.499 && Share(mobs[1]) is > 0.39f and < 0.41f, $"the summon's death takes 10 % from the one in its first phase ({Share(mobs[1])}), not from the nearer one ({Share(mobs[0])})");
        Slay(mobs[3]);
        arena.Run(1);
        Check(Share(mobs[4]) > 0.499, "the barrel waits 1.7 s");
        arena.Run(1.5);
        Check(Share(mobs[4]) is < 0.4f and > 0.2f, $"then its blast hits the mob beside it ({Health(mobs[4])})");
        me.Energy.Set(0, arena.World.GameNow);
        mobs[5].Energy.Set(mobs[5].Energy.Max / 2, arena.World.GameNow);
        Slay(mobs[5]);
        arena.Run(0.5);
        var early = me.Energy.At(arena.World.GameNow) / me.Energy.Max;
        arena.Run(0.5);
        Check(early < 0.2 && me.Energy.At(arena.World.GameNow) / me.Energy.Max is > 0.5f and < 0.65f,
            $"0.8 s after its death a half full shade gives its killer, not its kind, 50 % energy ({early} → {me.Energy.At(arena.World.GameNow) / me.Energy.Max})");
    }

    private static void Channels()
    {
        using var arena = new Arena(ai: true, spells: true, config: new ServerConfig { JoinByCharacterId = true, FactionWarfare = new FactionWarfareOptions { Outposts = false } });
        var world = arena.World;
        var (_, peer, me) = arena.Join("Witness", new InventoryItem("T4_MAIN_SWORD"));
        var map = me.Map!;
        var (x, z) = ((int)arena.Stand.X, (int)arena.Stand.Y);
        MobNav.Use(map, WalkGrid.FromCells(x - 180, z - 180, x + 180, z + 180, [], [arena.Stand]));
        world.MobAiChance = 1;
        bool Until(double seconds, Func<bool> met)
        {
            for (var i = 0; i < seconds * 20 && !met(); i++)
            {
                arena.Run(0.05);
                lock (world.Sync) me.Health.Set(me.Health.Max, world.GameNow);
            }
            return met();
        }
        int Sent(int mark, EventCodes code, Mob mob, byte key, long value) => Since(peer, mark).Count(e => e.Code == code && L(e.P, 0) == mob.Id && e.P.ContainsKey(key) && L(e.P, key) == value);

        var mage = arena.Spawn("T4_MOB_ROAMING_UNDEAD_MAGE", new(4, 0));
        var ai = (BehaviourAI)mage.AI;
        Check(Until(16, () => ai.Cast is { Finished: false }), "the mage casts");
        var mark = peer.Events.Count;
        Stun(arena, me, mage);
        Check(ai.Cast is null && Sent(mark, EventCodes.CastCancel, mage, 1, 1) == 1, "stunned: CastCancel {1 true}");
        lock (world.Sync) SpawnManager.Despawn(mage, world, respawn: false);

        var healer = arena.Spawn("T4_MOB_EXP_HERETIC_HEALER_VETERAN", new(6, 0));
        var other = arena.Spawn("T4_MOB_UNDEAD_SOLDIER_VETERAN", new(9, 0));
        var heals = (BehaviourAI)healer.AI;
        Check(healer.Template.Faction != other.Template.Faction && Until(16, () =>
        {
            lock (world.Sync) other.Health.Set(other.Health.Max / 4, world.GameNow);
            return heals.Cast is { Finished: true, Channel: not null };
        }) && heals.Cast?.Target == other, "the healer channels its heal on the hurt soldier of another faction");
        mark = peer.Events.Count;
        lock (world.Sync) Combat.Damage(me, healer, 10, EffectType.Physical, HitOrigin.Direct, -1, world.GameNow);
        Check(heals.Cast is null && Sent(mark, EventCodes.ChannelingEnded, healer, 1, 2) == 1, $"a hit ends it: ChannelingEnded {{1 2}} (got {heals.Cast} and {Show(Since(peer, mark))})");
        lock (world.Sync)
        {
            SpawnManager.Despawn(healer, world, respawn: false);
            SpawnManager.Despawn(other, world, respawn: false);
        }

        var cobra = arena.Spawn("T5_MOB_ARCANE_CRYSTALCOBRA_VETERAN_BOSS", new(6, 0));
        var bites = (BehaviourAI)cobra.AI;
        arena.Run(0.2);
        lock (world.Sync) Combat.Damage(me, cobra, 10, EffectType.Physical, HitOrigin.Direct, -1, world.GameNow);
        Check(Until(60, () => bites.Cast is { Finished: true } c && c.Spell.Name == "MOB_ARCANE_CRYSTALCOBRA_INTIMIDATE"), $"the cobra spreads its hood ({cobra.AI.Describe()})");
        mark = peer.Events.Count;
        bool Aura() => cobra.Effects.Spells.Any(e => e.Subs.Any(s => s.Active && s.Tag == "aura"));
        Check(Aura() && Until(12, () => bites.Cast is null) && !Aura(), "its aura is gone with the channel");
        Check(Sent(mark, EventCodes.CastSpell, cobra, 3, T("MOB_ARCANE_CRYSTALCOBRA_INTIMIDATE_FINAL").Id) == 1, "and its last bite is cast");
    }

    private static void Small()
    {
        using var arena = new Arena(ai: true, spells: true, config: new ServerConfig { JoinByCharacterId = true, FactionWarfare = new FactionWarfareOptions { Outposts = false } });
        var world = arena.World;
        var (_, peer, me) = arena.Join("Witness", new InventoryItem("T4_MAIN_SWORD"));
        var map = me.Map!;
        var (x, z) = ((int)arena.Stand.X, (int)arena.Stand.Y);
        MobNav.Use(map, WalkGrid.FromCells(x - 180, z - 180, x + 180, z + 180, [], [arena.Stand]));
        world.MobAiChance = 1;
        var healer = arena.Spawn("T4_MOB_EXP_HERETIC_HEALER_VETERAN", new(6, 0));
        for (var i = 0; i < 200 && healer.AI.State != MobState.Combat; i++) arena.Run(0.05);
        arena.Run(0.5);
        var line = Since(peer, 0).Where(e => e.Code == EventCodes.ChatSay).Select(e => e.P).FirstOrDefault();
        Check(line is not null && L(line, 4) == healer.Id && (string?)line[1] == "@MOBSPEAK_HERETIC_HEALER" && ((string)line[0]!).StartsWith("@MOB_"),
            $"the healer speaks as the fight starts (got {(line is null ? "nothing" : $"{line[0]}: {line[1]}")})");

        lock (world.Sync)
        {
            var shield = T("MOVEMENTSHIELD_SHIELD");
            SpellCasts.Execute(new SpellCasts.SpellContext(me, map, shield, 0, 100, me, At(me), world.GameNow), shield);
            var before = healer.Threat[me];
            Combat.DamagePlayer(healer, me, 100, EffectType.Physical, HitOrigin.Direct, -1, world.GameNow);
            Check(Math.Abs(healer.Threat[me] - before - 100 * healer.Template.ShieldAggroFactor) < 1, $"a shield that takes 100 is {healer.Template.ShieldAggroFactor} × 100 threat ({before} → {healer.Threat[me]})");
        }
        Run(arena, healer, "MOB_HERETIC_MAGE_SUMMON", null, At(me) + new Vector2(0, 8));
        var twin = Summons.Of(map, healer).Single();
        Run(arena, twin, "MOB_TRACKING_ROCK_ELEMENTAL_DROP_SMALL_SUMMON_SOLO", null, At(me) + new Vector2(0, 12));
        Check(Summons.Of(map, healer).Count() > 1 && !Summons.Of(map, twin).Any(), "what the double summons belongs to the healer (inheritsummonerascaster)");
        lock (world.Sync)
        {
            healer.Health.Set(1, world.GameNow);
            Combat.Damage(me, healer, 50, EffectType.Physical, HitOrigin.Direct, -1, world.GameNow);
        }
        arena.Run(1);
        Check(healer.Dead && !twin.Removed && Summons.Of(map, healer).Single() == twin, "killed, its double (no ttlaftercasterdeath) stays, the rocks (0) go");
        lock (world.Sync) SpawnManager.Despawn(twin, world, respawn: false);

        var imp = arena.Spawn("T6_MOB_TR_DEMON_IMP_BOSS", new(8, 8));
        arena.Run(0.2);
        var at = At(imp);
        var mark = peer.Events.Count;
        lock (world.Sync) ((BehaviourAI)imp.AI).Escape(world, map, "test");
        arena.Run(8);
        var names = new[] { "MOB_TRACKING_IMP_ESCAPE", "MOB_TRACKING_IMP_ESCAPE_L", "MOB_TRACKING_IMP_ESCAPE_R", "MOB_TRACKING_IMP_ESCAPE_DASH" };
        var casts = names.Select(n => Since(peer, mark).FirstOrDefault(e => e.Code == EventCodes.CastSpell && L(e.P, 0) == imp.Id && L(e.P, 3) == T(n).Id).P).ToArray();
        Check(casts.All(c => c is not null), $"the imp flees by all its spells ({string.Join(", ", names.Where((_, i) => casts[i] is null))} missing)");
        static Vector2 Point(Dictionary<byte, object?> p) => p[2] is float[] { Length: 2 } v ? new(v[0], v[1]) : (Vector2)p[2]!;
        var points = casts.Take(3).Select(c => Point(c!)).ToArray();
        Check(points.All(p => Math.Abs(Vector2.Distance(p, at) - 8) < 0.3f) && Vector2.Distance(points[1], points[2]) > 10,
            $"the lava falls 8 m from it, to three sides ({string.Join(", ", points.Select(p => Vector2.Distance(p, at).ToString("0.0")))}; {Vector2.Distance(points[1], points[2]):0.0} apart)");
        Check(L(casts[3]!, 4) - L(casts[2]!, 4) >= SpellCasts.Seconds(0.85), "and it goes 0.85 s after the last throw");
    }

    /// <summary>The stun of <paramref name="me"/>'s STUNRUN hits <paramref name="mob"/>.</summary>
    private static void Stun(Arena arena, Player me, Mob mob)
    {
        lock (arena.World.Sync)
        {
            var now = arena.World.GameNow;
            var spell = T("STUNRUN_EFFECT");
            SpellCasts.Execute(new SpellCasts.SpellContext(me, me.Map!, spell, 0, 100, mob, mob.Position, now), spell);
        }
    }

    private static void Rare()
    {
        using var arena = new Arena(spells: true, config: new ServerConfig { JoinByCharacterId = true, FactionWarfare = new FactionWarfareOptions { Outposts = false } });
        var (me, peer, mobs) = Scene(arena, ("T4_MOB_UNDEAD_SOLDIER_VETERAN", new(2, 0)), ("T4_MOB_UNDEAD_SOLDIER_VETERAN", new(-3, 0)));
        var (map, world) = (me.Map!, arena.World);
        var mark = peer.Events.Count;
        var to = At(me) + new Vector2(3, 3);
        Run(arena, mobs[0], "MOB_UNDEAD_SHADE_TELEPORT", null, to);
        Check(Vector2.Distance(mobs[0].Position, to) < 0.1f && Since(peer, mark).Any(e => e.Code == EventCodes.ForcedMovement && L(e.P, 0) == mobs[0].Id && L(e.P, 1) == 1), $"it stands at {mobs[0].Position}, wanted {to}");

        Run(arena, mobs[0], "MOB_DEMON_MAULER_LIFELEECH", mobs[0]);
        var before = Health(mobs[0]);
        lock (world.Sync)
        {
            Combat.DamagePlayer(mobs[0], me, 200, EffectType.Physical, HitOrigin.Direct, -1, world.GameNow);
            Check(Math.Abs(Health(mobs[0]) - before) < 1, "a spell's damage does not heal the mauler");
            Combat.DamagePlayer(mobs[0], me, 200, EffectType.Physical, HitOrigin.MeleeAutoAttack, -1, world.GameNow);
        }
        Check(Math.Abs(Health(mobs[0]) - before - 20) < 1.1, $"a swing of 200 does, by 20 ({before} → {Health(mobs[0])})");

        Run(arena, mobs[1], "MOB_ANNIVERSARY_FROSTSHIELD", mobs[1]);
        me.Health.Set(me.Health.Max, world.GameNow);
        mark = peer.Events.Count;
        lock (world.Sync) Combat.Damage(me, mobs[1], 200, EffectType.Physical, HitOrigin.Direct, -1, world.GameNow);
        Check(me.Health.Max - Health(me) is > 5 and <= 30.5f, $"15 % of 200 comes back, less the player's resistance ({me.Health.Max - Health(me)})");

        var tremor = T("MOB_AVALON_CONSTRUCT_TREMORWALK_PULSE");
        bool Shakes() => mobs[1].Effects.Spells.Any(s => s.Spell == tremor);
        Run(arena, mobs[1], "MOB_AVALON_CONSTRUCT_TREMORWALK", mobs[1]);
        arena.Run(1);
        Check(!Shakes(), "no tremor while it stands");
        lock (world.Sync) mobs[1].Motion.MoveTo(mobs[1].Position + new Vector2(0, -12), 5);
        for (var i = 0; i < 12; i++) Step();
        Check(Shakes(), "after 0.5 s of walking it shakes the ground");
        for (var i = 0; i < 75; i++) Step();
        Check(!mobs[1].Motion.Moving && !Shakes(), "and a second after it stands no more");

        Run(arena, mobs[1], "MOB_DRAGON_FLAME_ELEMENTAL_SUMMON_ARTILLERY", null, At(me) + new Vector2(0, 20));
        bool Field(string name) => map.Objects.Values.OfType<MobArea>().Any(a => a.Holder.Name == name);
        Check(Field("MOB_DRAGON_FLAME_ELEMENTAL_SUMMON_ARTILLERY"), "the fire field is there");
        arena.Run(8.3);
        Check(!Field("MOB_DRAGON_FLAME_ELEMENTAL_SUMMON_ARTILLERY") && Field("MOB_DRAGON_FLAME_ELEMENTAL_SUMMON_ARTILLERY_ENDED"), "nobody took it for 8 s: it bursts");

        void Step()
        {
            lock (world.Sync) mobs[1].Motion.Update(world.Combat.MobMoveResend);
            arena.Run(0.05);
        }
    }

    private static void Moves()
    {
        using var arena = new Arena(spells: true, config: new ServerConfig { JoinByCharacterId = true, FactionWarfare = new FactionWarfareOptions { Outposts = false } });
        var (me, peer, mobs) = Scene(arena, ("T4_MOB_UNDEAD_SOLDIER_VETERAN", new(2, 0)), ("T4_MOB_UNDEAD_SOLDIER_VETERAN", new(4, 0)));
        var from = At(mobs[0]);
        Run(arena, mobs[0], "KEEPER_AXETHROWER_RELOCATE", me);
        arena.Run(1);
        Check(Math.Abs(Vector2.Distance(from, At(mobs[0])) - 6.5f) < 0.1f && Vector2.Distance(At(me), At(mobs[0])) > 8, $"6.5 m away from its target ({from} → {At(mobs[0])})");

        var mark = peer.Events.Count;
        Run(arena, mobs[1], "MOB_HERETIC_GIBSON_CONFUSED", mobs[1]);
        arena.Run(3);
        var legs = Since(peer, mark).Count(e => e.Code == EventCodes.ForcedMovement && L(e.P, 0) == mobs[1].Id);
        Check(legs is >= 4 and <= 9, $"a new way every 0.3-0.6 s for 2.5 s: 5 s by a mob's ccdurationfactor of 0.5 ({legs})");

        mark = peer.Events.Count;
        Run(arena, mobs[0], "MOB_UNDEAD_ARCHER_BOSS_CHAIN_LIGHTNING", me);
        arena.Run(0.2);
        Check(Since(peer, mark).Any(e => e.Code == EventCodes.NewChainSpell), "the client gets the chain to draw");

        var lord = arena.Spawn("MOB_CASTLE_LORD", new(0, 6));
        Run(arena, lord, "CASTLELORD_SUMMONELITEGUARDS", null);
        Check(me.Map!.Objects.Values.OfType<Mob>().Count(m => m.Template.Name == "MOB_CASTLE_ELITE_GUARD_KNIGHT") == 2, "target=\"enemy\" in a spell on itself: two knights come all the same");
    }

    private static void Blows()
    {
        using var arena = new Arena(spells: true, config: new ServerConfig { JoinByCharacterId = true, FactionWarfare = new FactionWarfareOptions { Outposts = false } });
        var (me, peer, mobs) = Scene(arena, ("T4_MOB_UNDEAD_SOLDIER_VETERAN", new(2, 0)));
        var full = me.Health.Max;
        float Lost(string spell, double after)
        {
            me.Health.Set(full, arena.World.GameNow);
            Run(arena, mobs[0], spell, me);
            if (after > 0) arena.Run(after);
            var lost = full - Health(me);
            me.Health.Set(full, arena.World.GameNow);
            return lost;
        }

        Check(Lost("MOB_CRITTER_ROCK_ELITE_BOMB", 4.5) < 1, "the rock critter's bomb ticks for 5 s");
        me.Health.Set(full, arena.World.GameNow);
        arena.Run(1);
        Check(full - Health(me) > 20, $"and goes off ({full - Health(me)})");

        arena.Run(10);
        var first = Lost("BEAR_SUNDERARMOR", 0);
        var second = Lost("BEAR_SUNDERARMOR", 0);
        Check(first > 20 && second > first * 1.1f, $"the armour is gone for the next blow, not for the one that takes it ({first}, then {second})");

        arena.Run(10);
        bool Stunned() => SpellEffects.Stunned(me, arena.World.GameNow);
        Run(arena, mobs[0], "MOB_AVALON_WIZARD_BOMB_EFFECT", me);
        Check(Stunned(), "damagebreakseffect: the bomb's own damage does not end its stun");
        lock (arena.World.Sync) Combat.DamagePlayer(mobs[0], me, 50, EffectType.Physical, HitOrigin.Direct, -1, arena.World.GameNow);
        Check(!Stunned(), "the next hit does");

        var mark = peer.Events.Count;
        Run(arena, mobs[0], "MOB_HERETIC_HEALER_SHIELD", mobs[0]);
        Check(Since(peer, mark).Any(e => e.Code == EventCodes.DamageShieldUpdate && L(e.P, 0) == mobs[0].Id), "DamageShieldUpdate with the shield, not with the first hit on it");
    }

    private static void Left()
    {
        using var arena = new Arena(spells: true, config: new ServerConfig { JoinByCharacterId = true, FactionWarfare = new FactionWarfareOptions { Outposts = false } });
        var (me, _, mobs) = Scene(arena, ("T4_MOB_DEMON_MINIBOSS", new(2, 0)), ("T4_MOB_UNDEAD_SOLDIER_VETERAN", new(3, 1)));
        var map = me.Map!;
        me.Health.Set(me.Health.Max / 2, arena.World.GameNow);
        var mine = Health(me);
        lock (arena.World.Sync)
        {
            mobs[0].Health.Set(1, arena.World.GameNow);
            Combat.Damage(me, mobs[0], 50, EffectType.Physical, HitOrigin.Direct, -1, arena.World.GameNow);
        }
        arena.Run(8);
        Check(mobs[0].Removed && Health(me) - mine > me.Health.Max * 0.35 && Health(mobs[1]) < mobs[1].Health.Max * 0.6,
            $"the circle goes on after the corpse is gone and heals the player 10 % a second ({mine} → {Health(me)} of {me.Health.Max}), no mob");

        Run(arena, mobs[1], "MOB_DEMON_HAZARD_LAVA", null, At(me) + new Vector2(0, 30));
        var lava = map.Objects.Values.OfType<MobArea>().Single(a => a.Holder.Name == "MOB_DEMON_HAZARD_LAVA");
        lock (arena.World.Sync) MobCasts.OwnerGone(mobs[1], death: true);
        Check(!lava.Gone, "an area without removeoncasterdeath stays");
        var drake = arena.Spawn("T4_MOB_UNDEAD_SOLDIER_VETERAN", new(1, 1));
        Run(arena, drake, "MOB_DRAGON_DRAKE_SWIPE_DOT", me);
        Check(me.Effects.Spells.Any(s => s.Spell.Name == "MOB_DRAGON_DRAKE_SWIPE_DOT"), "the drake's swipe bleeds");
        lock (arena.World.Sync)
        {
            drake.Health.Set(1, arena.World.GameNow);
            Combat.Damage(me, drake, 50, EffectType.Physical, HitOrigin.Direct, -1, arena.World.GameNow);
        }
        Check(me.Effects.Spells.All(s => s.Spell.Name != "MOB_DRAGON_DRAKE_SWIPE_DOT"), "and stops with the drake's death (removeoncasterdeath)");
    }
}
