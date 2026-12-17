using System.Numerics;
using System.Xml.Linq;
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
/// StageD effects batch 3 (analysis/work/stageD/effects/SPEC.md §7) and the rest of the effect kinds that act in a fight: chainspell, the
/// area removals of an owner and around a target, the shapeshifter forms and their end, setcooldowns, cancelmultispell, CLEANSE's
/// setcrowdcontroldiminishingreturns with IfTargetCCEffect, gainenergyondamage, the mob strength buffs, notinterruptible, cannotaggro,
/// removefromthreatlist and weightbonusovertime. Light: the rules with the spells.xml numbers.
/// </summary>
public static class EffectsBatch3Test
{
    public static IEnumerable<(string, Action)> All =>
    [
        ("effects batch 3: ARCANE_CHAIN_MISSILE's chain marks 3 mobs 0.25 s apart (unique, 7 m); removespelleffectareasoftarget / affectingtarget take a FIREWALL off", ChainsAndAreas),
        ("equipment carrier auras: ARCANE_METEOR_EFFECT follows an enemy carrier while preserving the original caster", MeteorCarrierAura),
        ("equipment carrier auras: DYNAMIC_CURSE_PLATE follows an enemy carrier while preserving the original caster", DynamicCursePlateCarrier),
        ("equipment lifesteal cap: DUALAXE_CRAWLER_LIFESTEAL is limited to 25% maximum health per one-second update interval", LifestealCap),
        ("equipment follow-ups: KNUCKLE_COUNTER stores its attacker, ends the channel, and unlocks the W2 dash", KnuckleCounter),
        ("equipment motion: TRIPLE_KICK keeps its aimed point for all three hits and moves the caster with a drag", TripleKick),
        ("equipment motion: BACKHAND_KNOCKBACK runs its collision spell when terrain stops the victim", BackhandCollision),
        ("effects batch 3: ARMORCHAIN pulls the enemy carrying its dummy to enddistance 2 two seconds after the hit", ArmorChainPull),
        ("day 6 effects: awardpremiumdays persists its end and marker effects gate targetability", PremiumAndMarkers),
        ("day 5: SOUL_LINK connects two targets and copies damage and healing by the client's pair rules", SoulLink),
        ("SOUL_LINK rework: without a link a hit's link check makes no effect list; a self-link's share never defeats its own caster", SoulLinkGateAndCredit),
        ("effects batch 3: SHAPESHIFT_PANTHER listed 12 s, SHAPESHIFT_HUMAN ends it; setcooldowns 15 s; cancelmultispell (457 at now); CLEANSE sets the stun DR to 0.3", FormsSlotsCleanse),
        ("effects: shapeshift forms send 547/548, late observers catch up, and CharacterSpellSlots 15-20 resolve", ShapeshiftTransformations),
        ("equipment fixes: bear W opens W2, refuses the holder, expires to its timeout cooldown, and carries W2 cooldown back", BearMultiCooldown),
        ("effects batch 3: ENERGYSHIELD2 +16 energy per hit, MOB_OPENWORLD_BUFF_Q4 × 1.15 damage and health, notinterruptible, cannotaggro, removefromthreatlist, the timed fiber weight", UnitStates),
        ("spells-bosses: AXETHROW_EFFECT -160 -> -220 with 2 AXE_BLEED (IfCharge), IfTargetHealthPercentage, IfChannelTick modulo, IfTargetMobCategory/Tier, a gathering tome, a fame buff", ConditionsAndTomes),
        ("spells2: AFTER_IMAGE stores its area's centre (tag IMAGE); AFTER_IMAGE_RETURN (storedtarget) is cast there, teleports back and removes it", StoredTargets),
        ("equipment fixes: ENIGMA_BLADE's successful direct hit unlocks and casts its mainhand2 blink; a miss unlocks nothing", EnigmaBlinkUnlock),
        ("equipment fixes: BLOODTHIRSTYBLADE heals from actual player and mob health loss, victim update first", BloodthirstyBladeSteal),
        ("equipment fixes: DYNAMIC_CURSE_LEATHER steals each DoT tick's actual mitigated health loss", DynamicCurseLeatherSteal),
        ("equipment fixes: PUNCHCOMBO_EFFECT bypasses target armour", PunchComboIgnoresArmor),
        ("equipment fixes: SACRIFICE_HEAL pays unscaled true self damage before healing its ally", SacrificeHeal),
    ];

    private static void DynamicCurseLeatherSteal()
    {
        var config = new ServerConfig { JoinByCharacterId = true, PvpMode = PvpMode.Official };
        using var arena = new Arena(config: config, pvp: new ClusterPvp(PvpRule.PvpAllowed, PlayersAreLethal: false));
        var world = arena.World;
        arena.Setup = c => c.Flag = Pvp.Red;
        var (_, _, me) = arena.Join("CurseStealer", new InventoryItem("T4_MAIN_SWORD"));
        arena.Setup = c =>
        {
            c.Flag = Pvp.Red;
            c.Equipment[3] = new InventoryItem("T4_ARMOR_LEATHER_SET1");
        };
        var (_, victimPeer, victim) = arena.Join("CurseTarget", new InventoryItem("T4_MAIN_SWORD"));
        arena.Setup = null;
        var map = world.Maps.Find("0204")!;
        var curse = T("DYNAMIC_CURSE");
        var leather = T("DYNAMIC_CURSE_LEATHER_EFFECT");

        lock (world.Sync)
        {
            me.Health.Set(me.Health.Max * 0.2f, world.GameNow);
            victim.Health.Set(victim.Health.Max * 0.8f, world.GameNow);
        }
        var mark = victimPeer.Events.Count;
        lock (world.Sync)
            SpellCasts.Execute(new SpellCasts.SpellContext(me, map, curse, 3, 100, victim, victim.PositionAt(DateTime.UtcNow), world.GameNow), curse);
        arena.Run(0.25);
        var leatherActive = victim.Effects.Find(leather.Id, me.Id) is not null;
        arena.Run(1.9);
        var events = Since(victimPeer, mark);
        var dotLoss = -events.Where(e => e.Code == EventCodes.HealthUpdate && L(e.P, 0) == victim.Id
            && L(e.P, 6) == me.Id && L(e.P, 7) == leather.Id && F(e.P, 2) < 0).Sum(e => (double)F(e.P, 2));
        var updates = events.Where(e => e.Code == EventCodes.HealthUpdate && L(e.P, 6) == me.Id && L(e.P, 7) == leather.Id).ToList();
        var pairs = new List<(double Loss, double Heal)>();
        for (var i = 0; i + 1 < updates.Count; i++)
            if (F(updates[i].P, 2) < 0 && L(updates[i + 1].P, 0) == me.Id && F(updates[i + 1].P, 2) > 0)
                pairs.Add((-(double)F(updates[i].P, 2), (double)F(updates[i + 1].P, 2)));
        Check(leatherActive && dotLoss > 0 && pairs.Count >= 4 && pairs.All(p => Math.Abs(p.Loss - p.Heal) <= 0.01),
            $"DYNAMIC_CURSE_LEATHER steals each tick's mitigated loss ({dotLoss:0.#} total; "
            + $"{Show(events.Where(e => e.Code == EventCodes.HealthUpdate && L(e.P, 7) == leather.Id))})");
    }

