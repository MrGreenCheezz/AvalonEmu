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

/// <summary>The item spells against the client's data (analysis/work/spell-check/SPEC.md, 2026-12): what the server read otherwise, one focus each.</summary>
public static class SpellCheckTest
{
    public static IEnumerable<(string, Action)> All =>
    [
        ("spell check §2.1-2.5: damage without a type is magic, a channel pays 4 energy a tick, energycostreduction cuts a cost, maxeffectareatargets takes the nearest 5 of 7", Defaults),
        ("spell check §2.7: JUMPSHOT2 goes 13 m back, GHOSTSTRIKE ends 5 m behind its target, a knockback's 2.5 m grow with the crowd control power, SKILLSHOT_PULL's end roots", Moves),
        ("spell check §2.8: VACUUMSLASH_EFFECT pulls after 1.2 s, SPINNING_SMASH_END hits 0.5 s after the dash, PYROBLAST_SKILLSHOT_HIT's area names its cast in key 9", Delays),
        ("spell check §2.9: ROOTSHIELD's broken shield runs its reaction, ENRAGE's end takes its stacks, three enemy hits feed PAINSPRINT, a stun feeds CC_BLOCK", Events),
        ("spell check §2.9: an ally swings CURSEDHANDS_STACKUP as its own, a kill resets MIGHTYBLOW, a mob's on-hit spell and its bite's event run, the poison slows a mob that is hit", MoreEvents),
        ("spell check §2.10: CURSEDOT_EFFECT holds 4 charges of each of 3 casters, a second mob takes MOB_UNDEAD_DECAY over with one charge more (captured), replacenever keeps the first", Stacking),
        ("spell check §2.11: TIME_FREEZE's cooldown shrinks with the item power, an interrupted ARMOR_CD_RESET waits 30 s, FLAMEPILLAR's refund is half of the whole, a cape's cooldown", Cooldowns),
        ("spell check §2.12: SPINATTACK's aim stays between 3 and 13 m, DISEMBOWEL breaks when its target gets away", Ranges),
        ("spell check §2.13-2.14: HOLYSHIELD's window lapses into 21 s, its follow-up gets 2 s back, AIR_RAID has three bolts, blocks the other slots and holds its caster in the air", Windows),
        ("spell check §2.15: a boss laser turns over its whole time, FROST_ULTIMATE's crystal waits 1 s, a late REJUVMUSHROOM_GRENADE heals strongly, the recalled daggers fly to the caster", Shapes),
        ("spell check §2.16: FIREPHOENIX flies from the picked place the picked way, an area without a rotation looks where its caster looks", Placed),
        ("spell check §2.17: ICEROCK_EXPLODE bursts at a wall and its frost path stays on the cast's line and ends there", Landscape),
        ("spell check §2.18-2.23: charges of an applyspell, FLARE slows the running cooldowns, SKULLCURSE grows with the ability power and feeds BLOODLUST, GIANTSTEPS reaches further, threat, a new form", Fields),
        ("spell check §2.24-2.25: a Mistcaller and two passives speed the cooldowns as recorded, a torch the swings, meditating five times as fast, ICEBLOCK2's own stun does not end it", Rates),
        ("spell check §2.26: whom TIME_FREEZE and FROZEN_CRYSTAL stun cannot be hurt meanwhile, a mob out of time can", Frozen),
        ("spell check §2.26: AUTOFIRE2's sixth shot explodes, the third FROST_BITE stuns, the first storm charge of the crystal mace gives 6 m, the third SEARING_FLAME hit the furious one", Counted),
        ("spell check §2.29-2.30: a Shadow Panther has its own bars, armour, strikes, passives and spells, for late comers too, and the half of its health; a polymorph takes only the spells", Forms),
        ("spell check §2.13, §2.29: a bear's W opens its roar for 8 s and waits 7 s when that lapses or as long as the roar, a knockdown gives the own body back (PR #87)", BearWindow),
        ("spell check §2.26: a hit's nodes see the charges the nodes before them took, and the spells it applies run after them, one by one", Order),
        ("spell check §2.29: an imp with three charges survives its death out of its form, a werewolf's torn enemy leaves a blood pool behind it", Rebirth),
        ("spell check §2.31-2.33: PANTHER_CLAWS' missing health is capped on mobs, the struck one is not in SHAPE_Q_CAST's cone, the sculpture explodes from afar, the imp goes to its orb", Follow),
        ("spell check §2.34: QS_WHIRLWIND2 slows a mob's swings and disarms a player, ICESHARD hits a mob with 90, GHOSTSTRIKE waits without 3 charges, REJUVENATING_BREEZE gives its target's charges", Asked),
    ];

    private static void Check(bool cond, string what) => AlbionTests.Check(cond, what);

    private static SpellTemplate T(string name) => Client.Spells!.Template(name) ?? throw new Exception($"{name} not in spells.xml");

    private static void Run(Player me, string spell, IUnit? target, double cc = 100)
    {
        var world = me.World;
        lock (world.Sync)
            SpellCasts.Execute(new SpellCasts.SpellContext(me, me.Map!, T(spell), 1, 100, target, SpellMovement.PositionOf(target ?? me, world.GameNow), world.GameNow) { CcAbilityPower = cc }, T(spell));
    }

    /// <summary>An instant, free cast of <paramref name="spell"/> (counter 7) at <paramref name="target"/> or <paramref name="aim"/>, past the request's checks.</summary>
    private static void Cast(Player me, string spell, IUnit? target = null, Vector2? aim = null)
    {
        var world = me.World;
        var now = world.GameNow;
        lock (world.Sync) SpellCasts.Start(me, new PendingCast(T(spell), 2, 7, null, 100, target, aim ?? SpellMovement.PositionOf(target ?? me, now), now, now, 0));
    }

    /// <summary>What the request's checks say to a cast of <paramref name="spell"/> from <paramref name="slot"/>; a good one is started.</summary>
    private static (PendingCast? Cast, CastRefusal Why) Press(Player me, byte slot, string spell, IUnit? target = null, Vector2? aim = null, Vector2? place = null)
    {
        var world = me.World;
        lock (world.Sync)
        {
            var now = world.GameNow;
            var check = SpellCasts.Check(me, AlbionLocal.Server.Systems.Shapes.Slots(me), slot, T(spell).Id, target?.Id ?? 0, aim ?? SpellMovement.PositionOf(target ?? me, now), 7, now, place: place);
            if (check.Cast is { } cast) SpellCasts.Start(me, cast);
            return check;
        }
    }

    /// <summary>The spells of the worn items per CharacterSpellSlot, as the session works them out (internal to the server).</summary>
    internal static int[] Slots(Player me) => (int[])typeof(Server.Network.WorldSession)
        .GetMethod("SpellSlots", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic, [typeof(Inventory)])!.Invoke(me.Session, [me.Inventory])!;

    /// <summary>The seconds until <paramref name="spell"/> is ready again.</summary>
    private static double Left(Player me, string spell) =>
        (me.Combat.Cooldowns.GetValueOrDefault(T(spell).Id) - me.World.GameNow) / (double)TimeSpan.TicksPerSecond;

    private static bool Near(double a, double b, double by = 0.2) => Math.Abs(a - b) <= by;

    private static Vector2 At(IUnit u) => SpellMovement.PositionOf(u, (u as Player)?.World.GameNow ?? ((Mob)u).World!.GameNow);

    private static void Defaults()
    {
        using var arena = new Arena();
        var world = arena.World;
        var (_, peer, me) = arena.Join("Reader", new InventoryItem("T4_2H_HOLYSTAFF"));
        var mob = arena.Spawn("T4_MOB_UNDEAD_SOLDIER_VETERAN", new Vector2(3, 0));
        var mark = peer.Events.Count;
        Run(me, "MAGICSHOCK", mob);
        arena.Run(0.2);
        var hit = Since(peer, mark).First(e => e.Code == EventCodes.HealthUpdate && L(e.P, 0) == mob.Id).P;
        Check(L(hit, 4) == (byte)EffectType.Magic, $"MAGICSHOCK's untyped damage: HealthUpdate key 4 magic (got {hit[4]})");

        mark = peer.Events.Count;
        Cast(me, "HOLYEXPLOSION");
        arena.Run(5);
        var channel = T("HOLYEXPLOSION_CHANNELING");
        var paid = Since(peer, mark).Where(e => e.Code == EventCodes.EnergyUpdate && e.P.TryGetValue(6, out var s) && Convert.ToInt16(s) == channel.Id).ToList();
        Check(channel.Channel!.Count > 1 && paid.Count == channel.Channel.Count && paid.All(e => L(e.P, 4) == 7 && Convert.ToDouble(e.P[2]) < 0),
              $"HOLYEXPLOSION's {channel.Channel.Count} ticks cost energy each (got {Show(paid)})");

        var bolt = T("FIRESTAFFBOLT2");
        var full = Combat.EnergyCost(me, bolt, me.Inventory.Equipment[0]);
        Run(me, "GHOSTSTRIKE_BUFF", null);
        arena.Run(0.1);
        var cut = me.Effects.Sum("energycostreduction", world.GameNow);
        var less = Combat.EnergyCost(me, bolt, me.Inventory.Equipment[0]);
        Check(cut > 0 && Math.Abs(less - full * (1 - cut)) <= 1 && less < full, $"energycostreduction {cut}: {full} → {less}");

        var crowd = Enumerable.Range(0, 7).Select(i => arena.Spawn("T4_MOB_ROAMING_UNDEAD_GHOUL", new Vector2(0.4f * i, -20))).ToList();
        Run(me, "BURNINGARROWS_EFFECT", crowd[0]);
        Check(crowd.Select(m => m.Health.At(world.GameNow) < m.Health.Max).SequenceEqual([true, true, true, true, true, false, false]),
              $"BURNINGARROWS_EFFECT reaches the nearest 5 (got {string.Join(", ", crowd.Select(m => m.Health.At(world.GameNow)))})");
    }