    private static void BloodthirstyBladeSteal()
    {
        var config = new ServerConfig { JoinByCharacterId = true, PvpMode = PvpMode.Official };
        using var arena = new Arena(config: config, pvp: new ClusterPvp(PvpRule.PvpAllowed, PlayersAreLethal: false));
        var world = arena.World;
        arena.Setup = c => c.Flag = Pvp.Red;
        var (_, _, me) = arena.Join("Stealer", new InventoryItem("T4_MAIN_SWORD"));
        arena.Setup = null;
        var (_, victimPeer, victim) = arena.Join("BloodTarget", new InventoryItem("T4_MAIN_SWORD"));
        var map = world.Maps.Find("0204")!;
        var blood = T("BLOODTHIRSTYBLADE_EFFECT");

        lock (world.Sync)
        {
            me.Health.Set(me.Health.Max * 0.2f, world.GameNow);
            victim.Health.Set(victim.Health.Max * 0.8f, world.GameNow);
        }
        var casterBefore = me.Health.At(world.GameNow);
        var victimBefore = victim.Health.At(world.GameNow);
        var mark = victimPeer.Events.Count;
        lock (world.Sync)
            SpellCasts.Execute(new SpellCasts.SpellContext(me, map, blood, 1, 100, victim, victim.PositionAt(DateTime.UtcNow), world.GameNow), blood);
        var events = Since(victimPeer, mark);
        var victimHit = events.FindIndex(e => e.Code == EventCodes.HealthUpdate && L(e.P, 0) == victim.Id && F(e.P, 2) < 0);
        var casterHeal = events.FindIndex(e => e.Code == EventCodes.HealthUpdate && L(e.P, 0) == me.Id && F(e.P, 2) > 0);
        var victimLost = victimBefore - victim.Health.At(world.GameNow);
        var casterGained = me.Health.At(world.GameNow) - casterBefore;
        Check(victimLost > 0 && Math.Abs(casterGained - victimLost) <= 1 && victimHit >= 0 && casterHeal > victimHit,
            $"BLOODTHIRSTYBLADE on a player steals the actual PvP loss ({victimLost:0.#} -> {casterGained:0.#}), victim HealthUpdate first");

        var ghoul = arena.Spawn("T4_MOB_ROAMING_UNDEAD_GHOUL", new Vector2(5, 0));
        lock (world.Sync) me.Health.Set(me.Health.Max * 0.2f, world.GameNow);
        casterBefore = me.Health.At(world.GameNow);
        var mobBefore = ghoul.Health.At(world.GameNow);
        lock (world.Sync)
            SpellCasts.Execute(new SpellCasts.SpellContext(me, map, blood, 2, 100, ghoul, ghoul.Position, world.GameNow), blood);
        var mobLost = mobBefore - ghoul.Health.At(world.GameNow);
        casterGained = me.Health.At(world.GameNow) - casterBefore;
        Check(mobLost > 0 && Math.Abs(casterGained - mobLost) <= 1,
            $"BLOODTHIRSTYBLADE on a mob steals its resisted health loss ({mobLost:0.#} -> {casterGained:0.#})");
    }

    private static void SacrificeHeal()
    {
        using var arena = new Arena();
        var world = arena.World;
        var (_, peer, me) = arena.Join("Sacrifice", new InventoryItem("T4_MAIN_SWORD"));
        var (_, _, ally) = arena.Join("SacrificeAlly", new InventoryItem("T4_MAIN_SWORD"));
        var map = world.Maps.Find("0204")!;
        var bonus = SpellTemplate.From(T("TEST_REFLECTACTIVE1").Id, "TEST_MAGIC_DAMAGE_BONUS", "activespell",
            new XElement("activespell", new XAttribute("target", "self"),
                new XElement("buffovertime", new XAttribute("target", "self"), new XAttribute("type", "magicspelldamagebonus"),
                    new XAttribute("value", "1"), new XAttribute("time", "60"))));
        lock (world.Sync)
            SpellCasts.Execute(new SpellCasts.SpellContext(me, map, bonus, 1, 100, null,
                SpellMovement.PositionOf(me, world.GameNow), world.GameNow), bonus);

        lock (world.Sync) ally.Health.Set(ally.Health.Max * 0.2f, world.GameNow);
        var sacrifice = T("SACRIFICE_HEAL");
        var casterBefore = me.Health.At(world.GameNow);
        var allyBefore = ally.Health.At(world.GameNow);
        var mark = peer.Events.Count;
        lock (world.Sync)
            SpellCasts.Execute(new SpellCasts.SpellContext(me, map, sacrifice, 1, 100, ally,
                ally.PositionAt(DateTime.UtcNow), world.GameNow), sacrifice);
        var events = Since(peer, mark);
        var casterHit = events.FindIndex(e => e.Code == EventCodes.HealthUpdate && L(e.P, 0) == me.Id);
        var allyHit = events.FindIndex(e => e.Code == EventCodes.HealthUpdate && L(e.P, 0) == ally.Id);
        var casterLoss = casterBefore - me.Health.At(world.GameNow);
        var allyGain = ally.Health.At(world.GameNow) - allyBefore;
        Check(Combat.Rounded(me.Health.Max * 0.15f) is var expectedLoss && Math.Abs(casterLoss - expectedLoss) <= 2
              && allyGain > 0 && casterHit >= 0 && allyHit > casterHit,
            $"SACRIFICE_HEAL pays {casterLoss:0.#} self damage (want {expectedLoss:0.#}) and heals the ally "
            + $"{allyGain:0.#} afterward");

        // A cost above the health left downs the caster as a mob's hit would (the official "downing yourself"): a PvE knockdown
        // with itself as the causer, never a death by its own hand (which would be paid to it as a kill).
        mark = peer.Events.Count;
        lock (world.Sync)
        {
            me.Health.Set(me.Health.Max * 0.05f, world.GameNow);
            SpellCasts.Execute(new SpellCasts.SpellContext(me, map, sacrifice, 2, 100, ally,
                ally.PositionAt(DateTime.UtcNow), world.GameNow), sacrifice);
        }
        var died = Since(peer, mark).Count(e => e.Code == EventCodes.Died);
        Check(me.Combat.Down is { Kind: KnockdownKind.Pve } down && down.Killer == me.Id && died == 0,
            $"SACRIFICE_HEAL at 5 % health knocks its caster down as a mob would, itself the causer, no death "
            + $"(down {me.Combat.Down?.Kind.ToString() ?? "no"} by {me.Combat.Down?.Killer.ToString() ?? "-"}, me {me.Id}, {died} Died)");
    }

    private static void PunchComboIgnoresArmor()
    {
        using var arena = new Arena();
        var world = arena.World;
        var (_, _, me) = arena.Join("Puncher", new InventoryItem("T4_MAIN_SWORD"));
        var map = world.Maps.Find("0204")!;
        var ghoul = arena.Spawn("T4_MOB_ROAMING_UNDEAD_GHOUL", new Vector2(4, 0));
        var punch = T("PUNCHCOMBO_EFFECT");
        var armor = Combat.ResistanceOf(ghoul, EffectType.Physical);
        var health = ghoul.Health.At(world.GameNow);
        lock (world.Sync) SpellCasts.Execute(Ctx(me, map, punch, ghoul, world), punch);
        var lost = health - ghoul.Health.At(world.GameNow);
        Check(armor < 0.99 && Math.Abs(lost - 150) <= 1,
            $"PUNCHCOMBO_EFFECT's ignorearmor damage is 150 on a {armor:0.###} resistance target (got {lost:0.#})");
    }

    private static void EnigmaBlinkUnlock()
    {
        using (var arena = new Arena())
        {
            var world = arena.World;
            var (_, peer, me) = arena.Join("Enigma", new InventoryItem("T4_MAIN_SWORD"));
            var map = world.Maps.Find("0204")!;
            var blade = T("ENIGMA_BLADE");
            var blink = T("ENIGMA_BLADE_BLINK");
            var unlock = T("ENIGMA_BLADE_BLINK_UNLOCK");
            var ghoul = arena.Spawn("T4_MOB_ROAMING_UNDEAD_GHOUL", new Vector2(5, 0));
            var aim = arena.Stand + new Vector2(8, 0);
            var health = ghoul.Health.At(world.GameNow);
            var mark = peer.Events.Count;
            lock (world.Sync)
                SpellCasts.Execute(new SpellCasts.SpellContext(me, map, blade, 1, 100, null, aim, world.GameNow), blade);
            var events = Since(peer, mark);
            var multi = me.Combat.Multi.Values.SingleOrDefault(m => m.Spell == blink && m.Holder == unlock);
            Check(multi is not null && ghoul.Health.At(world.GameNow) < health
                  && events.Any(e => e.Code == EventCodes.ReplaceSpellSlotWithMultiSpell && L(e.P, 0) == unlock.Id),
                $"ENIGMA_BLADE_EFFECT's direct hit runs its onSuccessfullHit event and replaces mainhand2 with ENIGMA_BLADE_BLINK "
                + $"(multi {multi?.Spell.Name ?? "none"}, hp {health:0.#} -> {ghoul.Health.At(world.GameNow):0.#}, "
                + $"{Show(events.Where(e => e.Code == EventCodes.ReplaceSpellSlotWithMultiSpell))})");

            PendingCast? second;
            CastRefusal why;
            lock (world.Sync)
                (second, why) = SpellCasts.Check(me, new int[14], 1, blink.Id, 0,
                    me.PositionAt(DateTime.UtcNow) + new Vector2(5, 0), 2, world.GameNow);
            if (second is null) throw new Exception($"the unlocked ENIGMA_BLADE_BLINK was refused: {why}");
            var start = me.PositionAt(DateTime.UtcNow);
            lock (world.Sync) SpellCasts.Start(me, second);
            arena.Run(0.1);
            Check(Vector2.Distance(me.PositionAt(DateTime.UtcNow), start) > 4 && !me.Combat.Multi.ContainsKey(1),
                "casting ENIGMA_BLADE_BLINK teleports the caster and closes its one-cast multispell window");
        }

        using (var arena = new Arena())
        {
            var world = arena.World;
            var (_, peer, me) = arena.Join("EnigmaMiss", new InventoryItem("T4_MAIN_SWORD"));
            var map = world.Maps.Find("0204")!;
            var blade = T("ENIGMA_BLADE");
            var mark = peer.Events.Count;
            lock (world.Sync)
                SpellCasts.Execute(new SpellCasts.SpellContext(me, map, blade, 1, 100, null, arena.Stand + new Vector2(8, 0), world.GameNow), blade);
            Check(me.Combat.Multi.Count == 0
                  && !Since(peer, mark).Any(e => e.Code == EventCodes.ReplaceSpellSlotWithMultiSpell),
                "an ENIGMA_BLADE area that hits no unit does not unlock the second segment");
        }
    }

    private static void StoredTargets()
    {
        using var arena = new Arena();
        var world = arena.World;
        var (_, _, me) = arena.Join("Imager", new InventoryItem("T4_MAIN_SWORD"));
        var map = world.Maps.Find("0204")!;
        var image = T("AFTER_IMAGE");
        var back = T("AFTER_IMAGE_RETURN");
        var home = me.PositionAt(DateTime.UtcNow);
        lock (world.Sync) SpellCasts.Execute(new SpellCasts.SpellContext(me, map, image, 1, 100, null, home + new Vector2(5, 0), world.GameNow), image);
        var stored = me.Combat.Stored.SingleOrDefault();
        Check(stored is { Tag: "IMAGE", Unit: null } && Vector2.Distance(stored.Point, home) < 0.1f && back.StoredTargetTag == "IMAGE",
              $"storetargets ground/spelleffectarea: the image's centre where it was cast, tag IMAGE (got {stored})");
        arena.Run(0.5); // its own dash, 5 m towards the aim
        var away = Vector2.Distance(me.PositionAt(DateTime.UtcNow), home);
        (PendingCast? Cast, CastRefusal Why) check;
        lock (world.Sync)
        {
            me.Combat.Multi[5] = new MultiSlot(back, image, world.GameNow + SpellCasts.Seconds(6), true);
            check = SpellCasts.Check(me, new int[14], 5, back.Id, 0, default, 2, world.GameNow);
            if (check.Cast is { } cast) SpellCasts.Start(me, cast);
        }
        arena.Run(0.5);
        Check(check is { Why: CastRefusal.None, Cast.Aim: var aim } && Vector2.Distance(aim, home) < 0.1f && Vector2.Distance(me.PositionAt(DateTime.UtcNow), home) < 0.5f
              && me.Combat.Stored.Count == 0 && away > 4,
              $"AFTER_IMAGE_RETURN at the stored point: back home from {away:0.#} m ({Vector2.Distance(me.PositionAt(DateTime.UtcNow), home):0.##} m off), removestoredtargets ({me.Combat.Stored.Count} left)");
    }

    private static void MeteorCarrierAura()
    {
        using var arena = new Arena();
        var world = arena.World;
        var (_, _, me) = arena.Join("MeteorCaster", new InventoryItem("T4_MAIN_ARCANESTAFF"));
        var map = world.Maps.Find("0204")!;
        var carrier = arena.Spawn("T4_MOB_ROAMING_UNDEAD_GHOUL", new Vector2(5, 0));
        var victim = arena.Spawn("T4_MOB_ROAMING_UNDEAD_GHOUL", new Vector2(8, 0));
        var meteor = T("ARCANE_METEOR_EFFECT");
        var aura = T("ARCANE_METEOR_AURA");
        lock (world.Sync) SpellCasts.Execute(Ctx(me, map, meteor, carrier, world), meteor);
        arena.Run(0.1);
        Check(carrier.Effects.Find(meteor.Id, me.Id) is not null && victim.Effects.Find(aura.Id, me.Id) is { Subs.Length: > 0 },
              "ARCANE_METEOR_EFFECT stays on its enemy carrier and applies ARCANE_METEOR_AURA to the nearby victim");
        victim.Motion.MoveTo(carrier.Position + new Vector2(20, 0), speed: 1000);
        arena.Run(0.1);
        Check(victim.Effects.Find(aura.Id, me.Id) is null,
              "ARCANE_METEOR_AURA's removeonleave takes the aura off a target that leaves its carrier radius");
    }

    private static void DynamicCursePlateCarrier()
    {
        using var arena = new Arena();
        var world = arena.World;
        var (_, _, me) = arena.Join("CurseCaster", new InventoryItem("T4_MAIN_SWORD"));
        var map = world.Maps.Find("0204")!;
        var carrier = arena.Spawn("T4_MOB_ROAMING_UNDEAD_GHOUL", new Vector2(-5, 0));
        var victim = arena.Spawn("T4_MOB_ROAMING_UNDEAD_GHOUL", new Vector2(-8, 0));
        var curse = T("DYNAMIC_CURSE_PLATE");
        var slow = T("DYNAMIC_CURSE_PLATE_SLOW");
        lock (world.Sync) SpellCasts.Execute(Ctx(me, map, curse, carrier, world), curse);
        arena.Run(0.1);
        Check(carrier.Effects.Find(curse.Id, me.Id) is not null && victim.Effects.Find(slow.Id, me.Id) is not null,
              "DYNAMIC_CURSE_PLATE's all-target aura follows its enemy carrier and reaches the nearby hostile unit");
    }

    private static void LifestealCap()
    {
        using var arena = new Arena();
        var world = arena.World;
        var (_, _, me) = arena.Join("Crawler", new InventoryItem("T4_2H_DUALAXE_KEEPER"));
        var passive = Client.Spells!.Template("DUALAXE_CRAWLER_LIFESTEAL")!;
        var node = passive.Effects.Single();
        Check(Math.Abs(SpellTemplate.Float(node, "updateinterval") - 1) < 0.001
              && Math.Abs(SpellTemplate.Float(node, "maxhealpercentageperinterval") - 0.25) < 0.001,
              "DUALAXE_CRAWLER_LIFESTEAL declares a one-second 25% maximum-health window");
        lock (world.Sync)
            SpellCasts.Execute(new SpellCasts.SpellContext(me, me.Map!, passive, 1, 100, null,
                SpellMovement.PositionOf(me, world.GameNow), world.GameNow), passive);
        lock (world.Sync) me.Health.Set(me.Health.Max * 0.1f, world.GameNow);
        var before = me.Health.At(world.GameNow);
        for (var i = 0; i < 10; i++)
            lock (world.Sync) Passives.OnHit(me, me.Health.Max * 10, HitOrigin.MeleeAutoAttack, world.GameNow);
        var healed = me.Health.At(world.GameNow) - before;
        var cap = Combat.Rounded(me.Health.Max * 0.25f);
        Check(Math.Abs(healed - cap) <= 1,
              $"ten hits in one interval heal {healed:0.#}, capped at {cap:0.#} rather than the full 150% share");
        arena.Run(1.1);
        before = me.Health.At(world.GameNow);
        lock (world.Sync) Passives.OnHit(me, me.Health.Max * 10, HitOrigin.MeleeAutoAttack, world.GameNow);
        var next = me.Health.At(world.GameNow) - before;
        Check(next > 0 && Math.Abs(next - cap) <= 1, $"the next interval starts a fresh window and heals {next:0.#}");
    }

    private static void KnuckleCounter()
    {
        using var arena = new Arena(config: new ServerConfig
        {
            JoinByCharacterId = true, PvpSpells = true, PremiumMode = PremiumMode.None,
        });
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
        var events = Since(peer, mark);
        var storedUpdate = events.FirstOrDefault(e => e.Code == EventCodes.StoredTargetsUpdate).P;
        StoredTarget? stored;
        MultiSlot? multi;
        bool channelEnded;
        lock (world.Sync)
        {
            stored = me.Combat.Stored.LastOrDefault(s => s.Tag == "CNTR");
            multi = me.Combat.Multi.GetValueOrDefault((byte)1);
            channelEnded = me.Combat.Channel is null;
        }
        Check(storedUpdate is not null && Convert.ToInt64(storedUpdate[0]) == me.Id
              && storedUpdate[1] is long[] ids && ids.Contains(attacker.Id)
              && storedUpdate[3] is byte[] classes && classes.Contains((byte)SpellTargets.Cls.Enemy)
              && storedUpdate[4] is byte[] kinds && kinds.Contains((byte)0)
              && storedUpdate[5] is string[] tags && tags.Contains("CNTR")
              && stored?.Unit == attacker && multi?.Spell == T("KNUCKLE_COUNTER_DASH") && channelEnded,
              "KNUCKLE_COUNTER's hit stores the attacker, ends the channel and swaps W2 for the dash");

        var from = me.PositionAt(DateTime.UtcNow);
        var health = attacker.Health.At(world.GameNow);
        Send(session, new CastStartRequest { wf = world.GameNow, dx = 1, d0 = T("KNUCKLE_COUNTER_DASH").Id, d4 = 2 });
        arena.Run(0.5);
        var damage = health - attacker.Health.At(world.GameNow);
        Check(Vector2.Distance(from, me.PositionAt(DateTime.UtcNow)) > 5 && damage > 0 && !me.Combat.Multi.ContainsKey(1),
              $"the stored-target dash reaches the marked attacker and lands KNUCKLE_COUNTER_HIT (damage {damage:0.#})");
    }