    private static void Moves()
    {
        using var arena = new Arena();
        var world = arena.World;
        var (_, _, me) = arena.Join("Mover", new InventoryItem("T4_2H_BOW"));
        var map = me.Map!;
        AlbionLocal.Server.AI.MobNav.Use(map, WalkGrid.FromCells((int)arena.Stand.X - 40, (int)arena.Stand.Y - 40, (int)arena.Stand.X + 40, (int)arena.Stand.Y + 40, [], [arena.Stand]));
        var from = At(me);
        var hit = arena.Spawn("T4_MOB_UNDEAD_SOLDIER_VETERAN", new Vector2(0, 3));
        Cast(me, "JUMPSHOT2", aim: from + new Vector2(0, 2));
        arena.Run(0.1);
        Check(hit.Health.At(world.GameNow) < hit.Health.Max && List(hit).Contains("JUMPSHOT2_EFFECT"), $"its area (target self) hits the enemies: {hit.Health.At(world.GameNow):0} of {hit.Health.Max:0}, {List(hit)}");
        arena.Run(0.9);
        Check(Vector2.Distance(At(me), from + new Vector2(0, -13)) < 0.1f, $"JUMPSHOT2 aimed north: 13 m south (got {At(me) - from})");

        lock (world.Sync) me.Teleport(from, 0, DateTime.UtcNow);
        arena.Run(0.5);
        var mob = arena.Spawn("T4_MOB_UNDEAD_SOLDIER_VETERAN", new Vector2(6, 0));
        Cast(me, "GHOSTSTRIKE", mob);
        arena.Run(0.6);
        Check(Vector2.Distance(At(me), At(mob) + new Vector2(5, 0)) < 0.2f, $"GHOSTSTRIKE (enddistance -5): through the target, 5 m behind it (got {At(me) - At(mob)})");

        var settings = Client.GameData!.Effects;
        foreach (var cc in new[] { 100.0, 207.38 })
        {
            var victim = arena.Spawn("T4_MOB_UNDEAD_SOLDIER_VETERAN", new Vector2(15, 10));
            var start = At(victim);
            Run(me, "PYROBLAST_SKILLSHOT_IMPACT_KNOCKBACK", victim, cc);
            arena.Run(1.5);
            var expected = SpellEffects.CcDuration(2.5, cc, settings.CcFactorPlayers, Combat.Worn(me, "bonusccdurationvsmobs"), SpellEffects.ResistanceOf(victim, world.GameNow), 0);
            var line = Vector2.Normalize(start - At(me));
            Check(Math.Abs(Vector2.Distance(At(victim), start) - expected) < 0.05 && Vector2.Distance(At(victim), start + line * (float)expected) < 0.05,
                  $"2.5 m with CcAp {cc}: {expected:0.##} m away from the caster (got {Vector2.Distance(At(victim), start):0.##})");
            Check(victim.Effects.Find(T("PYROBLAST_SKILLSHOT_IMPACT_KNOCKBACK").Id, me.Id) is null, "a push alone is not in the list");
        }

        var hooked = arena.Spawn("T4_MOB_UNDEAD_SOLDIER_VETERAN", new Vector2(0, 14));
        lock (world.Sync) me.Teleport(from, 0, DateTime.UtcNow);
        arena.Run(0.5);
        Run(me, "SPIRIT_CHARGE", null);
        Run(me, "SKILLSHOT_PULL_EFFECT", hooked);
        arena.Run(1);
        Check(Math.Abs(Vector2.Distance(At(hooked), At(me)) - 4) < 0.2f && SpellEffects.Rooted(hooked, world.GameNow),
              $"SKILLSHOT_PULL_EFFECT: 4 m from the caster, then SKILLSHOT_PULL_EFFECT2's root (got {Vector2.Distance(At(hooked), At(me)):0.##} m, {string.Join(", ", hooked.Effects.Spells.Select(s => s.Spell.Name))})");
    }

    private static void Delays()
    {
        using var arena = new Arena();
        var world = arena.World;
        var (_, peer, me) = arena.Join("Waiter", new InventoryItem("T4_2H_HAMMER"));
        var cursed = arena.Spawn("T4_MOB_UNDEAD_SOLDIER_VETERAN", new Vector2(8, 0));
        var near = arena.Spawn("T4_MOB_UNDEAD_SOLDIER_VETERAN", new Vector2(14, 0));
        var start = At(near);
        lock (world.Sync)
        {
            var slash = T("VACUUMSLASH_EFFECT");
            SpellCasts.Execute(new SpellCasts.SpellContext(me, me.Map!, T("VACUUMSLASH"), 1, 100, cursed, At(cursed), world.GameNow) { Depth = 1, FromArea = true }, slash);
        }
        arena.Run(1.1);
        Check(At(near) == start && near.Health.At(world.GameNow) == near.Health.Max, "nothing for 1.2 s");
        arena.Run(0.6);
        Check(Vector2.Distance(At(near), At(cursed)) < 2.1f && near.Health.At(world.GameNow) < near.Health.Max && cursed.Health.At(world.GameNow) < cursed.Health.Max,
              $"then the neighbours come to the cursed enemy, all are hit (got {Vector2.Distance(At(near), At(cursed)):0.##} m)");

        var mark = peer.Events.Count;
        Cast(me, "SPINNING_SMASH", aim: At(me) + new Vector2(0, 5));
        arena.Run(2);
        var end = Since(peer, mark).Single(e => e.Code == EventCodes.CastSpell && Convert.ToInt16(e.P[3]) == T("SPINNING_SMASH_END").Id).P;
        Check(L(end, 5) - L(end, 4) == SpellCasts.Seconds(0.5), $"SPINNING_SMASH_END: CastSpell key 5 = key 4 + 0.5 s (got {(L(end, 5) - L(end, 4)) / 10000.0} ms)");

        mark = peer.Events.Count;
        Cast(me, "PYROBLAST_SKILLSHOT", cursed);
        arena.Run(2);
        var area = Since(peer, mark).Single(e => e.Code == EventCodes.NewSpellEffectArea).P;
        Check(Convert.ToInt16(area[4]) == T("PYROBLAST_SKILLSHOT_HIT").Id && (!area.TryGetValue(8, out var own) || Convert.ToByte(own) == 0) && Convert.ToByte(area[9]) == 7 && area[10] is true
              && Since(peer, mark).Any(e => e.Code == EventCodes.CastSpell && Convert.ToInt16(e.P[3]) == T("PYROBLAST_SKILLSHOT_HIT").Id),
              $"the channel's end: CastSpell, the area with 8 0, 9 the cast's counter, 10 true (got {Show([(EventCodes.NewSpellEffectArea, area)])})");
    }

    /// <summary>The charges of <paramref name="spell"/> in force on <paramref name="unit"/>.</summary>
    private static int Stacks(IUnit unit, string spell)
    {
        var now = SpellEvents.WorldOf(unit)!.GameNow;
        return unit.Effects.Spells.Where(s => s.Spell.Name == spell && s.Live(now)).Sum(s => s.Stacks);
    }

    private static string List(IUnit unit) => string.Join(", ", unit.Effects.Spells.Select(s => $"{s.Spell.Name} x{s.Stacks}"));

    /// <summary>One hit of <paramref name="mob"/> on <paramref name="me"/>.</summary>
    private static void Hit(Arena arena, Mob mob, Player me, float damage)
    {
        lock (me.World.Sync) Combat.DamagePlayer(mob, me, damage, EffectType.Physical, HitOrigin.Direct, T("MOB_DRAGON_DRAKE_BITE_EFFECT").Id, me.World.GameNow);
        arena.Run(0.2);
    }

    private static void Events()
    {
        using var arena = new Arena();
        var world = arena.World;
        var (_, _, me) = arena.Join("Sufferer", new InventoryItem("T4_2H_BOW"));
        var mob = arena.Spawn("T4_MOB_UNDEAD_SOLDIER_VETERAN", new Vector2(30, 0));

        var near = arena.Spawn("T4_MOB_UNDEAD_SOLDIER_VETERAN", new Vector2(4, 0));
        Cast(me, "ROOTSHIELD");
        arena.Run(0.2);
        Check(Stacks(me, "ROOTSHIELD_SHIELD") == 1 && Stacks(me, "ROOTSHIELD_EFFECT") == 1, $"ROOTSHIELD: the shield and its watcher (got {List(me)})");
        Hit(arena, mob, me, (float)SpellEffects.ShieldOf(me, world.GameNow) + 50);
        Check(Stacks(me, "ROOTSHIELD_SHIELD") == 0 && Stacks(near, "ROOTSHIELD_EFFECT2") == 1 && SpellEffects.Rooted(near, world.GameNow) && Stacks(me, "ROOTSHIELD_EFFECT") == 0,
              $"broken: ROOTSHIELD_REACT roots the enemy at 4 m (got {List(me)}; {List(near)})");

        Cast(me, "ENRAGE");
        arena.Run(0.2);
        Hit(arena, mob, me, 5);
        Check(Stacks(me, "ENRAGE_BUFF") == 2, $"ENRAGE: one stack of its own, one of the hit (got {List(me)})");
        arena.Run(10);
        Check(Stacks(me, "ENRAGE_BUFF") == 0, $"ENRAGE's end takes ENRAGE_BUFF (100 s) with it (got {List(me)})");

        Cast(me, "PAINSPRINT");
        arena.Run(0.1);
        for (var i = 0; i < 4; i++) Hit(arena, mob, me, 5);
        Check(Stacks(me, "PAINSPRINT_EFFECT") == 3, $"PAINSPRINT: a stack for each enemy hit, 3 at most (got {List(me)})");

        Cast(me, "CC_BLOCK");
        arena.Run(0.1);
        lock (world.Sync)
            MobCasts.Execute(new MobCasts.MobHit(mob, me.Map!, T("MOB_DRAGON_FIRE_MELEEATTACK_SMASH_HIT_STUN"), 0, 100, me, At(me), world.GameNow), T("MOB_DRAGON_FIRE_MELEEATTACK_SMASH_HIT_STUN"));
        Check(SpellEffects.Stunned(me, world.GameNow), "the stun lands");
        arena.Run(0.2);
        Check(Stacks(me, "CC_BLOCK_EFFECT") == 1 && !SpellEffects.Stunned(me, world.GameNow), $"then CC_BLOCK answers: the stun is gone (got {List(me)})");
    }