    private static void TripleKick()
    {
        using var arena = new Arena(config: new ServerConfig
        {
            JoinByCharacterId = true, PvpSpells = true, PremiumMode = PremiumMode.None,
        }, pvp: new ClusterPvp(PvpRule.PvpAllowed, PlayersAreLethal: false));
        arena.Setup = c => c.Flag = Pvp.Red;
        var world = arena.World;
        var (_, victimPeer, me) = arena.Join("Kicker", new InventoryItem("T4_MAIN_SWORD"));
        var (_, _, victim) = arena.Join("Dragged", new InventoryItem("T4_MAIN_SWORD"));
        var map = world.Maps.Find("0204")!;
        lock (world.Sync) victim.Teleport(arena.Stand + new Vector2(3, 0), 0, DateTime.UtcNow);
        var start = me.PositionAt(DateTime.UtcNow);
        var mark = victimPeer.Events.Count;
        var kick = T("TRIPLE_KICK");
        lock (world.Sync)
            SpellCasts.Execute(new SpellCasts.SpellContext(me, map, kick, 1, 100, victim,
                victim.PositionAt(DateTime.UtcNow), world.GameNow), kick);
        arena.Run(0.6);
        var hits = Since(victimPeer, mark).Count(e =>
            e.Code == EventCodes.HealthUpdate && e.P.TryGetValue(0, out var id) && Convert.ToInt64(id) == victim.Id);
        var moved = Vector2.Distance(start, me.PositionAt(DateTime.UtcNow));
        Check(hits == 3 && victim.Effects.Forced is { Kind: 6 } && moved > 2 && me.Effects.Forced is { Kind: 5 },
              $"TRIPLE_KICK lands 3 pulses, drags the victim with kind 6, and moves the caster with kind 5 (hits {hits}, moved {moved:0.#} m)");
    }

    private static void BackhandCollision()
    {
        using var arena = new Arena(config: new ServerConfig
        {
            JoinByCharacterId = true, PvpSpells = true, PremiumMode = PremiumMode.None,
        });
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
        var before = target.Health.At(world.GameNow);
        var hit = T("BACKHAND_KNOCKBACK");
        lock (world.Sync)
            SpellCasts.Execute(new SpellCasts.SpellContext(me, map, hit, 1, 100, target, target.Position, world.GameNow), hit);
        arena.Run(0.4);
        var after = target.Health.At(world.GameNow);
        Check(after < before && target.Position.X < sx + 3 - WalkGrid.UnitRadius + 0.01f
              && target.Effects.Find(collision.Id, me.Id) is { } collisionEffect
              && collisionEffect.Subs.Any(s => s is { Tag: "buffovertime", Active: true }),
              $"BACKHAND_KNOCKBACK stops at the wall and applies collision damage ({before:0.#} -> {after:0.#})");
    }

    private static void ArmorChainPull()
    {
        using var arena = new Arena();
        var world = arena.World;
        var (_, peer, me) = arena.Join("Chain", new InventoryItem("T4_MAIN_SWORD"));
        var map = world.Maps.Find("0204")!;
        var ghoul = arena.Spawn("T4_MOB_ROAMING_UNDEAD_GHOUL", new Vector2(8, 0));
        var chain = T("ARMORCHAIN");
        var at = me.PositionAt(DateTime.UtcNow);
        var mark = peer.Events.Count;
        lock (world.Sync)
            SpellCasts.Execute(new SpellCasts.SpellContext(me, map, chain, 1, 100, ghoul, ghoul.Position, world.GameNow), chain);
        Check(ghoul.Effects.Find(chain.Id, me.Id) is not null && Vector2.Distance(ghoul.Position, at) > 7,
              "ARMORCHAIN's dummy is active on the enemy before its pulsing effect");
        arena.Run(2.65);
        Check(Vector2.Distance(ghoul.Position, me.PositionAt(DateTime.UtcNow)) <= 2.2f
              && Since(peer, mark).Any(e => e.Code == EventCodes.ForcedMovement && L(e.P, 0) == ghoul.Id),
              $"ARMORCHAIN_EFFECT pulls the tagged enemy to 2 m after 2 s ({Vector2.Distance(ghoul.Position, me.PositionAt(DateTime.UtcNow)):0.##} m)");
    }

    private static void PremiumAndMarkers()
    {
        using var arena = new Arena();
        var world = arena.World;
        var (_, casterPeer, caster) = arena.Join("PremiumSpell", new InventoryItem("T4_MAIN_SWORD"));
        var (_, _, viewer) = arena.Join("MarkerOwner", new InventoryItem("T4_MAIN_SWORD"));
        var (_, _, target) = arena.Join("MarkedTarget", new InventoryItem("T4_MAIN_SWORD"));
        var map = world.Maps.Find("0204")!;
        var premium = T("T3_PREMIUMITEM_3_NONTRADABLE_SPELL");
        lock (world.Sync) SpellCasts.Execute(Ctx(caster, map, premium, null, world), premium);
        var until = caster.Character.Goals?.PremiumUntil ?? 0;
        Check(until > world.GameNow + TimeSpan.FromDays(2).Ticks
              && arena.Characters.Save(caster.Character.Clone())
              && arena.Characters.Find(caster.Character.Id)?.Goals?.PremiumUntil == until,
              "awardpremiumdays writes a persistent premium end");
        // Bought days: premium to their end, the island days as for every premium character, and nothing re-sent each minute.
        var sent = casterPeer.Events.Count;
        lock (world.Sync) Premium.Update(caster, world.GameNow);
        Check(Premium.Is(caster) && Premium.End(caster, world.GameNow) == until
              && Premium.Days(caster) == world.Config.IslandsPremiumDays && casterPeer.Events.Count == sent,
              $"bought premium days: premium until their end, {world.Config.IslandsPremiumDays} island days, no PremiumChanged per minute "
              + $"(days {Premium.Days(caster)}, events {casterPeer.Events.Count - sent})");

        var marker = SpellTemplate.From(T("TEST_REFLECTACTIVE1").Id, "TEST_MARKER", "activespell",
            new XElement("activespell", new XAttribute("target", "self"),
                new XElement("marker", new XAttribute("id", "raid-marker"))));
        var gated = SpellTemplate.From(T("TEST_REFLECTACTIVE2").Id, "TEST_MARKED_TARGET", "activespell",
            new XElement("activespell", new XAttribute("target", "self"),
                new XElement("targetableonlyfrommarker", new XAttribute("marker", "raid-marker"))));
        lock (world.Sync)
        {
            foreach (var (owner, spell) in new[] { (viewer, marker), (target, gated) })
            {
                var subs = spell.Effects.Select((node, i) => SpellEffects.Make(world, owner, 100, 100, node, i, owner, world.GameNow)).ToArray();
                SpellEffects.Apply(world, owner, spell, owner.Id, 100, 100, world.GameNow, subs);
            }
        }
        var hiddenFromViewer = SpellEffects.NotTargetable(target, world.GameNow, viewer);
        var hiddenFromCaster = SpellEffects.NotTargetable(target, world.GameNow, caster);
        Check(!hiddenFromViewer && hiddenFromCaster,
              "targetableonlyfrommarker admits the marker owner and hides the target from others");
    }

    private static void SoulLink()
    {
        using var arena = new Arena();
        var world = arena.World;
        var (_, _, caster) = arena.Join("Linker", new InventoryItem("T4_MAIN_SWORD"));
        var (_, _, a) = arena.Join("LinkA", new InventoryItem("T4_MAIN_SWORD"));
        var (_, _, b) = arena.Join("LinkB", new InventoryItem("T4_MAIN_SWORD"));
        Link(arena, caster, a, "SOUL_LINK");
        Link(arena, caster, b, "SOUL_LINK_MULTISPELL2");
        var first = LinkEnd(a, caster.Id);
        var second = LinkEnd(b, caster.Id);
        Check(first?.LinkPartner == b.Id && second?.LinkPartner == a.Id,
              "SOUL_LINK's first and second casts connect their two targets");

        a.Health.Set(a.Health.Max * 0.7f, world.GameNow);
        b.Health.Set(b.Health.Max * 0.7f, world.GameNow);
        var (beforeA, beforeB) = (a.Health.At(world.GameNow), b.Health.At(world.GameNow));
        var mob = arena.Spawn("T4_MOB_ROAMING_UNDEAD_GHOUL", new Vector2(2, 0));
        lock (world.Sync) Combat.DamagePlayer(mob, a, 200, EffectType.Physical, HitOrigin.Direct, -1, world.GameNow);
        var (lostA, lostB) = (beforeA - a.Health.At(world.GameNow), beforeB - b.Health.At(world.GameNow));
        Check(lostA > 0 && Math.Abs(lostB - Combat.Rounded(lostA * 0.5)) <= 1,
              $"SOUL_LINK copies 50% of an ally's damage ({lostA:0.#} -> {lostB:0.#})");

        a.Health.Set(100, world.GameNow);
        b.Health.Set(100, world.GameNow);
        var healA = a.Health.At(world.GameNow);
        var healB = b.Health.At(world.GameNow);
        lock (world.Sync) Combat.HealPlayer(caster, a, 200, HitOrigin.Direct, T("SOUL_LINK").Id, world.GameNow);
        Check(a.Health.At(world.GameNow) > healA && Math.Abs((b.Health.At(world.GameNow) - healB) - Combat.Rounded((a.Health.At(world.GameNow) - healA) * 0.75)) <= 1,
              "SOUL_LINK copies 75% of an ally's healing");

        using var hostile = new Arena();
        var hostileWorld = hostile.World;
        var (_, casterPeer, mobLinker) = hostile.Join("MobLinker", new InventoryItem("T4_MAIN_SWORD"));
        var ma = hostile.Spawn("T4_MOB_ROAMING_UNDEAD_GHOUL", new Vector2(4, 0));
        var mb = hostile.Spawn("T4_MOB_ROAMING_UNDEAD_GHOUL", new Vector2(7, 0));
        var mark = casterPeer.Events.Count;
        Link(hostile, mobLinker, ma, "SOUL_LINK");
        Link(hostile, mobLinker, mb, "SOUL_LINK_MULTISPELL2");
        var links = Since(casterPeer, mark).Where(e => e.Code == EventCodes.LinkedToObject).ToList();
        Check(LinkEnd(ma, mobLinker.Id)?.LinkPartner == mb.Id && LinkEnd(mb, mobLinker.Id)?.LinkPartner == ma.Id
              && links.Count(e => L(e.P, 0) == ma.Id && L(e.P, 1) == mb.Id && Convert.ToInt32(e.P[4]) == 2) == 1
              && links.Count(e => L(e.P, 0) == mb.Id && L(e.P, 1) == ma.Id && Convert.ToInt32(e.P[4]) == 2) == 1,
              "two hostile mobs connect and both linked-object events carry relation 2");
        ma.Health.Set(ma.Health.Max * 0.7f, hostileWorld.GameNow);
        mb.Health.Set(mb.Health.Max * 0.7f, hostileWorld.GameNow);
        var beforeMobA = ma.Health.At(hostileWorld.GameNow);
        var beforeMobB = mb.Health.At(hostileWorld.GameNow);
        lock (hostileWorld.Sync) Combat.Damage(mobLinker, ma, 200, EffectType.Physical, HitOrigin.Direct, -1, hostileWorld.GameNow);
        var lostMobA = beforeMobA - ma.Health.At(hostileWorld.GameNow);
        var lostMobB = beforeMobB - mb.Health.At(hostileWorld.GameNow);
        Check(lostMobA > 0 && Math.Abs(lostMobB - Combat.Rounded(lostMobA * 0.5)) <= 1,
              $"a hostile mob pair copies 50% as true damage ({lostMobA:0.#} -> {lostMobB:0.#})");
    }

    private static void SoulLinkGateAndCredit()
    {
        using var arena = new Arena();
        var world = arena.World;
        var (_, _, caster) = arena.Join("SelfLinker", new InventoryItem("T4_MAIN_SWORD"));
        var far = arena.Spawn("T4_MOB_ROAMING_UNDEAD_GHOUL", new Vector2(0, 150)); // out of sight: no observer has made its effect list
        var hadNone = far.ExistingEffects is null;
        lock (world.Sync) SoulLinks.DamageTaken(world, far, caster, 100, EffectType.Physical, HitOrigin.Direct, world.GameNow);
        Check(hadNone && !SoulLinks.MayBeLive(world, world.GameNow) && far.ExistingEffects is null,
              $"SOUL_LINK's gate is shut with no link in the world and a hit's link check leaves the mob without an effect list ({hadNone})");
        var mob = arena.Spawn("T4_MOB_ROAMING_UNDEAD_GHOUL", new Vector2(3, 0));

        var (_, _, ally) = arena.Join("SelfLinkAlly", new InventoryItem("T4_MAIN_SWORD"));
        Link(arena, caster, caster, "SOUL_LINK");
        Link(arena, caster, ally, "SOUL_LINK_MULTISPELL2");
        Check(LinkEnd(caster, caster.Id)?.LinkPartner == ally.Id && SoulLinks.MayBeLive(world, world.GameNow),
              "a caster links itself to an ally and the gate opens");
        var now = world.GameNow;
        caster.Health.Set(10, now);
        lock (world.Sync) Combat.DamagePlayer(mob, ally, ally.Health.Max * 0.6, EffectType.Physical, HitOrigin.Direct, -1, now);
        var left = caster.Health.At(world.GameNow);
        Check(ally.Health.At(world.GameNow) < ally.Health.Max && caster.Combat.Down is null && left is >= 0.99f and < 10,
              $"a mob's hit shared onto the linked caster stops at 1 health: nobody is credited with defeating itself ({left:0.##})");
    }

    private static void Link(Arena arena, Player caster, IUnit target, string spellName)
    {
        var spell = T(spellName);
        var at = target switch
        {
            Player player => player.PositionAt(DateTime.UtcNow),
            Mob mob => mob.Position,
            _ => caster.PositionAt(DateTime.UtcNow),
        };
        lock (arena.World.Sync)
            SpellCasts.Execute(new SpellCasts.SpellContext(caster, target.Map!, spell, 1, 100, target,
                at, arena.World.GameNow), spell);
    }

    private static ActiveSpell? LinkEnd(IUnit owner, long caster) =>
        owner.Effects.Spells.FirstOrDefault(s => s.Caster == caster && s.Spell.Name is "SOUL_LINK" or "SOUL_LINK_MULTISPELL2");

    private static void Check(bool cond, string what) => AlbionTests.Check(cond, what);

    private static SpellTemplate T(string name) => Client.Spells!.Template(name) ?? throw new Exception($"{name} not in spells.xml");

    private static SpellCasts.SpellContext Ctx(Player me, Map map, SpellTemplate spell, Mob? target, World world) =>
        new(me, map, spell, 1, 100, target, target?.Position ?? SpellMovement.PositionOf(me, world.GameNow), world.GameNow);