    private static void MoreEvents()
    {
        using var arena = new Arena();
        var world = arena.World;
        var (_, _, me) = arena.Join("Helper", new InventoryItem("T4_MAIN_SWORD"));
        var (_, peer, ally) = arena.Join("Ally", new InventoryItem("T4_2H_BOW"));
        var mob = arena.Spawn("T4_MOB_UNDEAD_SOLDIER_VETERAN", new Vector2(6, 0));

        Run(me, "CURSEDHANDS_STACKUP", ally);
        arena.Run(1.2);
        Check(Stacks(ally, "CURSEDHANDS_STACKUP_STACK") is > 1 and var stacks, $"the ally charges up (got {List(ally)})");
        var mark = peer.Events.Count;
        lock (world.Sync) SpellEffects.Trigger(ally, "AutoAttack", mob, world.GameNow);
        arena.Run(0.1);
        var hit = Since(peer, mark).FirstOrDefault(e => e.Code == EventCodes.HealthUpdate && L(e.P, 0) == mob.Id).P;
        Check(hit is not null && L(hit, 6) == ally.Id && Convert.ToInt16(hit[7]) == T("CURSEDHANDS_STACKUP_DAMAGE").Id && Stacks(ally, "CURSEDHANDS_STACKUP_STACK") <= 1,
              $"its attack spends the charges as its own hit (got {(hit is null ? "none" : Show([(EventCodes.HealthUpdate, hit)]))}; {List(ally)})");

        var weak = arena.Spawn("T4_MOB_ROAMING_UNDEAD_GHOUL", new Vector2(0, 6));
        var blow = T("MIGHTYBLOW");
        lock (world.Sync)
        {
            me.Combat.Cooldowns[blow.Id] = world.GameNow + SpellCasts.Seconds(12);
            weak.Health.Set(1, world.GameNow);
        }
        Run(me, "MIGHTYBLOW_DAMAGE0", mob);
        Check(me.Combat.Cooldowns.ContainsKey(blow.Id), "a hit that does not kill keeps the cooldown");
        Run(me, "MIGHTYBLOW_DAMAGE0", weak);
        Check(weak.Dead && !(me.Combat.Cooldowns.TryGetValue(blow.Id, out var until) && until > world.GameNow), "the kill resets it");

        lock (world.Sync)
        {
            MobCasts.Execute(new MobCasts.MobHit(mob, me.Map!, T("MOB_AVALON_BERSERK_AUTOATTACK"), 0, 100, mob, At(mob), world.GameNow), T("MOB_AVALON_BERSERK_AUTOATTACK"));
            SpellEffects.Trigger(mob, "AutoAttack", me, world.GameNow);
        }
        var health = me.Health.At(world.GameNow);
        arena.Run(1.1);
        Check(me.Health.At(world.GameNow) < health - 100, $"MOB_AVALON_BERSERK_AUTOATTACK's blow falls 0.9 s after the mob's attack (got {health} → {me.Health.At(world.GameNow)})");
        lock (world.Sync)
        {
            MobCasts.Execute(new MobCasts.MobHit(mob, me.Map!, T("MOB_DRAGON_DRAKE_BITE_EFFECT"), 0, 100, me, At(me), world.GameNow), T("MOB_DRAGON_DRAKE_BITE_EFFECT"));
            Check(Stacks(me, "MOB_DRAGON_DRAKE_BITE_DEBUFF") == 1, $"the bite cost health: its debuff (got {List(me)})");
        }

        Run(me, "POTION_POISON_P1", mob);
        arena.Run(0.5);
        Run(me, "MAGICSHOCK", mob);
        Check(Stacks(mob, "POTION_POISON_P1_SLOW") == 1, $"a hit on the poisoned mob slows it (got {List(mob)})");
    }

    private static void Cooldowns()
    {
        using var arena = new Arena { Setup = c =>
        {
            c.Equipment[2] = new InventoryItem("T8_HEAD_LEATHER_UNDEAD") { Active = ["ARMOR_CD_RESET"] };
            c.Equipment[6] = new InventoryItem("T4_CAPEITEM_FW_BRIDGEWATCH");
        } };
        var world = arena.World;
        var (_, peer, me) = arena.Join("Freezer", new InventoryItem("T4_2H_ARCANESTAFF") { Active = [null, null, "TIME_FREEZE"] });
        var factor = SpellCasts.CooldownFactorOf(me);
        var power = Combat.ItemPower(me, me.Inventory.Equipment[0]!);
        var (_, why) = Press(me, 2, "TIME_FREEZE", aim: At(me) + new Vector2(5, 0));
        Check(power > 0 && Near(Left(me, "TIME_FREEZE"), (72 - 2.5 * power / 100) * factor), $"TIME_FREEZE at item power {power:0}: {Left(me, "TIME_FREEZE"):0.0} s ({why})");
        arena.Run(1);
        var cape = me.Effects.Spells.FirstOrDefault(s => s.Spell.Name == "PASSIVE_CAPE_BRIDGEWATCH_COOLDOWN");
        var capePower = Combat.ItemPower(me, me.Inventory.Equipment[6]!);
        Check(cape is not null && Near(cape.Subs[0].DurationMs / 1000.0, 74.5 - 1.5 * capePower / 100), $"the cape at item power {capePower:0}: {cape?.Subs[0].DurationMs} ms");

        var (cast, refused) = Press(me, 4, "ARMOR_CD_RESET");
        arena.Run(0.2);
        Check(cast is not null, $"ARMOR_CD_RESET starts ({refused})");
        lock (world.Sync) SpellCasts.Cancel(me, cast!, interrupted: true);
        Check(Near(Left(me, "ARMOR_CD_RESET"), 30 * factor), $"interrupted: ready in {Left(me, "ARMOR_CD_RESET"):0.0} s, half of its 60");

        // TIME_FREEZE sits in the slot the refund names: half of its whole length comes off, not half of the rest.
        arena.Run(10);
        var before = Left(me, "TIME_FREEZE");
        var whole = me.Combat.CooldownSpans[T("TIME_FREEZE").Id] / (double)TimeSpan.TicksPerSecond;
        var mark = peer.Events.Count;
        Run(me, "FLAMEPILLAR_CD_REDUCE", null);
        Check(Near(before - Left(me, "TIME_FREEZE"), whole / 2), $"a refund of 0.5: {before:0.0} → {Left(me, "TIME_FREEZE"):0.0} s of {whole:0.0}");
        Check(Since(peer, mark).Any(e => e.Code == EventCodes.SpellCooldownUpdate), "and its SpellCooldownUpdate");
    }

    private static void Ranges()
    {
        using (var arena = new Arena())
        {
            var (_, _, me) = arena.Join("Spinner", new InventoryItem("T4_2H_DUALSWORD") { Active = [null, null, "SPINATTACK"] });
            var slots = Slots(me);
            float Reach(float metres)
            {
                lock (arena.World.Sync)
                    return SpellCasts.Check(me, slots, 2, T("SPINATTACK").Id, 0, At(me) + new Vector2(metres, 0), 1, arena.World.GameNow).Cast is { } cast ? Vector2.Distance(cast.Aim, At(me)) : -1;
            }
            Check(Near(Reach(1), 3, 0.01) && Near(Reach(8), 8, 0.01) && Near(Reach(20), 13, 0.01), $"aims at 1, 8 and 20 m land at {Reach(1)}, {Reach(8)} and {Reach(20)} m");
        }
        using (var arena = new Arena())
        {
            var (_, _, me) = arena.Join("Ripper", new InventoryItem("T4_2H_CLAWPAIR") { Active = [null, null, "DISEMBOWEL"] });
            var mob = arena.Spawn("T4_MOB_UNDEAD_SOLDIER_VETERAN", new Vector2(2, 0));
            var (_, why) = Press(me, 2, "DISEMBOWEL", mob);
            arena.Run(0.8);
            Check(me.Combat.Channel is not null, $"DISEMBOWEL channels ({why})");
            var away = arena.Stand + new Vector2(20, 0);
            lock (arena.World.Sync) typeof(Mob).GetProperty("Movement")!.SetValue(mob, mob.Movement with { From = away, Target = away, Speed = 0 }); // internal to the server
            arena.Run(0.5);
            Check(me.Combat.Channel is null, "its target 20 m away: the channel is over");
        }
    }