    private static void ChainsAndAreas()
    {
        using var arena = new Arena();
        var world = arena.World;
        var (_, peer, me) = arena.Join("Chainer", new InventoryItem("T4_MAIN_FIRESTAFF"));
        var map = world.Maps.Find("0204")!;
        var a = arena.Spawn("T4_MOB_ROAMING_UNDEAD_GHOUL", new Vector2(0, 6));
        var b = arena.Spawn("T4_MOB_ROAMING_UNDEAD_GHOUL", new Vector2(0, 11));
        var c = arena.Spawn("T4_MOB_ROAMING_UNDEAD_GHOUL", new Vector2(0, 16));
        var far = arena.Spawn("T4_MOB_ROAMING_UNDEAD_GHOUL", new Vector2(0, 30));
        var chain = T("ARCANE_CHAIN_MISSILE_EFFECT");
        var mark = T("ARCANE_CHAIN_MISSILE_MARK");
        var t0 = world.GameNow;
        var chainMark = peer.Events.Count;
        lock (world.Sync) SpellCasts.Execute(Ctx(me, map, chain, a, world), chain);
        arena.Run(1);
        ActiveSpell? On(Mob m) => m.Effects.Find(mark.Id, me.Id);
        var chainEvents = Since(peer, chainMark);
        var created = chainEvents.FirstOrDefault(e => e.Code == EventCodes.NewChainSpell).P;
        var updates = chainEvents.Where(e => e.Code == EventCodes.UpdateChainSpell).Select(e => e.P).ToList();
        var chainIndex = chain.Effects.ToList().FindIndex(n => n.Name.LocalName == "chainspell");
        var chainSpell = T((string?)chain.Effects[chainIndex].Attribute("spell"));
        Check(On(a)?.Start == t0 && On(b)?.Start == t0 + SpellCasts.Seconds(0.25) && On(c)?.Start == t0 + SpellCasts.Seconds(0.5) && On(far) is null,
              $"maxcount 3, 7 m, 0.25 s: the mark on the target, then the next two, none 14 m on (got {On(a)?.Start - t0}, {On(b)?.Start - t0}, {On(c)?.Start - t0}, {On(far)})");
        Check(created is not null && Convert.ToInt16(created[2]) == chainSpell.Id && Convert.ToByte(created[3]) == chainIndex
              && L(created, 5) == me.Id && L(created, 6) == t0 && created[7] is long[] firstTargets && firstTargets.SequenceEqual([a.Id])
              && updates.Count == 2 && updates.Select(p => L(p, 0)).Distinct().Single() == L(created, 0)
              && updates.Select(p => L(p, 1)).SequenceEqual([b.Id, c.Id]),
              $"NewChainSpell names chained spell {chainSpell.Id}, effect index {chainIndex}, caster {me.Id}, first target {a.Id}; "
              + $"two updates add {b.Id}, {c.Id}");

        // removespelleffectareasoftarget: the owner's FIREWALL by its holding spell, an areatag filter that fits none keeps it.
        var wall = T("FIREWALL");
        lock (world.Sync) SpellCasts.Execute(new SpellCasts.SpellContext(me, map, wall, 2, 100, null, arena.Stand + new Vector2(3, 0), world.GameNow), wall);
        var area = map.Objects.Values.OfType<SpellArea>().Single();
        var mark2 = peer.Events.Count;
        int other, tagged, removed;
        lock (world.Sync)
        {
            other = SpellAreas.RemoveOf(me, "FIREBALL", null);
            tagged = SpellAreas.RemoveOf(me, "FIREWALL", "GROUNDBURN");
            removed = SpellAreas.RemoveOf(me, "FIREWALL", null);
        }
        Check(other == 0 && tagged == 0 && removed == 1 && area.Gone && Since(peer, mark2).Any(e => e.Code == EventCodes.Leave && L(e.P, 0) == area.Id),
              "another spell or areatag leaves the wall; spell FIREWALL takes it off (Leave)");

        // removespelleffectareasaffectingtarget ownedby caster: the caster's area that touches the target within effectarearadius.
        lock (world.Sync) SpellCasts.Execute(new SpellCasts.SpellContext(me, map, wall, 3, 100, null, arena.Stand + new Vector2(3, 0), world.GameNow), wall);
        var second = map.Objects.Values.OfType<SpellArea>().Single(x => !x.Gone);
        XElement Node(string? spell, float radius) => new("removespelleffectareasaffectingtarget", new XAttribute("target", "enemy"), new XAttribute("ownedby", "caster"),
            new XAttribute("effectarearadius", radius), spell is null ? null : new XAttribute("spell", spell));
        int away, near;
        lock (world.Sync)
        {
            away = SpellAreas.RemoveAffecting(me, far, Node(null, 1));
            near = SpellAreas.RemoveAffecting(me, far, Node("FIREWALL", 60));
        }
        Check(away == 0 && near == 1 && second.Gone, "a target 1 m off the wall keeps it; within 60 m of it the wall goes");
    }

    private static void FormsSlotsCleanse()
    {
        using var arena = new Arena();
        var world = arena.World;
        var e = Client.Spells!.Template(Client.Spells.SlotsOf("T4_MAIN_FIRESTAFF")!.Active[2][0])!;
        var (_, peer, me) = arena.Join("Shifter", new InventoryItem("T4_MAIN_FIRESTAFF") { Active = [null, null, e.Name] });
        var map = world.Maps.Find("0204")!;
        var panther = T("SHAPESHIFT_PANTHER");
        var mark = peer.Events.Count;
        lock (world.Sync) SpellCasts.Execute(Ctx(me, map, panther, null, world), panther);
        var form = me.Effects.Find(panther.Id, me.Id);
        Check(form is { Subs: [{ Tag: "transformation", Active: true, DurationMs: 12000 }] }
              && Since(peer, mark).Any(e => e.Code == EventCodes.ActiveSpellEffectsUpdate && e.P[1] is short[] ids && ids.Contains(panther.Id)),
              $"SHAPESHIFT_PANTHER: the transformation listed for 12 s (got {form})");
        var human = T("SHAPESHIFT_HUMAN");
        mark = peer.Events.Count;
        lock (world.Sync) SpellCasts.Execute(Ctx(me, map, human, null, world), human);
        Check(me.Effects.Find(panther.Id, me.Id) is null && Since(peer, mark).Any(e => e.Code == EventCodes.ActiveSpellEffectsUpdate && L(e.P, 0) == me.Id),
              "SHAPESHIFT_HUMAN's endtransformation takes the form off, the list goes out at once");

        // setcooldowns: offhandormainhand3 15 s from now, whether it ran or not.
        var penalty = T("PANTHER_CLAWS_COOLDOWN_PENALTY");
        mark = peer.Events.Count;
        var now = world.GameNow;
        lock (world.Sync) SpellCasts.Execute(Ctx(me, map, penalty, null, world), penalty);
        var update = Since(peer, mark).FirstOrDefault(e => e.Code == EventCodes.SpellCooldownUpdate).P;
        Check(me.Combat.Cooldowns.GetValueOrDefault(e.Id) == now + SpellCasts.Seconds(15) && update is not null && update[0] is byte[] and [2],
              $"setcooldowns: slot 2's {e} ready 15 s from now, SpellCooldownUpdate {{0 [2]}} (got {Show(Since(peer, mark).Where(e => e.Code == EventCodes.SpellCooldownUpdate))})");

        // cancelmultispell offhandormainhand3 (AIR_RAID_CLEANUP): the window ends now, 457 {0 the holder, 2 now}.
        var kite = T("SPEEDARCHER_KITE");
        lock (world.Sync) me.Combat.Multi[2] = new MultiSlot(T("SPEEDARCHER_KITE_MULTI_DASH"), kite, world.GameNow + SpellCasts.Seconds(8), true);
        var cleanup = T("AIR_RAID_CLEANUP");
        mark = peer.Events.Count;
        now = world.GameNow;
        lock (world.Sync) SpellCasts.Execute(Ctx(me, map, cleanup, null, world), cleanup);
        var replace = Since(peer, mark).FirstOrDefault(e => e.Code == EventCodes.ReplaceSpellSlotWithMultiSpell).P;
        Check(!me.Combat.Multi.ContainsKey(2) && replace is not null && Convert.ToInt16(replace[0]) == kite.Id && L(replace, 2) == now,
              "cancelmultispell: slot 2's window is gone, ReplaceSpellSlotWithMultiSpell {0 SPEEDARCHER_KITE, 2 now}");

        // CLEANSE on a stunned player: its stun diminishing return level is set to 0.3 (IfTargetCCEffect stun); no root, so none set.
        var stunSpell = Enumerable.Range(0, Client.Spells!.Count).Select(i => Client.Spells.Template(i))
            .First(s => s is { Kind: "activespell" } && s.Effects.Count == 1 && s.Effects[0].Name.LocalName == "stun" && SpellTemplate.Float(s.Effects[0], "time") > 0)!;
        var ghoul = arena.Spawn("T4_MOB_ROAMING_UNDEAD_GHOUL", new Vector2(2, 0));
        lock (world.Sync)
        {
            var sub = SpellEffects.Make(world, ghoul, 100, 100, stunSpell.Effects[0], 0, me, world.GameNow);
            SpellEffects.Apply(world, me, stunSpell, ghoul.Id, 100, 100, world.GameNow, [sub]);
            SpellEffects.SetDiminishing(me, new XElement("setcrowdcontroldiminishingreturns", new XAttribute("type", "DRStun"), new XAttribute("value", "0.8")), world.GameNow);
        }
        Check(SpellEffects.Stunned(me, world.GameNow), $"{stunSpell} stuns the player");
        var cleanse = T("CLEANSE");
        lock (world.Sync) SpellCasts.Execute(Ctx(me, map, cleanse, null, world), cleanse);
        var dr = SpellEffects.Diminishing(world, me, "stun", world.GameNow);
        Check(Math.Abs(dr - 0.3) < 1e-6 && SpellEffects.Diminishing(world, me, "root", world.GameNow) == 0, $"CLEANSE: the stun DR level 0.8 → 0.3, no root DR (got {dr})");
    }

    private static void ShapeshiftTransformations()
    {
        Check(Client.Transformations?.IdOf("PANTHER") == 2 && Client.Transformations.IdOf("BEAR") == 4
              && Client.Transformations.SpellNameOf(2, 15) == "PANTHER_CLAWS"
              && Client.Transformations.SpellNameOf(2, 17) == "SHAPESHIFT_HUMAN"
              && Client.Transformations.SpellNameOf(4, 15) == "BEAR_GROUND_SMASH",
              "transformations.bin: PANTHER 2 and BEAR 4 map to CharacterSpellSlots 15-20");

        using var arena = new Arena();
        var world = arena.World;
        var weapon = new InventoryItem("T5_2H_SHAPESHIFTER_SET1")
        {
            Active = ["SHAPE_Q_DAMAGE_AND_SHIELD", "SHAPE_W_DAMAGE_AOE", "SHAPESHIFT_PANTHER"],
            Passive = ["PASSIVE_SHAPESHIFT_ATTACK_BUFF"],
        };
        var (_, peer, me) = arena.Join("Transform", weapon);
        var map = world.Maps.Find("0204")!;
        var wolf = arena.Spawn("T4_MOB_ROAMING_UNDEAD_GHOUL", new Vector2(2, 0));
        var panther = T("SHAPESHIFT_PANTHER");
        var human = T("SHAPESHIFT_HUMAN");
        var bear = T("SHAPESHIFT_BEAR");
        var claws = T("PANTHER_CLAWS");
        var mark = peer.Events.Count;
        lock (world.Sync)
            SpellCasts.Execute(new SpellCasts.SpellContext(me, map, panther, 1, 100, null,
                me.PositionAt(DateTime.UtcNow), world.GameNow) { EquipmentSlot = 0 }, panther);
        var events = Since(peer, mark);
        Check(me.Effects.Find(panther.Id, me.Id)?.Subs.Any(s => s is { Tag: "transformation", Active: true }) == true
              && events.Any(e => e.Code == EventCodes.Transformation && L(e.P, 1) == 2
                  && e.P.TryGetValue(3, out var progress) && progress is true
                  && (!e.P.TryGetValue(5, out var equipment) || Convert.ToInt32(equipment) == 0)),
              $"SHAPESHIFT_PANTHER sends Transformation 547 for PANTHER 2 on main hand ({Show(events)})");
        Check(SpellEffects.TransformationForNewObserver(me, world.GameNow) is { d64: 2, d65: 1f, d66: true, d67: false, d68: 0 },
              "a late observer receives the active PANTHER transformation");

        (PendingCast? Cast, CastRefusal Why) claw;
        lock (world.Sync)
            claw = SpellCasts.Check(me, [], 15, claws.Id, wolf.Id, default, 2, world.GameNow,
                grantedBy: Combat.SpellSource(me.Inventory, 0));
        Check(claw is { Why: CastRefusal.None, Cast.Source.Template.Name: "T5_2H_SHAPESHIFTER_SET1" },
              $"PANTHER_CLAWS resolves from transformation slot 15 with the transformation weapon as source (got {claw})");

        mark = peer.Events.Count;
        lock (world.Sync)
            SpellCasts.Execute(new SpellCasts.SpellContext(me, map, human, 2, 100, null,
                me.PositionAt(DateTime.UtcNow), world.GameNow) { EquipmentSlot = 0 }, human);
        Check(me.Effects.Find(panther.Id, me.Id) is null
              && Since(peer, mark).Any(e => e.Code == EventCodes.TransformationEnd && L(e.P, 1) == 2),
              "SHAPESHIFT_HUMAN removes PANTHER and sends TransformationEnd 548");

        mark = peer.Events.Count;
        lock (world.Sync)
            SpellCasts.Execute(new SpellCasts.SpellContext(me, map, bear, 3, 100, null,
                me.PositionAt(DateTime.UtcNow), world.GameNow) { EquipmentSlot = 0 }, bear);
        Check(Since(peer, mark).Any(e => e.Code == EventCodes.Transformation && L(e.P, 1) == 4)
              && SpellEffects.TransformationForNewObserver(me, world.GameNow) is { d64: 4, d68: 0 },
              "SHAPESHIFT_BEAR sends Transformation 547 and late observers receive BEAR 4");

        mark = peer.Events.Count;
        arena.Run(30.1);
        Check(me.Effects.Find(bear.Id, me.Id) is null
              && Since(peer, mark).Any(e => e.Code == EventCodes.TransformationEnd && L(e.P, 1) == 4),
              "the end of the BEAR timer sends TransformationEnd 548");
        lock (world.Sync)
            SpellCasts.Execute(new SpellCasts.SpellContext(me, map, bear, 6, 100, null,
                me.PositionAt(DateTime.UtcNow), world.GameNow) { EquipmentSlot = 0 }, bear);
        mark = peer.Events.Count;
        lock (world.Sync) Knockdown.Start(me, me.Id, "@self", world.GameNow);
        Check(me.Effects.Find(bear.Id, me.Id) is null
              && Since(peer, mark).Any(e => e.Code == EventCodes.TransformationEnd && L(e.P, 1) == 4),
              "a knockdown clears BEAR and sends TransformationEnd 548");
    }

    private static void BearMultiCooldown()
    {
        using var arena = new Arena();
        var world = arena.World;
        var weapon = new InventoryItem("T5_2H_SHAPESHIFTER_SET3")
        {
            Active = ["SHAPE_Q_SKILLSHOT", "SHAPE_W_DAMAGE_AOE", "SHAPESHIFT_BEAR"],
            Passive = ["PASSIVE_SHAPESHIFT_ATTACK_BUFF"],
        };
        var (_, _, me) = arena.Join("BearMulti", weapon);
        var map = world.Maps.Find("0204")!;
        var bear = T("SHAPESHIFT_BEAR");
        var w = T("BEAR_DASH_THROUGH");
        var w2 = T("BEAR_ROAR");
        lock (world.Sync)
            SpellCasts.Execute(new SpellCasts.SpellContext(me, map, bear, 1, 100, null,
                me.PositionAt(DateTime.UtcNow), world.GameNow) { EquipmentSlot = 0 }, bear);
        var slots = new int[30];

        PendingCast FirstW()
        {
            PendingCast? cast;
            CastRefusal why;
            lock (world.Sync)
                (cast, why) = SpellCasts.Check(me, slots, 16, w.Id, 0,
                    me.PositionAt(DateTime.UtcNow) + new Vector2(10, 0), 2, world.GameNow);
            return cast ?? throw new Exception($"the bear W was refused: {why}");
        }

        lock (world.Sync) SpellCasts.Start(me, FirstW());
        arena.Run(0.4);
        Check(me.Combat.Multi.TryGetValue(16, out var multi) && multi.Spell == w2 && multi.Holder == w
              && Math.Abs(multi.TimeoutCooldown - 7) < 0.001,
              "bear W starts BEAR_ROAR's 8 s multispell window with its authored 7 s timeout cooldown");
        CastRefusal holder;
        lock (world.Sync)
            (_, holder) = SpellCasts.Check(me, slots, 16, w.Id, 0,
                me.PositionAt(DateTime.UtcNow) + new Vector2(10, 0), 3, world.GameNow);
        Check(holder == CastRefusal.NotInSlot, "the holder W cannot be recast during the W2 window");

        arena.Run(8.1);
        Check(!me.Combat.Multi.ContainsKey(16) && me.Combat.Cooldowns.TryGetValue(w.Id, out var timedOut)
              && timedOut > world.GameNow + TimeSpan.FromSeconds(6).Ticks,
              "an unused W2 window expires into the authored 7 s cooldown");
        arena.Run(7.1);

        lock (world.Sync) SpellCasts.Start(me, FirstW());
        arena.Run(0.4);
        PendingCast? follow;
        CastRefusal followWhy;
        lock (world.Sync)
            (follow, followWhy) = SpellCasts.Check(me, slots, 16, w2.Id, 0,
                me.PositionAt(DateTime.UtcNow), 4, world.GameNow);
        if (follow is null) throw new Exception($"the bear W2 was refused: {followWhy}");
        lock (world.Sync) SpellCasts.Start(me, follow);
        arena.Run(0.7);
        Check(!me.Combat.Multi.ContainsKey(16) && me.Combat.Cooldowns.TryGetValue(w.Id, out var holderReady)
              && me.Combat.SlotCooldowns.TryGetValue(16, out var roarReady) && holderReady >= roarReady.End,
              "casting W2 closes the window and carries W2's cooldown back to the returned holder W");
    }