    private static void Windows()
    {
        using (var arena = new Arena())
        {
            var (_, _, me) = arena.Join("Shielder", new InventoryItem("T4_2H_DIVINESTAFF") { Active = [null, null, "HOLYSHIELD"] });
            var factor = SpellCasts.CooldownFactorOf(me);
            var (_, why) = Press(me, 2, "HOLYSHIELD", me);
            arena.Run(1);
            Check(me.Combat.Multi.ContainsKey(2), $"HOLYSHIELD opens its window ({why})");
            arena.Run(4);
            var (_, late) = Press(me, 2, "HOLYSHIELD", me);
            Check(late == CastRefusal.Cooldown && Near(Left(me, "HOLYSHIELD"), 4 + 21 * factor - 5, 0.3), $"the window lapsed: {late}, ready in {Left(me, "HOLYSHIELD"):0.0} s");
            arena.Run(22);
            me.Energy.Set(me.Energy.Max, arena.World.GameNow);
            Check(Press(me, 2, "HOLYSHIELD", me).Cast is not null, "after that it casts again");
            arena.Run(2);
            var (_, follow) = Press(me, 2, "HOLYSHIELD_MULTI");
            Check(Near(Left(me, "HOLYSHIELD"), (25 - 2) * factor, 0.3) && !me.Combat.Multi.ContainsKey(2), $"its follow-up 2 s later: {Left(me, "HOLYSHIELD"):0.0} s ({follow})");
        }
        using (var arena = new Arena())
        {
            var (_, peer, me) = arena.Join("Raider", new InventoryItem("T4_2H_BOW_CRYSTAL") { Active = ["MULTISHOT2", null, "AIR_RAID"] });
            var (_, why) = Press(me, 2, "AIR_RAID", aim: At(me) + new Vector2(5, 0));
            arena.Run(0.5);
            Check(me.Combat.Multi.ContainsKey(2) && Stacks(me, "AIR_RAID") == 3, $"AIR_RAID is up with 3 charges ({why}; {List(me)})");
            Check(me.Effects.Has("root", arena.World.GameNow), $"its own root holds it up there, immune as it is ({List(me)})");
            var first = Slots(me)[0];
            lock (arena.World.Sync)
                Check(SpellCasts.Check(me, Slots(me), 0, first, 0, At(me) + new Vector2(5, 0), 1, arena.World.GameNow).Why == CastRefusal.SlotBlocked, "the other slots are blocked");
            var mark = peer.Events.Count;
            List<CastRefusal> bolts = [];
            for (var i = 0; i < 3; i++)
            {
                bolts.Add(Press(me, 2, "AIR_RAID_BOLTS", aim: At(me) + new Vector2(5, 0)).Why);
                arena.Run(0.6);
            }
            var closed = Since(peer, mark).FirstOrDefault(e => e.Code == EventCodes.CancelMultiSpellSlots).P;
            Check(bolts.All(b => b == CastRefusal.None) && Stacks(me, "AIR_RAID") == 0 && !me.Effects.Has("root", arena.World.GameNow) && !me.Combat.Multi.ContainsKey(2) && closed is not null && Left(me, "AIR_RAID") > 20,
                  $"three bolts ({string.Join(", ", bolts)}) and off the ground no more, then the window closes: ready in {Left(me, "AIR_RAID"):0.0} s");
        }
    }

    private static void Shapes()
    {
        static bool In(string spell, int area, double t, Vector2 at, out SpellAreas.ShapeNode? shape)
        {
            var node = T(spell).Effects.Where(e => e.Name.LocalName == "spelleffectarea").ElementAt(area);
            return SpellAreas.Inside([.. SpellAreas.Nodes(node)], 0, Vector2.Zero, 0, 0, at, 0.5f, SpellCasts.Seconds(t), default, out shape);
        }
        Vector2 Way(float degrees, float metres) => SpellMovement.Facing(degrees) * metres;
        Check(In("MOB_AVALON_ARCHMAGE_LASER_LM_CHANNELING", 2, 0, Way(-60, 15), out _) && !In("MOB_AVALON_ARCHMAGE_LASER_LM_CHANNELING", 2, 0, Way(-20, 15), out _)
              && In("MOB_AVALON_ARCHMAGE_LASER_LM_CHANNELING", 2, 1.25, Way(-20, 15), out _) && In("MOB_AVALON_ARCHMAGE_LASER_LM_CHANNELING", 2, 2.49, Way(20, 15), out _)
              && !In("MOB_AVALON_ARCHMAGE_LASER_LM_CHANNELING", 2, 0.625, Way(-40, 15), out _),
            "S0:-60;1:20 turns from -60 to 20 degrees in the area's 2.5 s, slowly at first");
        Check(!In("FROST_ULTIMATE", 1, 0.9, Vector2.Zero, out _) && In("FROST_ULTIMATE", 1, 1.1, new Vector2(6, 0), out _) && !In("FROST_ULTIMATE", 1, 1.6, Vector2.Zero, out _),
            "the crystal's burst is there from 1.01 to 1.5 s only");
        Check(In("FROST_ULTIMATE", 0, 0.2, new Vector2(3, 0), out var spared) && spared!.Override == "NONE" && In("FROST_ULTIMATE", 0, 0, new Vector2(3, 0), out var first) && first!.Override is null,
            "FROST_ULTIMATE's growing inner circle applies nothing");
        Check(In("FIREPHOENIX", 0, 0, new Vector2(0, 1.5f), out _) && !In("FIREPHOENIX", 0, 0, new Vector2(0, 16.5f), out _), "\"AS: 0:1.5; 1.25:16.5\" starts at 1.5 m");

        using var arena = new Arena();
        var (_, peer, me) = arena.Join("Gardener", new InventoryItem("T4_MAIN_NATURESTAFF"));
        var here = At(me);
        Cast(me, "REJUVMUSHROOM_GRENADE", aim: here + new Vector2(6, 0));
        arena.Run(3.6);
        Check(!List(me).Contains("REJUVENATION_STACK"), $"nobody touched the mushroom yet: {List(me)}");
        me.Teleport(here + new Vector2(6, 0), 0, DateTime.UtcNow);
        arena.Run(0.3);
        Check(Stacks(me, "REJUVENATION_STACK") == 3, $"after 3 s it gives three charges: {List(me)}");

        var mark = peer.Events.Count;
        here = At(me);
        var ring = here + new Vector2(10, 0);
        lock (arena.World.Sync)
            SpellCasts.Execute(new SpellCasts.SpellContext(me, me.Map!, T("CRYSTAL_DAGGER_BLADE_RING_RECALL"), 1, 100, null, ring, arena.World.GameNow), T("CRYSTAL_DAGGER_BLADE_RING_RECALL"));
        var daggers = me.Map!.Objects.Values.OfType<SpellArea>().Where(a => a.Holder.Name == "CRYSTAL_DAGGER_BLADE_RING_RECALL").ToList();
        Vector2 Of(SpellArea a, double t) => a.Shapes[0].Frame(a.Origin, a.Yaw, t, a.Ends).Center;
        Check(daggers.Count == 6 && daggers.All(a => Near(Vector2.Distance(Of(a, 0), ring), 6.5, 0.01) && Vector2.Distance(Of(a, 0.35), here) < 0.01f)
              && daggers.Select(a => Math.Round(Of(a, 0).X, 1) + " " + Math.Round(Of(a, 0).Y, 1)).Distinct().Count() == 6,
            $"six daggers from the ring to the caster: {string.Join("; ", daggers.Select(a => $"{Of(a, 0)} -> {Of(a, 0.35)}"))}");
        arena.Run(0.1);
        Check(Since(peer, mark).Where(e => e.Code == EventCodes.NewSpellEffectArea).All(e => e.P.ContainsKey(12)), "their event tells where the caster was");
    }

    private static void Placed()
    {
        using var arena = new Arena();
        var (_, peer, me) = arena.Join("Phoenix", new InventoryItem("T4_2H_FIRE_RINGPAIR_AVALON") { Active = [null, null, "FIREPHOENIX"] });
        var here = At(me);
        var place = here + new Vector2(6, 0);
        var south = arena.Spawn("T4_MOB_UNDEAD_SOLDIER_VETERAN", new Vector2(6, -9));
        var north = arena.Spawn("T4_MOB_UNDEAD_SOLDIER_VETERAN", new Vector2(6, 9));
        var mark = peer.Events.Count;
        var (cast, why) = Press(me, 2, "FIREPHOENIX", aim: place + new Vector2(0, -4), place: place);
        var now = arena.World.GameNow;
        var (s0, n0) = (south.Health.At(now), north.Health.At(now));
        arena.Run(2);
        now = arena.World.GameNow;
        Check(cast?.Place == place && south.Health.At(now) < s0 && north.Health.At(now) >= n0,
            $"it flies south from the place ({why}): south {s0:0} -> {south.Health.At(now):0}, north {n0:0} -> {north.Health.At(now):0}");
        var area = Since(peer, mark).First(e => e.Code == EventCodes.NewSpellEffectArea).P;
        Check(Near(Convert.ToSingle(area[3]), 180, 0.1) && area[2] is float[] at && Near(at[0], place.X, 0.01) && Near(at[1], place.Y, 0.01), "the areas lie at the place, turned south");
        arena.Run(35);
        me.Energy.Set(me.Energy.Max, arena.World.GameNow);
        var (bot, refused) = Press(me, 2, "FIREPHOENIX", aim: here + new Vector2(0, 5)); // without a second point, as the bots
        Check(bot is not null && Near(bot.Aim.X, here.X, 0.01) && bot.Aim.Y > bot.Place!.Value.Y, $"without one it goes on the way the caster looks ({refused})");

        var mob = arena.Spawn("T4_MOB_UNDEAD_MAGE", new Vector2(-8, 0));
        var slow = T("MOB_UNDEAD_MAGE_AOE_SLOW");
        mark = peer.Events.Count;
        lock (arena.World.Sync)
            MobCasts.Start(arena.World, me.Map!, new MobCast { Caster = mob, Spell = slow, Point = At(me), Start = arena.World.GameNow, End = arena.World.GameNow, Ap = 100, Counter = 1 });
        arena.Run(1);
        Check(Since(peer, mark).FirstOrDefault(e => e.Code == EventCodes.NewSpellEffectArea) is { } slowing && Near(Convert.ToSingle(slowing.P[3]), 90, 1),
            "MOB_UNDEAD_MAGE_AOE_SLOW's area carries the mage's direction, as recorded");
    }

    private static void Landscape()
    {
        using var arena = new Arena();
        var (_, _, me) = arena.Join("Snowball", new InventoryItem("T4_MAIN_FROSTSTAFF_KEEPER") { Active = [null, null, "ICEROCK_EXPLODE"] });
        var map = me.Map!;
        var here = At(me);
        var (sx, sz) = ((int)Math.Floor(here.X), (int)Math.Floor(here.Y));
        Server.AI.MobNav.Use(map, WalkGrid.FromCells(sx - 40, sz - 40, sx + 40, sz + 40, Enumerable.Range(sz - 20, 41).Select(z => (sx + 10, z)), [here]));
        var aside = arena.Spawn("T4_MOB_UNDEAD_SOLDIER_VETERAN", new Vector2(8, 4));
        var before = aside.Health.At(arena.World.GameNow);
        var (_, why) = Press(me, 2, "ICEROCK_EXPLODE", aim: here + new Vector2(20, 0));
        arena.Run(0.8);
        Check(aside.Health.At(arena.World.GameNow) >= before, $"the snowball rolls past the mob 4 m aside ({why})");
        me.Teleport(here + new Vector2(-3, -6), 0, DateTime.UtcNow);
        arena.Run(0.7);
        var areas = map.Objects.Values.OfType<SpellArea>().ToList();
        var path = areas.Where(a => a.Holder.Name == "ICEROCK_EXPLODE_FROST_PATH").Select(a => a.Shapes[0].Frame(a.Origin, a.Yaw, 0).Center - here).OrderBy(d => d.X).ToList();
        Check(aside.Health.At(arena.World.GameNow) < before && areas.All(a => a.Holder.Name != "ICEROCK_EXPLODE"), "it bursts at the wall, 5 m around");
        Check(path.Count is >= 3 and <= 4 && path.All(d => Math.Abs(d.Y) < 0.1f) && Near(path[0].X, 1.5, 0.1) && path[^1].X < 14,
            $"the frost path lies on the cast's line up to the wall: {string.Join("; ", path.Select(d => $"{d.X:0.0}, {d.Y:0.0}"))}");
    }

    /// <summary><paramref name="spell"/> of nobody on <paramref name="me"/>, as an enemy's hit lists it.</summary>
    private static void Suffer(Player me, string spell)
    {
        var world = me.World;
        lock (world.Sync)
        {
            SpellEffects.Apply(world, me, T(spell), 0, 100, 100, world.GameNow, [.. T(spell).Effects.Select((node, i) => SpellEffects.Make(world, me, 100, 100, node, i, me, world.GameNow))]);
            SpellEffects.Refresh(world, me);
        }
    }

    private static void Fields()
    {
        using var arena = new Arena(ai: true);
        var world = arena.World;
        var (_, peer, me) = arena.Join("Checker", new InventoryItem("T4_2H_DUALHAMMER_HELL") { Active = [null, null, "GIANTSTEPS"] });
        var mob = arena.Spawn("T4_MOB_UNDEAD_SOLDIER_VETERAN", new Vector2(1, 0));
        var other = arena.Spawn("T4_MOB_UNDEAD_SOLDIER_VETERAN", new Vector2(1, 1));

        // GIANTSTEPS: the reach, and the cooldown that FLARE slows.
        var reach = Combat.WeaponOf(me).Range;
        Press(me, 2, "GIANTSTEPS", me);
        arena.Run(0.2);
        Check(Near(Combat.WeaponOf(me).Range, reach * 1.5, 0.001), $"half as far again: {reach} -> {Combat.WeaponOf(me).Range}");
        me.Combat.Cooldowns[T("GIANTSTEPS").Id] = world.GameNow + SpellCasts.Seconds(20);
        me.Combat.CooldownSpans[T("GIANTSTEPS").Id] = SpellCasts.Seconds(30);
        me.Combat.Multi.Clear();
        var mark = peer.Events.Count;
        Suffer(me, "FLARE_EFFECT");
        Check(Near(Left(me, "GIANTSTEPS"), 20 / 0.34, 0.1) && Since(peer, mark).Any(e => e.Code == EventCodes.SpellCooldownUpdate && e.P.ContainsKey(1) && !e.P.ContainsKey(2) && !e.P.ContainsKey(3)),
            $"20 s at a third of the rate: {Left(me, "GIANTSTEPS"):0.0} s");
        arena.Run(5.2);
        Check(Near(Left(me, "GIANTSTEPS"), 20 - 5 * 0.34 - 0.2, 0.2) && me.Combat.CooldownRate == 1, $"5 s took 1.7 s off it: {Left(me, "GIANTSTEPS"):0.0} s");

        // The damage: "absolute" is the plain change, a tick of ondamageevent="always" is a direct hit.
        double Hurt(Mob on, double ap, string spell, double seconds)
        {
            var before = on.Health.At(world.GameNow);
            lock (world.Sync)
                SpellCasts.Execute(new SpellCasts.SpellContext(me, me.Map!, T(spell), 1, ap, on, on.Position, world.GameNow), T(spell));
            var after = on.Health.At(world.GameNow);
            arena.Run(seconds);
            return before - after;
        }
        var (weak, strong) = (Hurt(mob, 100, "UNDEADARROWS_EFFECT", 0.1), Hurt(other, 200, "UNDEADARROWS_EFFECT", 0.1));
        Check(weak > 0 && Near(strong / weak, 2, 0.05), $"UNDEADARROWS_EFFECT doubles with the ability power: {weak}, {strong}");
        Run(me, "BLOODLUST", me);
        Hurt(mob, 100, "FIRESTAFFBOLT2", 0.1);
        var bolt = Stacks(me, "BLOODLUST_COUNT");
        arena.Run(1.5);
        Check(Stacks(me, "BLOODLUST_COUNT") == bolt, $"the burn is no direct hit: {List(me)}");
        Hurt(mob, 100, "SKULLCURSE_EFFECT", 1.4);
        Check(Stacks(me, "BLOODLUST_COUNT") == bolt + 3, $"three ticks of the skull are: {List(me)}");

        // Threat and diminishing returns.
        arena.Run(6);
        Run(me, "THREATENINGSTRIKE_HAMMER", other); // its buff is in force for the hits after it
        var hated = other.Threat.GetValueOrDefault(me);
        var hurt = Hurt(other, 100, "UNDEADARROWS_EFFECT", 0);
        var threat = other.Threat.GetValueOrDefault(me) - hated;
        Check(hurt > 0 && Near(threat, hurt * 5 * other.Template.DamageAggroFactor, 1.5 * 5), $"five times the threat: {hurt} damage, {threat} threat");
        Run(me, "KNOCKOUT", mob);
        Check(Near(SpellEffects.Diminishing(world, mob, "stun", world.GameNow), 0.3 * 1.5 * 0.7, 0.001), $"KNOCKOUT counts {SpellEffects.Diminishing(world, mob, "stun", world.GameNow):0.000}");

        // A new form ends what belongs to the old one.
        Suffer(me, "SHAPESHIFT_BUFF_TRANSFORM_EFFECT");
        var human = me.Effects.Sum("hitpointsmaxbonus", world.GameNow);
        arena.Run(0.05); // what the change itself gives stays
        Run(me, "SHAPESHIFT_BEAR", me);
        Check(human > 0 && me.Effects.Sum("hitpointsmaxbonus", world.GameNow) == 0 && me.Effects.Has("transformation", world.GameNow), $"{List(me)}");
        Suffer(me, "PASSIVE_SHAPE_BEAR_ENRAGE");
        lock (world.Sync) SpellEffects.Remove(world, me, s => s.Spell.Name == "SHAPESHIFT_BEAR");
        arena.Run(0.1);
        Check(me.Effects.Sum("magiccasttimereduction", world.GameNow) == 0, $"the rage ends with the bear: {List(me)}");
    }

    private static void Counted()
    {
        using var arena = new Arena();
        var world = arena.World;
        var (_, _, me) = arena.Join("Checker", new InventoryItem("T4_MAIN_FIRESTAFF") { Passive = [] });
        var mob = arena.Spawn("T4_MOB_UNDEAD_SOLDIER_VETERAN", new Vector2(3, 0));
        double Loses(string spell)
        {
            var before = mob.Health.At(world.GameNow);
            Run(me, spell, mob);
            return before - mob.Health.At(world.GameNow);
        }
        for (var i = 1; i <= 6; i++)
        {
            var lost = Loses("AUTOFIRE2_COUNT");
            Check(lost > 1 == (i == 6), $"shot {i}: {lost}, {List(mob)}");
        }
        for (var i = 1; i <= 3; i++)
        {
            Run(me, "FROST_BITE_EFFECT", mob);
            arena.Run(0.1);
            Check(SpellEffects.Stunned(mob, world.GameNow) == (i == 3), $"frostbite {i}: {List(mob)}");
        }
        Run(me, "MACE_CRYSTAL_FRAGMENT_STORM_AURA", me);
        arena.Run(0.3);
        Check(List(mob).Contains("MACE_CRYSTAL_FRAGMENT_STORM_AURA_EFFECT"), $"one charge: a storm of 6 m: {List(me)} / {List(mob)}");
        for (var i = 1; i <= 3; i++)
        {
            Run(me, "SEARING_FLAME_STACK", me);
            Check(me.Combat.Multi.Any(m => m.Value.Spell.Name == "FURIOUS_FLAME") == (i == 3), $"searing flame {i}: {List(me)}");
        }
    }

    private static void Frozen()
    {
        using var arena = new Arena(config: new ServerConfig { JoinByCharacterId = true, PvpMode = PvpMode.Official, PvpSpells = true },
            pvp: new ClusterPvp(PvpRule.PvpAllowed, PlayersAreLethal: false));
        var world = arena.World;
        arena.Setup = c => c.Flag = Pvp.Red;
        var (_, _, me) = arena.Join("Checker", new InventoryItem("T4_2H_ARCANESTAFF") { Passive = [] });
        var (_, _, foe) = arena.Join("Foe", new InventoryItem("T4_MAIN_SWORD") { Passive = [] });
        var mob = arena.Spawn("T4_MOB_UNDEAD_SOLDIER_VETERAN", new Vector2(8, 0));
        Run(me, "TIME_FREEZE_EFFECT", foe);
        Run(me, "TIME_FREEZE_EFFECT_MOBS", mob);
        Check(SpellEffects.Stunned(foe, world.GameNow) && SpellEffects.Invincible(foe, world.GameNow) && List(foe).Contains("TIME_FREEZE_IMMUNITY"), $"the player out of time: {List(foe)}");
        Check(SpellEffects.Stunned(mob, world.GameNow) && !SpellEffects.Invincible(mob, world.GameNow) && List(mob).Contains("TIME_FREEZE_IMMUNITY"), $"the mob: {List(mob)}");
        arena.Run(2.6);
        Check(!SpellEffects.Stunned(foe, world.GameNow) && !SpellEffects.Invincible(foe, world.GameNow), $"2.5 s later: {List(foe)}");
        Run(me, "TIME_FREEZE_EFFECT", foe);
        Check(!SpellEffects.Stunned(foe, world.GameNow), "not again for 14 s");
        Run(me, "FROZEN_CRYSTAL_ENEMY", foe);
        arena.Run(0.1);
        Check(SpellEffects.Stunned(foe, world.GameNow) && SpellEffects.Invincible(foe, world.GameNow), $"in the crystal: {List(foe)}");
    }