    private static void UnitStates()
    {
        using var arena = new Arena(ai: true);
        var world = arena.World;
        arena.Setup = c => c.Inventory = [new InventoryItem("T4_FIBER", 100)];
        var (_, peer, me) = arena.Join("Shield", new InventoryItem("T4_MAIN_FIRESTAFF"));
        var map = world.Maps.Find("0204")!;
        var ghoul = arena.Spawn("T4_MOB_ROAMING_UNDEAD_GHOUL", new Vector2(40, 0));

        // ENERGYSHIELD2: every hit taken while it lasts gives 16 energy (EnergyUpdate {2 +16, 4 2}).
        var shield = T("ENERGYSHIELD2");
        lock (world.Sync)
        {
            SpellCasts.Execute(Ctx(me, map, shield, null, world), shield);
            me.Energy.Set(me.Energy.Max / 2, world.GameNow);
        }
        var before = me.Energy.At(world.GameNow);
        var mark = peer.Events.Count;
        lock (world.Sync) Combat.DamagePlayer(ghoul, me, 10, EffectType.Physical, HitOrigin.Direct, -1, world.GameNow);
        var energy = Since(peer, mark).FirstOrDefault(e => e.Code == EventCodes.EnergyUpdate).P;
        Check(energy is not null && F(energy, 2) == 16 && Convert.ToByte(energy[4]) == 2 && Convert.ToInt16(energy[6]) == shield.Id && Math.Abs(me.Energy.At(world.GameNow) - before - 16) < 0.5,
              $"a hit under ENERGYSHIELD2: +16 energy (got {Show(Since(peer, mark).Where(e => e.Code == EventCodes.EnergyUpdate))})");

        // MOB_OPENWORLD_BUFF_Q4 (its conditions aside): the mob deals and has × 1.15.
        var buff = T("MOB_OPENWORLD_BUFF_Q4");
        var now = world.GameNow;
        var max = ghoul.Health.Max;
        var share = ghoul.Health.At(now) / max;
        lock (world.Sync)
        {
            SubEffect?[] subs = [.. buff.Effects.Select((n, i) => SpellEffects.Make(world, ghoul, 100, 100, n, i, ghoul, now))];
            SpellEffects.Apply(world, ghoul, buff, ghoul.Id, 100, 100, now, subs);
            SpellEffects.Refresh(world, ghoul);
        }
        Check(Math.Abs(SpellEffects.DealtFactor(ghoul, spell: false, EffectType.Physical, vsPlayer: true, now) - 1.15) < 1e-6 && ghoul.Health.Max == MathF.Round(max * 1.15f)
              && Math.Abs(ghoul.Health.At(world.GameNow) / ghoul.Health.Max - share) < 0.01,
              $"mobdamagemodifier / mobhealthmodifier 1.15: damage × 1.15, health {max} → {ghoul.Health.Max}, its share kept ({share:0.00} → {ghoul.Health.At(world.GameNow) / ghoul.Health.Max:0.00})");

        // notinterruptible (PASSIVE_HOLY_ASCENDED_EFFECT 2 s), cannotaggro (MOB_WATCHTOWER_COLLECTER_PROTECTION).
        var ascended = T("PASSIVE_HOLY_ASCENDED_EFFECT");
        var protection = T("MOB_WATCHTOWER_COLLECTER_PROTECTION");
        lock (world.Sync)
        {
            SpellCasts.Execute(Ctx(me, map, ascended, null, world), ascended);
            MobCasts.Execute(new MobCasts.MobHit(ghoul, map, protection, 0, 100, ghoul, ghoul.Position, world.GameNow), protection);
        }
        Check(SpellEffects.NotInterruptible(me, world.GameNow) && SpellEffects.CannotAggro(ghoul, world.GameNow) && !SpellEffects.CannotAggro(me, world.GameNow),
              "notinterruptible on the player, cannotaggro on the mob");

        // removefromthreatlist target allplayers (AGGROSWITCH_DEMONBOSS): the mob's threat list is empty.
        var other = arena.Spawn("T4_MOB_ROAMING_UNDEAD_GHOUL", new Vector2(45, 0));
        var demon = T("AGGROSWITCH_DEMONBOSS");
        lock (world.Sync)
        {
            other.Threat[me] = 5;
            MobCasts.Execute(new MobCasts.MobHit(other, map, demon, 0, 100, me, SpellMovement.PositionOf(me, world.GameNow), world.GameNow), demon);
        }
        Check(other.Threat.Count == 0, "removefromthreatlist allplayers: off the threat list");

        // weightbonusovertime (ASIA_BETA_BUFF): fiber weighs 1 − 0.66 of its weight.
        var load = Server.Systems.Passives.Load(me);
        var beta = T("ASIA_BETA_BUFF");
        lock (world.Sync) SpellCasts.Execute(Ctx(me, map, beta, null, world), beta);
        var fiber = Server.Systems.Passives.WeightOf(world.Items.Find("T4_FIBER")!);
        var after = Server.Systems.Passives.Load(me);
        Check(Math.Abs(load - after - 100 * fiber * 0.66) < 1e-4, $"100 T4_FIBER: {load:0.##} kg → {after:0.##} (− 100 × {fiber} × 0.66)");
    }

    private static void ConditionsAndTomes()
    {
        using var arena = new Arena();
        var world = arena.World;
        var (_, _, me) = arena.Join("Conditioner", new InventoryItem("T4_MAIN_AXE"), ("GATHER_ORE_T5", 0));
        var map = world.Maps.Find("0204")!;
        var ghoul = arena.Spawn("T4_MOB_ROAMING_UNDEAD_GHOUL", new Vector2(0, 4));
        var throwHit = T("AXETHROW_EFFECT").Effects.First(e => e.Name.LocalName == "directattributechange");
        var bleed = T("AXE_BLEED");
        var f = new SpellConditions.Facts(me, ghoul, ghoul, map, world.GameNow, 0);
        SubEffect?[] Subs() => [.. bleed.Effects.Select((n, i) => SpellEffects.Make(world, me, 100, 100, n, i, ghoul, world.GameNow))];
        float plain, two;
        lock (world.Sync)
        {
            plain = SpellConditions.Value(throwHit, "change", f);
            SpellEffects.Apply(world, ghoul, bleed, me.Id, 100, 100, world.GameNow, Subs());
            SpellEffects.Apply(world, ghoul, bleed, me.Id, 100, 100, world.GameNow, Subs());
            two = SpellConditions.Value(throwHit, "change", f);
        }
        Check(plain == -160 && two == -220, $"valueoverride IfCharge: {plain} without stacks, {two} with 2 AXE_BLEED stacks of the caster");
        ghoul.Health.Set(ghoul.Health.Max * 0.3f, world.GameNow);
        XElement C(string tag, params object[] attrs) => new(tag, attrs);
        bool H(XElement e, int tick = 0) => SpellConditions.Holds(e, f with { Ticks = world.GameNow, ChannelTick = tick }) == true;
        Check(H(C("IfTargetHealthPercentage", new XAttribute("op", "less"), new XAttribute("value", "0.4")))
              && !H(C("IfTargetHealthPercentage", new XAttribute("op", "greaterOrEqual"), new XAttribute("value", "0.4")))
              && H(C("IfChannelTick", new XAttribute("modulo", "2"), new XAttribute("op", "equals"), new XAttribute("value", "1")), 3)
              && !H(C("IfChannelTick", new XAttribute("op", "equals"), new XAttribute("value", "1")))
              && H(C("IfTargetMobCategory", new XAttribute("category", "roaming"))) && H(C("IfTargetMobTier", new XAttribute("op", "equals"), new XAttribute("value", "4")))
              && H(C("IfTargetMobFaction", new XAttribute("op", "notequals"), new XAttribute("value", "CRITTER"))),
              "a ghoul at 30 %: below 40 %, tick 3 is odd, no tick outside a channel, category roaming, tier 4, not a critter");
        // A gathering tome: its node only; a fame buff of another category leaves a roaming kill at × 1.
        var node = world.GameData!.Board!.Find("GATHER_ORE_T5")!;
        var tome = new XElement("adddestinyboardgatheringfame", new XAttribute("target", "self"), new XAttribute("achievementid", "GATHER_ORE_T5"), new XAttribute("amount", "1000"));
        var solo = T("DYNAMIC_EVENT_SOLO_DUNGEONS");
        double roaming;
        lock (world.Sync)
        {
            Consumables.Award(Ctx(me, map, solo, null, world), tome);
            SpellCasts.Execute(Ctx(me, map, solo, null, world), solo);
            roaming = Combat.FameBuff(world, me, ghoul, map);
        }
        var progress = me.Character.Progression!.Progress.GetValueOrDefault(node.Id) + 10000L * me.Character.Progression.Levels.GetValueOrDefault(node.Id);
        Check(progress > 0 && me.Effects.Has("mobfamebycategoryovertime", world.GameNow) && roaming == 1,
              $"GATHER_ORE_T5 took the tome's fame ({progress}); DYNAMIC_EVENT_SOLO_DUNGEONS listed, × {roaming} on a roaming ghoul (rd_solo only)");
    }
}