    private static void Rates()
    {
        using var arena = new Arena();
        var world = arena.World;
        arena.Setup = c =>
        {
            c.Equipment[1] = new InventoryItem("T4_OFF_HORN_KEEPER");
            c.Equipment[2] = new InventoryItem("T4_HEAD_LEATHER_SET3") { Active = ["SUMMONER_CD_REDUCTION"], Passive = [] };
            c.Equipment[3] = new InventoryItem("T4_ARMOR_LEATHER_SET1") { Passive = [] };
            c.Equipment[4] = null;
        };
        var (_, peer, me) = arena.Join("Checker", new InventoryItem("T4_MAIN_FIRESTAFF") { Passive = [] });
        // Recorded: a horn of item power 860.9 makes 0.9255533.
        var horn = 2 - Math.Pow(1 - (1 / (1 - 0.0096) - 1), Combat.ItemPower(me, me.Inventory.Equipment[1]!) / 100);
        Check(Near(1 / (2 - Math.Pow(1 - (1 / (1 - 0.0096) - 1), 8.609)), 0.9255533, 1e-6) && Near(SpellCasts.CooldownFactorOf(me), 1 / horn, 1e-5), $"the horn: {SpellCasts.CooldownFactorOf(me)}");
        void Factor(double expected, params string[] passives)
        {
            arena.Setup = c =>
            {
                (c.Equipment[1], c.Equipment[2], c.Equipment[3], c.Equipment[4]) = (null, new InventoryItem("T4_HEAD_LEATHER_SET1") { Passive = passives.Length > 1 ? [passives[1]] : [] }, null,
                    new InventoryItem("T4_SHOES_LEATHER_SET1") { Passive = [passives[0]] });
            };
            var (_, _, other) = arena.Join("With" + passives.Length, new InventoryItem("T4_MAIN_FIRESTAFF") { Passive = [] });
            Check(Near(SpellCasts.CooldownFactorOf(other), expected, 1e-6), $"{string.Join(" + ", passives)}: {SpellCasts.CooldownFactorOf(other)}");
        }
        Factor(0.975, "PASSIVE_CD_REDUCTION");
        Factor(0.9512196, "PASSIVE_CD_REDUCTION", "PASSIVE_CD_REDUCTION");

        // "Meditate, increasing your Cooldown Rate": 3 s, the running cooldowns go at 5 times their speed (1 / (1 - 0.8)) on top of the horn's.
        me.Combat.Cooldowns[T("FIREWALL").Id] = world.GameNow + SpellCasts.Seconds(60);
        Press(me, (byte)Array.IndexOf(Slots(me), (int)T("SUMMONER_CD_REDUCTION").Id), "SUMMONER_CD_REDUCTION", me);
        arena.Run(4);
        Check(me.Combat.Channel is null && Near(60 - Left(me, "FIREWALL"), 1.25 + 2.75 * (horn + 4) / horn, 0.3), $"4 s, 2.75 of them meditating, take {60 - Left(me, "FIREWALL"):0.0} s");

        // A torch: 1.16^(IP/100) of 0.0241 more swings.
        arena.Setup = c => (c.Equipment[1], c.Equipment[2], c.Equipment[3], c.Equipment[4]) = (new InventoryItem("T4_OFF_TORCH"), new InventoryItem("T4_HEAD_CLOTH_SET2") { Active = ["ICEBLOCK2"] }, null, null);
        var (_, _, torch) = arena.Join("Torch", new InventoryItem("T4_MAIN_DAGGER") { Passive = [] });
        var weapon = Combat.WeaponOf(torch);
        Check(Near(SpellCasts.SwingInterval(torch) / 1e7, 1 / (weapon.Speed * (1 + 0.0241 * Math.Pow(1.16, Combat.ItemPower(torch, torch.Inventory.Equipment[1]!) / 100)) * weapon.Step(0).Speed), 0.001), "a torch's swings");

        Press(torch, (byte)Array.IndexOf(Slots(torch), (int)T("ICEBLOCK2").Id), "ICEBLOCK2", torch);
        arena.Run(2);
        Check(torch.Combat.Channel is not null && SpellEffects.Stunned(torch, world.GameNow) && SpellEffects.Invincible(torch, world.GameNow), $"frozen: {List(torch)}");
        arena.Run(2.3);
        Check(torch.Combat.Channel is null && !SpellEffects.Stunned(torch, world.GameNow), $"thawed: {List(torch)}");
    }

    private static void Forms()
    {
        using var arena = new Arena(config: new ServerConfig { JoinByCharacterId = true, PvpMode = PvpMode.Official }, pvp: new ClusterPvp(PvpRule.PvpAllowed, PlayersAreLethal: false));
        var world = arena.World;
        arena.Setup = c => (c.Flag, c.Equipment[2], c.Equipment[3], c.Equipment[4]) = (Pvp.Red, null, new InventoryItem("T4_ARMOR_PLATE_SET1"), null);
        var (_, other, watcher) = arena.Join("Watcher", new InventoryItem("T4_MAIN_FIRESTAFF"));
        var (_, peer, me) = arena.Join("Panther", new InventoryItem("T4_2H_SHAPESHIFTER_SET1"));
        var mob = arena.Spawn("T4_MOB_UNDEAD_SOLDIER_VETERAN", new Vector2(3, 0));
        var staff = me.Inventory.Equipment[0]!;
        var ip = Combat.ItemPower(me, staff) / 100;
        var (health, defense, weapon) = (me.Health.Max, me.Defense, Combat.WeaponOf(me));
        me.Health.Set(health / 2, world.GameNow);
        me.Health.RegenPerSecond = 0;
        Check(AlbionLocal.Server.Systems.Shapes.Slots(me) is { Length: 21 } all && all[15] == T("PANTHER_CLAWS").Id && Press(me, 15, "PANTHER_CLAWS", mob).Why == CastRefusal.Transformed, "its claws are there, out of reach in human form");

        var (mark, seen) = (peer.Events.Count, other.Events.Count);
        Check(Press(me, 2, "SHAPESHIFT_PANTHER").Why == CastRefusal.None, "the shapeshift");
        arena.Run(0.2);
        foreach (var events in new[] { Since(peer, mark), Since(other, seen) })
            Check(events.SingleOrDefault(e => e.Code == EventCodes.Transformation).P is { } form && L(form, 0) == me.Id && L(form, 1) == 2 && Near(F(form, 2), ip * 100, 0.01) && form[3] is true, $"Transformation to it and to who sees it: {Show(events)}");
        Check(me.Health.Max == MathF.Round((float)(1100 * Math.Pow(1.06, ip))) && Near(me.Health.At(world.GameNow) / me.Health.Max, 0.5, 0.01) && me.Health.Max != health, $"health {me.Health.At(world.GameNow)} of {me.Health.Max}, was half of {health}");
        Check(Near(me.Defense.Armor, 87 * Math.Pow(1.03, ip), 0.01) && Near(me.Defense.MagicResistance, 76 * Math.Pow(1.03, ip), 0.01), $"{me.Defense}, not the plate's {defense}");
        Check(Combat.WeaponOf(me) is { Damage: 23, Speed: 2, Range: 2.5, Type: "melee", Progression.AttackDamage: 1.0918 }, $"{Combat.WeaponOf(me)}");
        Check(Passives.Of(me).Spells.Where(s => s.Source == staff).Select(s => s.Spell.Name).SequenceEqual(["PASSIVE_SHAPE_PANTHER"]), $"passives: {string.Join(", ", Passives.Of(me).Spells.Select(s => s.Spell.Name))}");
        Check(Press(me, 0, "SHAPE_W_POLYMORPH", mob).Why == CastRefusal.Transformed && Press(me, 15, "PANTHER_CLAWS", mob).Why == CastRefusal.None && Mounts.Check(me, me.Inventory.Equipment[7]?.Id ?? 0)!.StartsWith("transformed"), "the claws now, not the staff's spells, no mount");
        var (_, late, _) = arena.Join("Late", new InventoryItem("T4_MAIN_FIRESTAFF"));
        Check(Since(late, 0) is var got && got.FindIndex(e => e.Code == EventCodes.NewCharacter && L(e.P, 0) == me.Id) is >= 0 and var shown && got.FindIndex(e => e.Code == EventCodes.Transformation) > shown, "who comes later is told after NewCharacter");
        arena.Run(1);
        Check(mob.Health.At(world.GameNow) < mob.Health.Max, "the claws hit");

        mark = peer.Events.Count;
        arena.Run(12);
        Check(Since(peer, mark).SingleOrDefault(e => e.Code == EventCodes.TransformationEnd).P is { } end && L(end, 1) == 2, "12 s later TransformationEnd");
        Check(me.Health.Max == health && me.Defense == defense && Combat.WeaponOf(me) == weapon && Press(me, 15, "PANTHER_CLAWS", mob).Why == CastRefusal.Transformed, $"its own body again: {me.Health.Max} of {health}, {me.Defense}");

        mark = other.Events.Count;
        (health, weapon) = (watcher.Health.Max, Combat.WeaponOf(watcher));
        Run(me, "SHAPE_W_POLYMORPH_EFFECT_TRANSFORMATION", watcher);
        arena.Run(0.2);
        var toad = Client.Shapes!.Find("TOAD")!;
        Check(Since(other, mark).Single(e => e.Code == EventCodes.Transformation).P is { } p && L(p, 1) == toad.Id && p[4] is true && watcher.Health.Max == health && Combat.WeaponOf(watcher) == weapon
            && Press(watcher, 0, "FIRESTAFFBOLT2", me).Why == CastRefusal.Transformed, $"a plate wearer is a toad that casts nothing: {Show(Since(other, mark))}");
        arena.Run(2.6);
        Check(Since(other, mark).Count(e => e.Code == EventCodes.TransformationEnd) == 1 && watcher.Effects.Spells.Count == 0, $"for 2.5 s: {List(watcher)}");
    }

    private static void BearWindow()
    {
        using var arena = new Arena();
        var world = arena.World;
        var (_, peer, me) = arena.Join("Bear", new InventoryItem("T5_2H_SHAPESHIFTER_SET3"));
        Run(me, "SHAPESHIFT_BEAR", null);
        var ahead = At(me) + new Vector2(10, 0);
        Check(Press(me, 16, "BEAR_DASH_THROUGH", aim: ahead).Why == CastRefusal.NoCharges, "the bear's W takes 2 charges of ferocity");
        void Ferocity()
        {
            var stack = T("SHAPE_FEROCITY_STACK");
            for (var i = 0; i < 3; i++)
                lock (world.Sync) SpellEffects.Apply(world, me, stack, me.Id, 100, 100, world.GameNow, [.. stack.Effects.Select((node, k) => SpellEffects.Make(world, me, 100, 100, node, k, me, world.GameNow))]);
        }
        Ferocity();
        var went = Press(me, 16, "BEAR_DASH_THROUGH", aim: ahead).Why;
        Check(went == CastRefusal.None, $"with them it goes off ({went}, {List(me)})");
        arena.Run(0.4);
        Check(me.Combat.Multi.GetValueOrDefault((byte)16) is { Spell.Name: "BEAR_ROAR", Timeout: 7 } && Press(me, 16, "BEAR_DASH_THROUGH", aim: ahead).Why == CastRefusal.NotInSlot, "its slot is the roar's, not the dash's");
        arena.Run(8.5);
        Ferocity();
        Check(Press(me, 16, "BEAR_DASH_THROUGH", aim: ahead).Why == CastRefusal.Cooldown && !me.Combat.Multi.ContainsKey(16) && Near(Left(me, "BEAR_DASH_THROUGH"), 0.3 + 8 + 7 - 8.9),
              $"the window lapsed: 7 s from its end ({Left(me, "BEAR_DASH_THROUGH"):0.0} s left)");
        arena.Run(6.5);
        Check(Press(me, 16, "BEAR_DASH_THROUGH", aim: ahead).Why == CastRefusal.None, "the W again");
        arena.Run(0.4);
        Check(Press(me, 16, "BEAR_ROAR").Why == CastRefusal.None, "the roar");
        arena.Run(0.7);
        Ferocity();
        Check(!me.Combat.Multi.ContainsKey(16) && Near(Left(me, "BEAR_DASH_THROUGH"), 18, 0.4) && Press(me, 16, "BEAR_DASH_THROUGH", aim: ahead).Why == CastRefusal.Cooldown,
              $"the dash waits as long as the roar ({Left(me, "BEAR_DASH_THROUGH"):0.0} s)");

        var mark = peer.Events.Count;
        lock (world.Sync) Knockdown.Start(me, me.Id, "@self", world.GameNow);
        Check(me.Effects.Find(T("SHAPESHIFT_BEAR").Id, me.Id) is null && Since(peer, mark).Any(e => e.Code == EventCodes.TransformationEnd && L(e.P, 1) == 4), $"knocked down: TransformationEnd 4 (got {Show(Since(peer, mark))})");
    }

    private static void Order()
    {
        using var arena = new Arena();
        var world = arena.World;
        var (_, _, me) = arena.Join("Order", new InventoryItem("T4_MAIN_SWORD"));
        Mob Dummy(float x)
        {
            var mob = arena.Spawn("T4_MOB_UNDEAD_SOLDIER_VETERAN", new Vector2(x, 0));
            lock (world.Sync) mob.Health.Max = 100000;
            mob.Health.Set(100000, world.GameNow);
            return mob;
        }
        double Lost(Mob mob, Action hit)
        {
            mob.Health.Set(100000, world.GameNow);
            hit();
            return 100000 - mob.Health.At(world.GameNow);
        }
        var (a, b) = (Dummy(2), Dummy(3));

        // Three charges strike once, for three, and go.
        for (var i = 0; i < 3; i++) Run(me, "SUNDERARMOR2", a);
        Check(Stacks(a, "SUNDERARMOR2") == 3, "three charges");
        var slash = Lost(a, () => Run(me, "BACK_SLASH_CONDITION", a));
        Check(Stacks(a, "SUNDERARMOR2") == 0 && Near(slash / Lost(a, () => Run(me, "BACK_SLASH_EFFECT3", a)), 1, 0.35), $"a slash for three charges: {slash:0}");
        foreach (var (charges, by) in new[] { (0, 85), (1, 145), (2, 204), (3, 0) })
        {
            lock (world.Sync) SpellEffects.Remove(world, me, s => s.Spell.Name == "HEROIC_STACK");
            for (var i = 0; i < charges; i++) Run(me, "HEROIC_STACK", null);
            Run(me, "CLAYMORECHARGE_MARK", b);
            var lost = Lost(b, () => Run(me, "CLAYMORECHARGE_CONDITION", b));
            var one = Lost(b, () => Run(me, "CLAYMORECHARGE_EFFECT" + charges, b));
            Check(Near(lost, one, one * 0.02) && Stacks(me, "HEROIC_STACK") == 0, $"a charge for {charges} ({by}): {lost:0} = {one:0}, {Stacks(me, "HEROIC_STACK")} left");
        }

        // The mark goes on the enemy too, though the caster's came first.
        Run(me, "PUNCHCOMBO_EFFECT", a);
        Check(Stacks(me, "PUNCHCOMBO_HITCHECK") == 1 && Stacks(a, "PUNCHCOMBO_HITCHECK") == 1, "both marked");
        // The third of three bleeds at once finds three.
        Run(me, "RENDINGSWING_DOT3", a);
        Check(Stacks(b, "AXE_BLEED") == 3 && Stacks(b, "AXE_BLEED_DEBUFF") == 1, $"bleeding: {List(b)}");
        // One step of the rotation.
        foreach (var next in new[] { "FIRE", "LIGHTNING", "ICE", "FIRE" })
        {
            Run(me, "WILD_MAGIC_ROTATION", null);
            Check(me.Effects.Spells.Where(s => s.Spell.Name.StartsWith("WILD_MAGIC_ROTATION_", StringComparison.Ordinal)).Select(s => s.Spell.Name).SequenceEqual(["WILD_MAGIC_ROTATION_" + next]), $"{next}: {List(me)}");
        }
        // Every third hit burns the ground.
        foreach (var left in new[] { 1, 2, 0, 1 })
        {
            Run(me, "ATTACK_SHAPE_IMP_HIT", a);
            Check(Stacks(me, "ATTACK_SHAPE_IMP_STACK") == left, $"{left} hits: {List(me)}");
        }
        // A healer's sickness grows from the first heal of itself.
        for (var i = 1; i <= 3; i++) Run(me, "GENEROUSHEAL", me);
        Check(Stacks(me, "HOLY_HEALINGSICKNESS_STACK") == 6, $"sick: {List(me)}");
    }

    private static void Rebirth()
    {
        using var arena = new Arena();
        var world = arena.World;
        var (_, _, imp) = arena.Join("Imp", new InventoryItem("T4_2H_SHAPESHIFTER_HELL"));
        var (_, peer, wolf) = arena.Join("Wolf", new InventoryItem("T4_2H_SHAPESHIFTER_MORGANA"));
        var mob = arena.Spawn("T4_MOB_UNDEAD_SOLDIER_VETERAN", new Vector2(4, 0));
        arena.Run(0.2);
        for (var i = 0; i < 3; i++) Run(imp, "SHAPE_FEROCITY_STACK", null);
        Check(Press(imp, 2, "SHAPESHIFT_IMP").Why == CastRefusal.None, "an imp");
        arena.Run(0.4);
        lock (world.Sync) Combat.DamagePlayer(mob, imp, 100000, EffectType.Physical, HitOrigin.Direct, -1, world.GameNow);
        arena.Run(0.2);
        Check(imp.Combat.Down is null && SpellEffects.Invincible(imp, world.GameNow) && imp.Effects.Has("stun", world.GameNow) && !imp.Effects.Has("transformation", world.GameNow)
              && Near(Left(imp, "SHAPESHIFT_IMP"), 60, 1), $"not dead: {List(imp)}, {Left(imp, "SHAPESHIFT_IMP"):0.0} s left");
        arena.Run(4);
        Check(Near(imp.Health.At(world.GameNow) / imp.Health.Max, 0.18, 0.02) && !imp.Effects.Has("stun", world.GameNow), $"healed 6 x 3 %: {imp.Health.At(world.GameNow):0} of {imp.Health.Max:0}");

        lock (world.Sync) mob.Health.Max = 100000;
        mob.Health.Set(100000, world.GameNow);
        Check(Press(wolf, 2, "SHAPESHIFT_WEREWOLF").Why == CastRefusal.None, "a werewolf");
        arena.Run(0.2);
        Run(wolf, "SHAPE_FEROCITY_STACK", null);
        wolf.Teleport(At(mob) + new Vector2(-4, 0), 90, DateTime.UtcNow);
        var mark = peer.Events.Count;
        Check(Press(wolf, 15, "WEREWOLF_TEAR_APART", aim: At(mob)).Why == CastRefusal.None, "torn apart");
        arena.Run(0.5);
        var dry = wolf.Effects.Sum("movespeedbonus", world.GameNow);
        wolf.Teleport(At(mob) + new Vector2(2, 0), 90, DateTime.UtcNow);
        arena.Run(0.3);
        Check(Near(wolf.Effects.Sum("movespeedbonus", world.GameNow) - dry, 0.4, 0.05), $"the pool behind it: {List(wolf)} {Show(Since(peer, mark).Where(e => e.Code == EventCodes.NewSpellEffectArea))}");
    }

    private static void Asked()
    {
        using var arena = new Arena();
        var world = arena.World;
        var (_, peer, me) = arena.Join("Asker", new InventoryItem("T4_2H_DUALSICKLE_UNDEAD") { Active = ["SUNDERARMOR2", null, "GHOSTSTRIKE"] });
        var (_, _, friend) = arena.Join("Friend", new InventoryItem("T4_2H_HOLYSTAFF"));
        var mob = arena.Spawn("T4_MOB_UNDEAD_SOLDIER_VETERAN", new Vector2(3, 0));
        arena.Run(0.2);

        Run(me, "QS_WHIRLWIND2", null); // cast on itself: the conditions ask for each one it reaches
        Check(mob.Effects.Sum("attackspeedbonus", world.GameNow) < -0.4 && !mob.Effects.Has("cannotattack", world.GameNow), $"a mob's swings slowed, not its weapon taken: {List(mob)}");

        var mark = peer.Events.Count;
        lock (world.Sync)
            SpellCasts.Execute(new SpellCasts.SpellContext(me, me.Map!, T("ICESHARD"), 1, 100, null, At(mob), world.GameNow), T("ICESHARD"));
        var shard = -F(Since(peer, mark).Single(e => e.Code == EventCodes.HealthUpdate && L(e.P, 0) == mob.Id).P, 2);
        var worn = SpellEffects.DealtFactor(me, spell: true, EffectType.Magic, vsPlayer: false, world.GameNow);
        Check(Near(shard, 90 * worn * Combat.ResistanceOf(mob, EffectType.Magic), 2), $"the mob's 90, not the player's 130: {shard}");

        Check(Press(me, 2, "GHOSTSTRIKE", mob).Why == CastRefusal.None && Left(me, "GHOSTSTRIKE") > 15, $"no charges: {Left(me, "GHOSTSTRIKE"):0.0} s left");
        arena.Run(1);
        me.Combat.Cooldowns.Clear();
        for (var i = 0; i < 3; i++) Run(me, "SUNDERARMOR2", mob);
        Check(Press(me, 2, "GHOSTSTRIKE", mob).Why == CastRefusal.None, "again");
        arena.Run(0.3);
        Check(Left(me, "GHOSTSTRIKE") <= 0 && Stacks(mob, "SUNDERARMOR2") == 0, $"three charges: {Left(me, "GHOSTSTRIKE"):0.0} s left, {Stacks(mob, "SUNDERARMOR2")} charges");

        for (var i = 0; i < 2; i++) Run(me, "REJUVENATION_STACK", friend);
        Run(me, "REJUVENATING_BREEZE", friend);
        Check(Stacks(me, "REJUVENATION_STACK") == 2, $"as many as its target has: {List(me)} / {List(friend)}");
    }

    private static void Follow()
    {
        using var arena = new Arena();
        var world = arena.World;
        var (_, peer, me) = arena.Join("Imp", new InventoryItem("T4_2H_SHAPESHIFTER_HELL"));
        var mob = arena.Spawn("T4_MOB_UNDEAD_SOLDIER_VETERAN", new Vector2(3, 0));
        var behind = arena.Spawn("T4_MOB_UNDEAD_SOLDIER_VETERAN", new Vector2(5, 0));
        arena.Run(0.2);
        double Hits(int mark, IUnit unit, string spell) => Since(peer, mark).Count(e => e.Code == EventCodes.HealthUpdate && L(e.P, 0) == unit.Id && L(e.P, 7) == T(spell).Id);

        var mark = peer.Events.Count;
        Run(me, "SHAPE_Q_CAST", mob);
        arena.Run(1);
        Check(Hits(mark, mob, "SHAPE_Q_CAST") == 1 && Hits(mark, mob, "SHAPE_Q_CAST_AREA") == 0 && Hits(mark, behind, "SHAPE_Q_CAST_AREA") == 1, $"the shot on one, its cone on the other: {Show(Since(peer, mark))}");

        mark = peer.Events.Count;
        lock (world.Sync)
        {
            mob.Health.Max = 100000;
            mob.Health.Set(50000, world.GameNow);
        }
        Run(me, "PANTHER_CLAWS_MAX_DAMAGE", mob);
        arena.Run(0.6);
        var claws = -F(Since(peer, mark).Single(e => e.Code == EventCodes.HealthUpdate && L(e.P, 7) == T("PANTHER_CLAWS_MAX_DAMAGE").Id).P, 2);
        var most = 150 * 0.5 * Combat.ResistanceOf(mob, EffectType.Physical);
        Check(Near(claws, most, 1), $"40 % of 50000, at most 150 × 0.5 at ability power 100 past its armour: {claws}, {most}");

        me.Combat.Cooldowns.Clear(); // PANTHER_CLAWS_COOLDOWN_PENALTY
        Check(Press(me, 2, "SHAPESHIFT_IMP").Why == CastRefusal.None, "an imp");
        arena.Run(0.2);
        for (var i = 0; i < 3; i++) Run(me, "SHAPE_FEROCITY_STACK", null);
        var (from, way) = (At(me), At(me) + new Vector2(0, 15));
        Check(Press(me, 15, "FLAME_ORB", aim: way).Why == CastRefusal.None, "the orb");
        arena.Run(1.2);
        Check(Press(me, 15, "FLAME_ORB_TELEPORT_EFFECT").Why == CastRefusal.None, "its recast");
        arena.Run(0.2);
        Check(Vector2.Distance(from, At(me)) is > 6 and < 11, $"to the orb: {Vector2.Distance(from, At(me)):0.0} m, {Show(Since(peer, mark).Where(e => e.Code is EventCodes.Teleport or EventCodes.CastHit or EventCodes.StoredTargetsUpdate or EventCodes.CastSpell))}");

        arena.Setup = null;
        var (_, frostPeer, frost) = arena.Join("Frost", new InventoryItem("T4_MAIN_FROSTSTAFF") { Active = [null, "ICE_SCULPTURE"] });
        frost.Teleport(At(mob) + new Vector2(10, 0), 0, DateTime.UtcNow);
        Check(Press(frost, 1, "ICE_SCULPTURE", aim: At(mob)).Why == CastRefusal.None, "the sculpture");
        arena.Run(1);
        mark = frostPeer.Events.Count;
        var far = Press(frost, 1, "ICE_SCULPTURE_EXPLODE").Why;
        arena.Run(0.3);
        Check(far == CastRefusal.None && Since(frostPeer, mark).Any(e => e.Code == EventCodes.HealthUpdate && L(e.P, 0) == mob.Id && L(e.P, 7) == T("ICE_SCULPTURE_EXPLODE_EFFECT").Id), $"from 10 m away: {far}");
    }

    private static void Stacking()
    {
        using var arena = new Arena();
        var world = arena.World;
        var casters = Enumerable.Range(0, 4).Select(i => arena.Join($"Curser{i}", new InventoryItem("T4_MAIN_CURSEDSTAFF")).Item3).ToList();
        var mob = arena.Spawn("T4_MOB_UNDEAD_SOLDIER_VETERAN", new Vector2(6, 0));
        foreach (var me in casters.Take(3))
            for (var i = 0; i < 5; i++) Run(me, "CURSEDOT_EFFECT", mob);
        (long Caster, byte Stacks)[] Curses() => [.. mob.Effects.Spells.Where(s => s.Spell.Name == "CURSEDOT_EFFECT").Select(s => (s.Caster, s.Stacks))];
        Check(Curses().SequenceEqual(casters.Take(3).Select(c => (c.Id, (byte)4))), $"maxcharges 4, maxstack 3 (got {string.Join(", ", Curses())})");
        arena.Run(0.2);
        Run(casters[3], "CURSEDOT_EFFECT", mob);
        Check(Curses().Length == 3 && !Curses().Any(c => c.Caster == casters[0].Id) && Curses().Contains((casters[3].Id, (byte)1)), $"the fourth takes the place of the oldest (got {string.Join(", ", Curses())})");

        var victim = casters[0];
        var other = arena.Spawn("T4_MOB_UNDEAD_SOLDIER_VETERAN", new Vector2(-6, 0));
        void Decay(Mob by)
        {
            lock (world.Sync) MobCasts.Execute(new MobCasts.MobHit(by, victim.Map!, T("MOB_UNDEAD_DECAY"), 0, 100, victim, At(victim), world.GameNow), T("MOB_UNDEAD_DECAY"));
            arena.Run(0.2);
        }
        Decay(mob);
        Decay(other);
        Decay(other);
        var decay = victim.Effects.Spells.Where(s => s.Spell.Name == "MOB_UNDEAD_DECAY").ToList();
        Check(decay is [{ Stacks: 3 } held] && held.Caster == other.Id, $"one entry, the second mob's, 3 charges (got {string.Join(", ", decay)})");

        Run(casters[1], "GENEROUSHEAL_BUFF", casters[1]);
        Run(casters[2], "GENEROUSHEAL_BUFF", casters[1]);
        var kept = casters[1].Effects.Spells.Where(s => s.Spell.Name == "GENEROUSHEAL_BUFF").ToList();
        Check(kept is [{ Stacks: 1 } first] && first.Caster == casters[1].Id, $"GENEROUSHEAL_BUFF (replacenever) stays the first caster's (got {string.Join(", ", kept)})");
    }
}
