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
        ("effects batch 3: ARCANE_CHAIN_MISSILE sends NewChainSpell/UpdateChainSpell while marking 3 mobs 0.25 s apart (unique, 7 m); formula and area removals", ChainsAndAreas),
        ("equipment damage policies: PUNCHCOMBO_EFFECT bypasses armor, SACRIFICE_HEAL pays true self damage despite damage bonuses and heals its ally first", DamagePolicies),
        ("equipment carrier auras: ARCANE_METEOR_EFFECT and DYNAMIC_CURSE_PLATE follow an enemy carrier while preserving the original caster", CarrierAuras),
        ("equipment lifesteal cap: DUALAXE_CRAWLER_LIFESTEAL is limited to 25% maximum health per one-second update interval", LifestealCap),
        ("equipment fixes: ENIGMA_BLADE's successful direct hit unlocks and casts its mainhand2 blink; a miss unlocks nothing", EnigmaBlinkUnlock),
        ("equipment fixes: BLOODTHIRSTYBLADE and DYNAMIC_CURSE_LEATHER heal by actual player/mob health loss, victim update first", AttributeSteal),
        ("effects batch 3: PANTHER and BEAR send 547/548, a late observer gets the active form, explicit end and timeout; setcooldowns 15 s; cancelmultispell (457 at now); CLEANSE sets the stun DR to 0.3", FormsSlotsCleanse),
        ("effects batch 3: bear W blocks its holder during the multispell window, times out to a 7 s cooldown, and carries W2's recast back to W", BearMultiCooldown),
        ("effects batch 3: shapeshifter Q/W on-hit events add SHAPE_FEROCITY_STACK; the E-slot passive carries the stacks into the transformation health bonus", ShapeshifterFerocity),
        ("effects batch 3: ARMORCHAIN pulls the enemy carrying its dummy to enddistance 2 two seconds after the hit", ArmorChainPull),
        ("effects batch 3: ENERGYSHIELD2 +16 energy per hit, MOB_OPENWORLD_BUFF_Q4 × 1.15 damage and health, notinterruptible, cannotaggro, removefromthreatlist, the timed fiber weight", UnitStates),
        ("spells-bosses: AXETHROW_EFFECT -160 -> -220 with 2 AXE_BLEED (IfCharge), IfTargetHealthPercentage, IfChannelTick modulo, IfTargetMobCategory/Tier, a gathering tome, a fame buff", ConditionsAndTomes),
        ("spells2: AFTER_IMAGE stores its area's centre (tag IMAGE); AFTER_IMAGE_RETURN (storedtarget) is cast there, teleports back and removes it", StoredTargets),
        ("day 3: playertracking/storage/link list as active, carriables drop/set, decorative silver, lore and emote awards registered, cannotuseexit blocks 1671", Day3Effects),
        ("day 5: SOUL_LINK waits 8 s for its second target, then copies damage/healing by ally/enemy pair, true damage and distance/timeout breaks", SoulLinkTransfers),
        ("day 5: SOUL_LINK hostile mobs copy 50% as true damage, mixed player/mob pairs redirect damage and healing, and mob distance breaks", SoulLinkHostileMobs),
    ];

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
            me.Combat.Multi[5] = new MultiSlot(back, image, world.GameNow + SpellCasts.Seconds(6), true, 0);
            check = SpellCasts.Check(me, new int[14], 5, back.Id, 0, default, 2, world.GameNow);
            if (check.Cast is { } cast) SpellCasts.Start(me, cast);
        }
        arena.Run(0.5);
        Check(check is { Why: CastRefusal.None, Cast.Aim: var aim } && Vector2.Distance(aim, home) < 0.1f && Vector2.Distance(me.PositionAt(DateTime.UtcNow), home) < 0.5f
              && me.Combat.Stored.Count == 0 && away > 4,
              $"AFTER_IMAGE_RETURN at the stored point: back home from {away:0.#} m ({Vector2.Distance(me.PositionAt(DateTime.UtcNow), home):0.##} m off), removestoredtargets ({me.Combat.Stored.Count} left)");
    }

    private static void Day3Effects()
    {
        using var arena = new Arena();
        var world = arena.World;
        var (session, peer, me) = arena.Join("Carrier", new InventoryItem("T4_MAIN_SWORD"));
        var map = world.Maps.Find("0204")!;
        Check(SpellCasts.Supported.IsSupersetOf(["playertracking", "storage", "link", "addvanityconsumablecharges", "claimloresnippet", "cannotuseexit",
                  "dropcarriableobject", "setcarriable", "silverspawn"]),
              "day 3's nine tags are registered as running effects");

        var crate = world.Smugglers.Data?.Carriable(SmugglerData.Crate) ?? throw new Exception("carriables.xml has no smugglers crate");
        lock (world.Sync) Check(world.Carriables.Take(me, crate, 0), "the carrier takes a T0 smugglers crate");
        var carry = me.Effects.Spells.Single(s => s.Spell.Name == crate.Rarities[0].CarryBuff);
        var carryUpdate = SpellEffects.Update(me.Id, [carry], world.GameNow);
        bool Bit(ActiveSpell spell, SubEffect sub, ActiveSpellEffectsUpdateEvent update)
        {
            var group = spell.Subs.Take(sub.Index).Count();
            return update.bry is { } bytes && (bytes[group * 3 / 8] & (1 << group * 3 % 8)) != 0;
        }
        Check(carry.Subs.Where(s => s.Tag is "playertracking" or "storage").All(s => s.Active && s.DurationMs == 0 && Bit(carry, s, carryUpdate)),
              "the carry buff lists playertracking and storage as active until removed");

        var drop = T("DROP_POWER_CRYSTAL");
        lock (world.Sync) SpellCasts.Execute(Ctx(me, map, drop, null, world), drop);
        var dropped = map.Objects.Values.OfType<CarriableDrop>().Single();
        Check(world.Carriables.Of(me) is null && dropped.Type == crate && Vector2.Distance(dropped.Position, SpellMovement.PositionOf(me, world.GameNow)) < 0.2f,
              "dropcarriableobject releases the carry buff and leaves the crate at the carrier");

        var set = T("TEST_SET_CARRIABLE");
        lock (world.Sync) SpellCasts.Execute(Ctx(me, map, set, null, world), set);
        Check(world.Carriables.Of(me)?.Type.Name == "HELL_DUNGEON_SOUL", "setcarriable takes the spell's HELL_DUNGEON_SOUL type");

        var wealth = T("VANITY_ARMOR_VERY_WEALTHY_NOBLE_SPELL");
        var silverBefore = map.Objects.Values.OfType<SilverPile>().Count();
        var silverAt = arena.Stand + new Vector2(3, 0);
        lock (world.Sync) SpellCasts.Execute(new SpellCasts.SpellContext(me, map, wealth, 4, 100, null, silverAt, world.GameNow), wealth);
        var silver = map.Objects.Values.OfType<SilverPile>().Skip(silverBefore).ToList();
        Check(silver.Count == 3 && silver.All(p => p.Amount == 4000 && p.SourceKind == SilverPile.FromPlayer),
              "silverspawn makes the spell's three piles of 4000 without touching the purse");

        var link = T("SOUL_LINK");
        lock (world.Sync)
        {
            var planned = link.Effects.Select((node, i) => SpellEffects.Make(world, me, 100, 100, node, i, me, world.GameNow)).ToArray();
            SpellEffects.Apply(world, me, link, me.Id, 100, 100, world.GameNow, planned);
        }
        var linked = me.Effects.Find(link.Id, me.Id);
        var linkUpdate = linked is null ? null : SpellEffects.Update(me.Id, [linked], world.GameNow);
        Check(linked is not null && linkUpdate is not null && linked.LinkPartner is null
              && linked.Subs.Where(s => s.Tag == "link").All(s => s is { Active: true, DurationMs: 8000 } && Bit(linked, s, linkUpdate)),
              $"SOUL_LINK's first end waits 8 s for a partner and is listed by the client (got "
              + $"{string.Join(", ", linked?.Subs.Select(s => $"{s.Tag}:{s.Active}:{s.DurationMs}") ?? [])})");

        var noExit = T("TEST_CANNOTUSEEXIT");
        lock (world.Sync) SpellCasts.Execute(Ctx(me, map, noExit, null, world), noExit);
        var exit = map.Objects.Values.OfType<Exit>().First();
        lock (world.Sync) me.Teleport(exit.Position, exit.Direction, DateTime.UtcNow);
        var responses = peer.Responses.Count;
        lock (world.Sync) session.OnRequest(Request(new ChangeClusterRequest { ee = exit.Id }, 90), encrypted: false);
        Check(SpellEffects.CannotUseExit(me, world.GameNow) && peer.Responses.Skip(responses).LastOrDefault() is { ReturnCode: 1671 },
              "cannotuseexit refuses every ChangeCluster with RcOpChangeCluster 1671 while it is live");
        arena.Run(60.1);
        Check(!SpellEffects.CannotUseExit(me, world.GameNow), "the 60 s cannotuseexit effect expires");
    }

    private static void Check(bool cond, string what) => AlbionTests.Check(cond, what);

    /// <summary>
    /// The localized client description's three pairings, plus both end conditions: unconnectedtimeout 8 s,
    /// connectiontime 5 s and maxlinkedtargetsdistance 15 m.
    /// </summary>
    private static void SoulLinkTransfers()
    {
        AlliesAndTimeouts();
        MixedPair();
        EnemyPair();
    }

    private static void SoulLinkHostileMobs()
    {
        using (var arena = new Arena())
        {
            var world = arena.World;
            var (_, casterPeer, caster) = arena.Join("MobLinker", new InventoryItem("T4_MAIN_SWORD"));
            var a = arena.Spawn("T4_MOB_ROAMING_UNDEAD_GHOUL", new Vector2(4, 0));
            var b = arena.Spawn("T4_MOB_ROAMING_UNDEAD_GHOUL", new Vector2(7, 0));
            var linkMark = casterPeer.Events.Count;
            Link(arena, caster, a, "SOUL_LINK");
            Link(arena, caster, b, "SOUL_LINK_MULTISPELL2");
            Check(LinkEnd(a, caster.Id)?.LinkPartner == b.Id && LinkEnd(b, caster.Id)?.LinkPartner == a.Id,
                "two hostile mobs form an enemy/enemy link");
            var linked = Since(casterPeer, linkMark).Where(e => e.Code == EventCodes.LinkedToObject).ToList();
            Check(linked.Count(e => L(e.P, 0) == a.Id && L(e.P, 1) == b.Id && Convert.ToInt32(e.P[4]) == 2) == 1
                  && linked.Count(e => L(e.P, 0) == b.Id && L(e.P, 1) == a.Id && Convert.ToInt32(e.P[4]) == 2) == 1,
                "both mob ends send LinkedToObject to their observers");

            a.Health.Set(a.Health.Max * 0.7f, world.GameNow);
            b.Health.Set(b.Health.Max * 0.7f, world.GameNow);
            var (beforeA, beforeB) = (a.Health.At(world.GameNow), b.Health.At(world.GameNow));
            lock (world.Sync) Combat.Damage(caster, a, 200, EffectType.Physical, HitOrigin.Direct, -1, world.GameNow);
            var (lostA, lostB) = (beforeA - a.Health.At(world.GameNow), beforeB - b.Health.At(world.GameNow));
            Check(lostA > 0 && Math.Abs(lostB - Combat.Rounded(lostA * 0.5)) <= 1,
                $"a hostile mob's damage sends 50% to the linked mob as true damage ({lostA:0.#} -> {lostB:0.#})");

            a.Health.Set(100, world.GameNow);
            b.Health.Set(100, world.GameNow);
            beforeB = b.Health.At(world.GameNow);
            lock (world.Sync) MobCasts.Heal(a, 200, HitOrigin.Direct, T("SOUL_LINK").Id, world.GameNow);
            Check(Math.Abs(b.Health.At(world.GameNow) - beforeB) < 0.01f, "two linked enemy mobs do not transfer healing");

            b.Motion.MoveTo(a.Position + new Vector2(20, 0), speed: 200);
            arena.Run(0.1);
            a.Health.Set(500, world.GameNow);
            b.Health.Set(500, world.GameNow);
            beforeB = b.Health.At(world.GameNow);
            var breakMark = casterPeer.Events.Count;
            lock (world.Sync) Combat.Damage(caster, a, 200, EffectType.Physical, HitOrigin.Direct, -1, world.GameNow);
            var broken = Since(casterPeer, breakMark).Where(e => e.Code == EventCodes.LinkToObjectBroken).ToList();
            Check(Math.Abs(b.Health.At(world.GameNow) - beforeB) < 0.01f
                  && LinkEnd(a, caster.Id)?.LinkPartner is null && LinkEnd(b, caster.Id)?.LinkPartner is null
                  && broken.Count(e => L(e.P, 0) == a.Id && L(e.P, 1) == b.Id) == 1
                  && broken.Count(e => L(e.P, 0) == b.Id && L(e.P, 1) == a.Id) == 1,
                "a linked mob pair beyond 15 m breaks without copying damage and sends LinkToObjectBroken");
        }

        using (var arena = new Arena())
        {
            var world = arena.World;
            var (_, _, caster) = arena.Join("MixedLinker", new InventoryItem("T4_MAIN_SWORD"));
            var (_, _, ally) = arena.Join("MixedAlly", new InventoryItem("T4_MAIN_SWORD"));
            var enemy = arena.Spawn("T4_MOB_ROAMING_UNDEAD_GHOUL", new Vector2(5, 0));
            Link(arena, caster, ally, "SOUL_LINK");
            Link(arena, caster, enemy, "SOUL_LINK_MULTISPELL2");
            Check(LinkEnd(ally, caster.Id)?.LinkPartner == enemy.Id && LinkEnd(enemy, caster.Id)?.LinkPartner == ally.Id,
                "a player and a hostile mob form a mixed link");

            ally.Health.Set(ally.Health.Max * 0.7f, world.GameNow);
            enemy.Health.Set(enemy.Health.Max * 0.7f, world.GameNow);
            var (allyBefore, enemyBefore) = (ally.Health.At(world.GameNow), enemy.Health.At(world.GameNow));
            lock (world.Sync) Combat.DamagePlayer(enemy, ally, 200, EffectType.Physical, HitOrigin.Direct, -1, world.GameNow);
            var (allyLost, enemyLost) = (allyBefore - ally.Health.At(world.GameNow), enemyBefore - enemy.Health.At(world.GameNow));
            Check(allyLost > 0 && Math.Abs(enemyLost - Combat.Rounded(allyLost * 0.1)) <= 1,
                $"an ally's damage sends 10% to its linked mob ({allyLost:0.#} -> {enemyLost:0.#})");

            ally.Health.Set(100, world.GameNow);
            enemy.Health.Set(100, world.GameNow);
            allyBefore = ally.Health.At(world.GameNow);
            enemyBefore = enemy.Health.At(world.GameNow);
            lock (world.Sync) MobCasts.Heal(enemy, 200, HitOrigin.Direct, T("SOUL_LINK").Id, world.GameNow);
            var (enemyHeal, allyHeal) = (enemy.Health.At(world.GameNow) - enemyBefore, ally.Health.At(world.GameNow) - allyBefore);
            Check(enemyHeal > 0 && Math.Abs(allyHeal - Combat.Rounded(enemyHeal * 0.5)) <= 1,
                $"a hostile mob's healing sends 50% to its linked ally ({enemyHeal:0.#} -> {allyHeal:0.#})");
        }
    }

    private static void AlliesAndTimeouts()
    {
        using var arena = new Arena();
        var world = arena.World;
        var (_, _, caster) = arena.Join("Linker", new InventoryItem("T4_MAIN_SWORD"));
        var (_, aPeer, a) = arena.Join("AllyA", new InventoryItem("T4_MAIN_SWORD"));
        var (_, _, b) = arena.Join("AllyB", new InventoryItem("T4_MAIN_SWORD"));
        Link(arena, caster, a, "SOUL_LINK");
        var first = LinkEnd(a, caster.Id);
        arena.Run(6);
        Check(first is { LinkPartner: null } && first.Subs.Any(s => s.Tag == "link" && s is { Active: true, DurationMs: 8000 }),
            "the first SOUL_LINK end is still waiting after 6 of its 8 s");
        Link(arena, caster, b, "SOUL_LINK_MULTISPELL2");
        var second = LinkEnd(b, caster.Id);
        Check(first is { LinkPartner: { } firstPartner } && firstPartner == b.Id
              && second is { LinkPartner: { } secondPartner } && secondPartner == a.Id
              && first.Subs.Where(s => s.Tag == "link" && s.Active).Any(s => s.DurationMs == 5000)
              && second.Subs.Where(s => s.Tag == "link" && s.Active).Any(s => s.DurationMs == 5000),
            $"the second cast at +6 s connects both ends for 5 s (first {first?.LinkPartner}, second {second?.LinkPartner}, "
            + $"durations {string.Join(",", first?.Subs.Select(s => $"{s.Tag}:{s.Active}:{s.DurationMs}") ?? [])} / "
            + $"{string.Join(",", second?.Subs.Select(s => $"{s.Tag}:{s.Active}:{s.DurationMs}") ?? [])})");

        a.Health.Set(a.Health.Max * 0.7f, world.GameNow);
        b.Health.Set(b.Health.Max * 0.7f, world.GameNow);
        var (beforeA, beforeB) = (a.Health.At(world.GameNow), b.Health.At(world.GameNow));
        var mob = arena.Spawn("T4_MOB_ROAMING_UNDEAD_GHOUL", new Vector2(2, 0));
        lock (world.Sync) Combat.DamagePlayer(mob, a, 200, EffectType.Physical, HitOrigin.Direct, -1, world.GameNow);
        var (lostA, lostB) = (beforeA - a.Health.At(world.GameNow), beforeB - b.Health.At(world.GameNow));
        Check(lostA > 0 && Math.Abs(lostB - Combat.Rounded(lostA * 0.5)) <= 1,
            $"two allies copy 50% of damage after the first target's mitigation ({lostA:0.#} -> {lostB:0.#})");

        a.Health.Set(100, world.GameNow);
        b.Health.Set(100, world.GameNow);
        beforeA = a.Health.At(world.GameNow);
        beforeB = b.Health.At(world.GameNow);
        lock (world.Sync) Combat.HealPlayer(caster, a, 200, HitOrigin.Direct, T("SOUL_LINK").Id, world.GameNow);
        var (healA, healB) = (a.Health.At(world.GameNow) - beforeA, b.Health.At(world.GameNow) - beforeB);
        Check(healA > 0 && Math.Abs(healB - Combat.Rounded(healA * 0.75)) <= 1,
            $"two allies copy 75% of healing received ({healA:0.#} -> {healB:0.#})");

        var timeoutMark = aPeer.Events.Count;
        arena.Run(5.1);
        a.Health.Set(500, world.GameNow);
        b.Health.Set(500, world.GameNow);
        beforeB = b.Health.At(world.GameNow);
        lock (world.Sync) Combat.DamagePlayer(mob, a, 200, EffectType.Physical, HitOrigin.Direct, -1, world.GameNow);
        Check(Math.Abs(b.Health.At(world.GameNow) - beforeB) < 0.01f && LinkEnd(a, caster.Id) is null && LinkEnd(b, caster.Id) is null
              && Since(aPeer, timeoutMark).Any(e => e.Code == EventCodes.LinkToObjectBroken && L(e.P, 0) == a.Id && L(e.P, 1) == b.Id),
            "the connected link has ended, both entries pruned and LinkToObjectBroken sent after its 5 s");

        Link(arena, caster, a, "SOUL_LINK");
        Link(arena, caster, b, "SOUL_LINK_MULTISPELL2");
        lock (world.Sync) b.Teleport(b.PositionAt(DateTime.UtcNow) + new Vector2(16, 0), 0, DateTime.UtcNow);
        a.Health.Set(500, world.GameNow);
        b.Health.Set(500, world.GameNow);
        beforeB = b.Health.At(world.GameNow);
        lock (world.Sync) Combat.DamagePlayer(mob, a, 200, EffectType.Physical, HitOrigin.Direct, -1, world.GameNow);
        Check(Math.Abs(b.Health.At(world.GameNow) - beforeB) < 0.01f
              && LinkEnd(a, caster.Id)?.Subs.Where(s => s.Tag == "link").All(s => !s.Active) != false,
            "a pair beyond 15 m breaks without copying damage");
    }

    private static void MixedPair()
    {
        using var arena = new Arena(pvp: new ClusterPvp(PvpRule.PvpAllowed, PlayersAreLethal: false, WarningType: "yellow"));
        arena.Setup = c => c.Flag = c.Name == "Enemy" ? Pvp.Red : Pvp.Blue;
        var world = arena.World;
        var (_, _, caster) = arena.Join("Linker", new InventoryItem("T4_MAIN_SWORD"));
        var (_, _, ally) = arena.Join("Ally", new InventoryItem("T4_MAIN_SWORD"));
        var (_, _, enemy) = arena.Join("Enemy", new InventoryItem("T4_MAIN_SWORD"));
        (caster.Character.Flag, ally.Character.Flag, enemy.Character.Flag) = (Pvp.Blue, Pvp.Blue, Pvp.Red);
        Link(arena, caster, ally, "SOUL_LINK");
        Link(arena, caster, enemy, "SOUL_LINK_MULTISPELL2");
        Check(LinkEnd(ally, caster.Id)?.LinkPartner == enemy.Id && LinkEnd(enemy, caster.Id)?.LinkPartner == ally.Id
              && SpellTargets.Friend(caster, ally, world.GameNow) && !SpellTargets.Friend(caster, enemy, world.GameNow),
            $"an ally and an enemy form a mixed pair (friend: {SpellTargets.Friend(caster, ally, world.GameNow)}/"
            + $"{SpellTargets.Friend(caster, enemy, world.GameNow)}, flags: {caster.Flag}/{ally.Flag}/{enemy.Flag}, "
            + $"relation: {Pvp.Of(caster, ally)}/{Pvp.Of(caster, enemy)})");

        ally.Health.Set(ally.Health.Max * 0.7f, world.GameNow);
        enemy.Health.Set(enemy.Health.Max * 0.7f, world.GameNow);
        var (allyBefore, enemyBefore) = (ally.Health.At(world.GameNow), enemy.Health.At(world.GameNow));
        var mob = arena.Spawn("T4_MOB_ROAMING_UNDEAD_GHOUL", new Vector2(2, 0));
        lock (world.Sync) Combat.DamagePlayer(mob, ally, 200, EffectType.Physical, HitOrigin.Direct, -1, world.GameNow);
        var (allyLost, enemyLost) = (allyBefore - ally.Health.At(world.GameNow), enemyBefore - enemy.Health.At(world.GameNow));
        Check(allyLost > 0 && Math.Abs(enemyLost - Combat.Rounded(allyLost * 0.1)) <= 1,
            $"an ally's damage sends 10% to its linked enemy ({allyLost:0.#} -> {enemyLost:0.#})");

        ally.Health.Set(100, world.GameNow);
        enemy.Health.Set(100, world.GameNow);
        var allyHealBefore = ally.Health.At(world.GameNow);
        enemyBefore = enemy.Health.At(world.GameNow);
        lock (world.Sync) Combat.HealPlayer(enemy, enemy, 200, HitOrigin.Direct, T("SOUL_LINK").Id, world.GameNow);
        var enemyHeal = enemy.Health.At(world.GameNow) - enemyBefore;
        var allyHeal = ally.Health.At(world.GameNow) - allyHealBefore;
        Check(enemyHeal > 0 && Math.Abs(allyHeal - Combat.Rounded(enemyHeal * 0.5)) <= 1,
            $"enemy healing sends 50% to the linked ally ({enemyHeal:0.#} -> {allyHeal:0.#})");
    }

    private static void EnemyPair()
    {
        using var arena = new Arena(pvp: new ClusterPvp(PvpRule.PvpAllowed, PlayersAreLethal: false, WarningType: "yellow"));
        arena.Setup = c => c.Flag = Pvp.Red;
        var world = arena.World;
        var (_, _, caster) = arena.Join("Linker", new InventoryItem("T4_MAIN_SWORD"));
        var (_, _, a) = arena.Join("EnemyA", new InventoryItem("T4_MAIN_SWORD"));
        var (_, _, b) = arena.Join("EnemyB", new InventoryItem("T4_MAIN_SWORD"));
        (caster.Character.Flag, a.Character.Flag, b.Character.Flag) = (Pvp.Red, Pvp.Red, Pvp.Red);
        Link(arena, caster, a, "SOUL_LINK");
        Link(arena, caster, b, "SOUL_LINK_MULTISPELL2");
        a.Health.Set(a.Health.Max * 0.7f, world.GameNow);
        b.Health.Set(b.Health.Max * 0.7f, world.GameNow);
        var (beforeA, beforeB) = (a.Health.At(world.GameNow), b.Health.At(world.GameNow));
        var mob = arena.Spawn("T4_MOB_ROAMING_UNDEAD_GHOUL", new Vector2(2, 0));
        lock (world.Sync) Combat.DamagePlayer(mob, a, 200, EffectType.Physical, HitOrigin.Direct, -1, world.GameNow);
        var (lostA, lostB) = (beforeA - a.Health.At(world.GameNow), beforeB - b.Health.At(world.GameNow));
        Check(lostA > 0 && Math.Abs(lostB - Combat.Rounded(lostA * 0.5)) <= 1,
            $"two enemies send 50% after resistances as true damage ({lostA:0.#} -> {lostB:0.#})");
        a.Health.Set(100, world.GameNow);
        b.Health.Set(100, world.GameNow);
        beforeB = b.Health.At(world.GameNow);
        lock (world.Sync) Combat.HealPlayer(a, a, 200, HitOrigin.Direct, T("SOUL_LINK").Id, world.GameNow);
        Check(Math.Abs(b.Health.At(world.GameNow) - beforeB) < 0.01f, "two enemies do not transfer healing");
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
              + $"two updates add {b.Id}, {c.Id} ({Show(chainEvents.Where(e => e.Code is EventCodes.NewChainSpell or EventCodes.UpdateChainSpell))})");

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

    private static void DamagePolicies()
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
            SpellCasts.Execute(new SpellCasts.SpellContext(me, map, bonus, 1, 100, null, SpellMovement.PositionOf(me, world.GameNow), world.GameNow), bonus);
        Check(SpellEffects.DealtFactor(me, spell: true, EffectType.Magic, vsPlayer: false, world.GameNow) > 1.9
              && SpellEffects.DealtFactor(me, spell: true, EffectType.Magic, vsPlayer: false, world.GameNow, bonusDamageScaling: false) == 1,
              "the synthetic bonus doubles ordinary magic damage and is ignored with bonusDamageScaling false");

        lock (world.Sync) ally.Health.Set(ally.Health.Max * 0.2f, world.GameNow);
        var sacrifice = T("SACRIFICE_HEAL");
        var casterBefore = me.Health.At(world.GameNow);
        var allyBefore = ally.Health.At(world.GameNow);
        var mark = peer.Events.Count;
        lock (world.Sync)
            SpellCasts.Execute(new SpellCasts.SpellContext(me, map, sacrifice, 1, 100, ally, ally.PositionAt(DateTime.UtcNow), world.GameNow), sacrifice);
        var events = Since(peer, mark);
        var casterHit = events.FindIndex(e => e.Code == EventCodes.HealthUpdate && L(e.P, 0) == me.Id);
        var allyHit = events.FindIndex(e => e.Code == EventCodes.HealthUpdate && L(e.P, 0) == ally.Id);
        var casterLoss = casterBefore - me.Health.At(world.GameNow);
        var allyGain = ally.Health.At(world.GameNow) - allyBefore;
        var expectedLoss = Combat.Rounded(me.Health.Max * 0.15f);
        var expectedGain = Combat.Rounded(ally.Health.Max * 0.25f) * Combat.HealBonusFactor(me, world.GameNow) * SpellEffects.HealFactor(ally, world.GameNow);
        Check(Math.Abs(casterLoss - expectedLoss) <= 2
              && Math.Abs(allyGain - expectedGain) <= 2
              && casterHit >= 0 && allyHit > casterHit
              && events.Take(casterHit).Any(e => e.Code == EventCodes.CastHit && L(e.P, 0) == me.Id),
              $"SACRIFICE_HEAL: caster true damage {casterLoss:0.#} (want {expectedLoss:0.#}), ally heal {allyGain:0.#} (want {expectedGain:0.#}); "
              + $"caster HealthUpdate before ally ({Show(events.Where(e => e.Code is EventCodes.CastHit or EventCodes.HealthUpdate))})");

        var ghoul = arena.Spawn("T4_MOB_ROAMING_UNDEAD_GHOUL", new Vector2(4, 0));
        var punch = T("PUNCHCOMBO_EFFECT");
        var armor = Combat.ResistanceOf(ghoul, EffectType.Physical);
        var health = ghoul.Health.At(world.GameNow);
        lock (world.Sync) SpellCasts.Execute(Ctx(me, map, punch, ghoul, world), punch);
        var lost = health - ghoul.Health.At(world.GameNow);
        Check(armor < 0.99 && Math.Abs(lost - 150) <= 1,
              $"PUNCHCOMBO_EFFECT's ignorearmor damage is 150 on a {armor:0.###} resistance target (got {lost:0.#})");
    }

    private static void CarrierAuras()
    {
        using var arena = new Arena();
        var world = arena.World;
        var (_, _, me) = arena.Join("CarrierCaster", new InventoryItem("T4_MAIN_ARCANESTAFF"));
        var map = world.Maps.Find("0204")!;

        var meteorCarrier = arena.Spawn("T4_MOB_ROAMING_UNDEAD_GHOUL", new Vector2(5, 0));
        var meteorVictim = arena.Spawn("T4_MOB_ROAMING_UNDEAD_GHOUL", new Vector2(8, 0));
        var meteor = T("ARCANE_METEOR_EFFECT");
        var meteorAura = T("ARCANE_METEOR_AURA");
        lock (world.Sync) SpellCasts.Execute(Ctx(me, map, meteor, meteorCarrier, world), meteor);
        arena.Run(0.1);
        Check(meteorCarrier.Effects.Find(meteor.Id, me.Id) is not null
              && meteorVictim.Effects.Find(meteorAura.Id, me.Id) is { Subs.Length: > 0 },
              $"ARCANE_METEOR_EFFECT stays on its enemy carrier and applies ARCANE_METEOR_AURA to the nearby victim "
              + $"(carrier {meteorCarrier.Effects.Find(meteor.Id, me.Id) is not null}, victim {meteorVictim.Effects.Find(meteorAura.Id, me.Id) is not null})");
        meteorVictim.Motion.MoveTo(meteorCarrier.Position + new Vector2(20, 0), speed: 1000);
        arena.Run(0.1);
        Check(meteorVictim.Effects.Find(meteorAura.Id, me.Id) is null,
              "ARCANE_METEOR_AURA's removeonleave takes the aura off a target that leaves its carrier radius");

        var curseCarrier = arena.Spawn("T4_MOB_ROAMING_UNDEAD_GHOUL", new Vector2(-5, 0));
        var curseVictim = arena.Spawn("T4_MOB_ROAMING_UNDEAD_GHOUL", new Vector2(-8, 0));
        var curse = T("DYNAMIC_CURSE_PLATE");
        var slow = T("DYNAMIC_CURSE_PLATE_SLOW");
        lock (world.Sync) SpellCasts.Execute(Ctx(me, map, curse, curseCarrier, world), curse);
        arena.Run(0.1);
        Check(curseCarrier.Effects.Find(curse.Id, me.Id) is not null && curseVictim.Effects.Find(slow.Id, me.Id) is not null,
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
            SpellCasts.Execute(new SpellCasts.SpellContext(me, me.Map!, passive, 1, 100, null, SpellMovement.PositionOf(me, world.GameNow), world.GameNow), passive);
        lock (world.Sync) me.Health.Set(me.Health.Max * 0.1f, world.GameNow);
        var before = me.Health.At(world.GameNow);
        for (var i = 0; i < 10; i++) lock (world.Sync) Passives.OnHit(me, me.Health.Max * 10, HitOrigin.MeleeAutoAttack, world.GameNow);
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
                (second, why) = SpellCasts.Check(me, new int[14], 1, blink.Id, 0, me.PositionAt(DateTime.UtcNow) + new Vector2(5, 0),
                    2, world.GameNow);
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

    private static void AttributeSteal()
    {
        var config = new ServerConfig { JoinByCharacterId = true, PvpMode = PvpMode.Official };
        using var arena = new Arena(config: config, pvp: new ClusterPvp(PvpRule.PvpAllowed, PlayersAreLethal: false));
        var world = arena.World;
        arena.Setup = c => c.Flag = Pvp.Red;
        var (_, _, me) = arena.Join("Stealer", new InventoryItem("T4_MAIN_SWORD"));
        arena.Setup = c =>
        {
            c.Flag = Pvp.Red;
            c.Equipment[3] = new InventoryItem("T4_ARMOR_LEATHER_SET1");
        };
        var (_, victimPeer, victim) = arena.Join("LeatherTarget", new InventoryItem("T4_MAIN_SWORD"));
        arena.Setup = null;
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

        var curse = T("DYNAMIC_CURSE");
        var leather = T("DYNAMIC_CURSE_LEATHER_EFFECT");
        lock (world.Sync)
        {
            me.Health.Set(me.Health.Max * 0.2f, world.GameNow);
            victim.Health.Set(victim.Health.Max * 0.8f, world.GameNow);
        }
        mark = victimPeer.Events.Count;
        lock (world.Sync)
            SpellCasts.Execute(new SpellCasts.SpellContext(me, map, curse, 3, 100, victim, victim.PositionAt(DateTime.UtcNow), world.GameNow), curse);
        arena.Run(0.25);
        var leatherActive = victim.Effects.Find(leather.Id, me.Id) is not null;
        arena.Run(1.9);
        events = Since(victimPeer, mark);
        var dotLoss = -events.Where(e => e.Code == EventCodes.HealthUpdate && L(e.P, 0) == victim.Id
            && L(e.P, 6) == me.Id && L(e.P, 7) == leather.Id && F(e.P, 2) < 0).Sum(e => (double)F(e.P, 2));
        var updates = events.Where(e => e.Code == EventCodes.HealthUpdate && L(e.P, 6) == me.Id && L(e.P, 7) == leather.Id).ToList();
        var pairs = new List<(double Loss, double Heal)>();
        for (var i = 0; i + 1 < updates.Count; i++)
            if (F(updates[i].P, 2) < 0 && L(updates[i + 1].P, 0) == me.Id && F(updates[i + 1].P, 2) > 0)
                pairs.Add((-(double)F(updates[i].P, 2), (double)F(updates[i + 1].P, 2)));
        Check(leatherActive && dotLoss > 0 && dotLoss / 4 < 40 && pairs.Count >= 4
              && pairs.All(p => Math.Abs(p.Loss - p.Heal) <= 0.01),
              $"DYNAMIC_CURSE_LEATHER selects the leather DoT and steals each tick's mitigated loss ({dotLoss:0.#} total, raw 40/tick; "
              + $"{Show(events.Where(e => e.Code == EventCodes.HealthUpdate && L(e.P, 7) == leather.Id))})");
    }

    private static void FormsSlotsCleanse()
    {
        using var arena = new Arena();
        var world = arena.World;
        Check(Client.Transformations?.IdOf("PANTHER") == 2 && Client.Transformations.IdOf("BEAR") == 4
              && Client.Transformations.NameOf(4) == "BEAR"
              && Client.Transformations.SpellNameOf(2, 15) == "PANTHER_CLAWS"
              && Client.Transformations.SpellNameOf(2, 17) == "SHAPESHIFT_HUMAN"
              && Client.Transformations.SpellNameOf(4, 15) == "BEAR_GROUND_SMASH",
              "transformations.bin: PANTHER 2, BEAR 4 (after characters.bin's two Character ids)");
        var e = Client.Spells!.Template(Client.Spells.SlotsOf("T4_MAIN_FIRESTAFF")!.Active[2][0])!;
        var (_, peer, me) = arena.Join("Shifter", new InventoryItem("T4_MAIN_FIRESTAFF") { Active = [null, null, e.Name] });
        var map = world.Maps.Find("0204")!;
        var panther = T("SHAPESHIFT_PANTHER");
        var mark = peer.Events.Count;
        lock (world.Sync) SpellCasts.Execute(Ctx(me, map, panther, null, world), panther);
        var form = me.Effects.Find(panther.Id, me.Id);
        Check(form is { Subs: [{ Tag: "transformation", Active: true, DurationMs: 12000 }] }
              && Since(peer, mark).Any(e => e.Code == EventCodes.ActiveSpellEffectsUpdate && e.P[1] is short[] ids && ids.Contains(panther.Id))
              && Since(peer, mark).Any(e => e.Code == EventCodes.Transformation
                  && L(e.P, 1) == 2
                  && e.P.TryGetValue(3, out var progress) && progress is true
                  && (!e.P.TryGetValue(5, out var equipment) || Convert.ToInt32(equipment) == 0)),
              $"SHAPESHIFT_PANTHER: listed for 12 s and transformation 547 (PANTHER 2, main hand) sent (got {form}; {Show(Since(peer, mark))})");
        Check(SpellEffects.TransformationForNewObserver(me, world.GameNow) is { d64: 2, d65: 1f, d66: true, d67: false, d68: 0 },
              "a new observer gets the active PANTHER transformation");
        var wolf = arena.Spawn("T4_MOB_ROAMING_UNDEAD_GHOUL", new Vector2(2, 0));
        var claws = T("PANTHER_CLAWS");
        (PendingCast? Cast, CastRefusal Why) clawCheck;
        lock (world.Sync)
            clawCheck = SpellCasts.Check(me, [], 15, claws.Id, wolf.Id, default, 1, world.GameNow,
                grantedBy: Combat.SpellSource(me.Inventory, 0));
        Check(clawCheck is { Why: CastRefusal.None, Cast.Source.Template.Name: "T4_MAIN_FIRESTAFF", Cast.Slot: 15 },
              $"PANTHER_CLAWS casts from transformation slot 15 with the shapeshifter weapon as source (got {clawCheck})");
        var human = T("SHAPESHIFT_HUMAN");
        (PendingCast? Cast, CastRefusal Why) humanCheck;
        lock (world.Sync)
            humanCheck = SpellCasts.Check(me, [], 17, human.Id, 0, default, 2, world.GameNow,
                grantedBy: Combat.SpellSource(me.Inventory, 0));
        Check(humanCheck.Why == CastRefusal.None && humanCheck.Cast?.Slot == 17,
              "SHAPESHIFT_HUMAN casts from transformation slot 17");
        mark = peer.Events.Count;
        lock (world.Sync) SpellCasts.Execute(Ctx(me, map, human, null, world), human);
        Check(me.Effects.Find(panther.Id, me.Id) is null
              && Since(peer, mark).Any(e => e.Code == EventCodes.ActiveSpellEffectsUpdate && L(e.P, 0) == me.Id)
              && Since(peer, mark).Any(e => e.Code == EventCodes.TransformationEnd
                  && L(e.P, 1) == 2),
              "SHAPESHIFT_HUMAN removes the form and sends TransformationEnd 548");
        var bear = T("SHAPESHIFT_BEAR");
        mark = peer.Events.Count;
        lock (world.Sync) SpellCasts.Execute(Ctx(me, map, bear, null, world), bear);
        Check(me.Effects.Find(bear.Id, me.Id) is not null
              && Since(peer, mark).Any(e => e.Code == EventCodes.Transformation && L(e.P, 1) == 4),
              "SHAPESHIFT_BEAR sends transformation 547 with BEAR id 4");
        Check(SpellEffects.TransformationForNewObserver(me, world.GameNow) is { d64: 4, d68: 0 },
              "a new observer gets the active BEAR transformation");
        mark = peer.Events.Count;
        lock (world.Sync) SpellCasts.Execute(Ctx(me, map, human, null, world), human);
        Check(Since(peer, mark).Any(e => e.Code == EventCodes.TransformationEnd && L(e.P, 1) == 4),
              "SHAPESHIFT_HUMAN sends TransformationEnd 548 with BEAR id 4");
        mark = peer.Events.Count;
        lock (world.Sync) SpellCasts.Execute(Ctx(me, map, bear, null, world), bear);
        var timed = me.Effects.Find(bear.Id, me.Id);
        var bearMs = timed?.Subs.Where(s => s.Active).Select(s => s.DurationMs).DefaultIfEmpty(0).Max() ?? 0;
        arena.Run(bearMs / 1000.0 + 0.1);
        Check(me.Effects.Find(bear.Id, me.Id) is null
              && Since(peer, mark).Any(e => e.Code == EventCodes.TransformationEnd && L(e.P, 1) == 4),
              $"the end of the BEAR timer sends TransformationEnd 548 (before {timed}; after {Show(Since(peer, mark))})");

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
        lock (world.Sync) me.Combat.Multi[2] = new MultiSlot(T("SPEEDARCHER_KITE_MULTI_DASH"), kite, world.GameNow + SpellCasts.Seconds(8), true, 0);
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
        var rootDr = SpellEffects.Diminishing(world, me, "root", world.GameNow);
        Check(Math.Abs(dr - 0.3) < 1e-5 && rootDr == 0, $"CLEANSE: the stun DR level 0.8 → 0.3, no root DR (got stun {dr}, root {rootDr})");

        mark = peer.Events.Count;
        lock (world.Sync) SpellCasts.Execute(Ctx(me, map, bear, null, world), bear);
        Check(Since(peer, mark).Any(e => e.Code == EventCodes.Transformation && L(e.P, 1) == 4),
              "a knocked-down test starts with the BEAR transformation");
        mark = peer.Events.Count;
        lock (world.Sync) Knockdown.Start(me, me.Id, "@self", world.GameNow);
        Check(me.Effects.Find(bear.Id, me.Id) is null
              && Since(peer, mark).Any(e => e.Code == EventCodes.TransformationEnd && L(e.P, 1) == 4),
              "a knockdown sends TransformationEnd 548 with BEAR id 4");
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

    private static void ShapeshifterFerocity()
    {
        using var arena = new Arena();
        var world = arena.World;
        var weapon = new InventoryItem("T5_2H_SHAPESHIFTER_SET1")
        {
            Active = ["SHAPE_Q_DAMAGE_AND_SHIELD", "SHAPE_W_DAMAGE_AOE", "SHAPESHIFT_PANTHER"],
            Passive = ["PASSIVE_SHAPESHIFT_ATTACK_BUFF"],
        };
        var (_, _, me) = arena.Join("Ferocity", weapon);
        var map = world.Maps.Find("0204")!;
        var wolf = arena.Spawn("T4_MOB_ROAMING_UNDEAD_GHOUL", new Vector2(2, 0));
        var q = T("SHAPE_Q_DAMAGE_AND_SHIELD");
        var w = T("SHAPE_W_DAMAGE_AOE");
        var stack = T("SHAPE_FEROCITY_STACK");
        var panther = T("SHAPESHIFT_PANTHER");
        var transformBuff = T("SHAPESHIFT_BUFF_TRANSFORM_EFFECT");

        lock (world.Sync)
            SpellCasts.Execute(new SpellCasts.SpellContext(me, map, q, 1, 100, wolf, wolf.Position, world.GameNow), q);
        var afterQ = me.Effects.Find(stack.Id, me.Id)?.Stacks ?? 0;
        Check(afterQ > 0,
              $"SHAPE_Q_DAMAGE_AND_SHIELD's onSuccessfullHit event adds SHAPE_FEROCITY_STACK (got {string.Join(", ", me.Effects.Spells.Select(s => $"{s.Spell.Name} x{s.Stacks}"))})");

        lock (world.Sync)
            SpellCasts.Execute(new SpellCasts.SpellContext(me, map, w, 2, 100, wolf, wolf.Position, world.GameNow), w);
        arena.Run(0.5);
        var afterW = me.Effects.Find(stack.Id, me.Id)?.Stacks ?? 0;
        Check(afterW > afterQ, "SHAPE_W_DAMAGE_AOE's onSuccessfullHit event adds more SHAPE_FEROCITY_STACK");

        for (var i = afterW; i < 5; i++)
            lock (world.Sync)
                SpellCasts.Execute(new SpellCasts.SpellContext(me, map, q, (byte)(3 + i), 100, wolf, wolf.Position, world.GameNow), q);
        var beforeMax = me.Health.Max;
        PendingCast? transform;
        lock (world.Sync)
            (transform, _) = SpellCasts.Check(me, [q.Id, w.Id, panther.Id], 2, panther.Id, 0, default, 7, world.GameNow);
        if (transform is null) throw new Exception("the ferocity transformation cast was refused");
        lock (world.Sync) SpellCasts.Start(me, transform);
        arena.Run(0.1);

        Check(me.Effects.Find(stack.Id, me.Id) is { Stacks: 5 }
              && me.Effects.Find(transformBuff.Id, me.Id) is { Stacks: 5 }
              && me.Health.Max > beforeMax,
              $"five pre-transform stacks survive and add five SHAPESHIFT_BUFF_TRANSFORM_EFFECT stacks (HP {beforeMax} -> {me.Health.Max})");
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
        var (_, _, me) = arena.Join("BearW", weapon);
        var map = world.Maps.Find("0204")!;
        var bear = T("SHAPESHIFT_BEAR");
        var w = T("BEAR_DASH_THROUGH");
        var w2 = T("BEAR_ROAR");
        lock (world.Sync) SpellCasts.Execute(new SpellCasts.SpellContext(me, map, bear, 1, 100, me,
            me.PositionAt(DateTime.UtcNow), world.GameNow), bear);
        var slots = new int[14];

        PendingCast FirstW()
        {
            PendingCast? cast;
            CastRefusal why;
            lock (world.Sync)
                (cast, why) = SpellCasts.Check(me, slots, 16, w.Id, 0, me.PositionAt(DateTime.UtcNow) + new Vector2(10, 0),
                    2, world.GameNow);
            return cast ?? throw new Exception($"the bear W was refused: {why}");
        }

        lock (world.Sync) SpellCasts.Start(me, FirstW());
        arena.Run(0.4);
        Check(me.Combat.Multi.TryGetValue(16, out var multi) && multi.Spell == w2 && multi.Holder == w
              && Math.Abs(multi.TimeoutCooldown - 7) < 0.001,
              "the bear W starts BEAR_ROAR's 8 s multispell window with its 7 s timeout cooldown");
        CastRefusal holder;
        lock (world.Sync)
            (_, holder) = SpellCasts.Check(me, slots, 16, w.Id, 0, me.PositionAt(DateTime.UtcNow) + new Vector2(10, 0),
                3, world.GameNow);
        Check(holder == CastRefusal.NotInSlot, "the holder W cannot be recast while the W2 multispell window runs");

        arena.Run(8.1);
        Check(!me.Combat.Multi.ContainsKey(16) && me.Combat.Cooldowns.TryGetValue(w.Id, out var timedOut)
              && timedOut > world.GameNow + TimeSpan.FromSeconds(6).Ticks,
              "an unused W2 window expires into the authored 7 s cooldown on the holder W");
        arena.Run(7.1);

        lock (world.Sync) SpellCasts.Start(me, FirstW());
        arena.Run(0.4);
        PendingCast? followUp;
        CastRefusal followWhy;
        lock (world.Sync)
            (followUp, followWhy) = SpellCasts.Check(me, slots, 16, w2.Id, 0, me.PositionAt(DateTime.UtcNow),
                4, world.GameNow);
        if (followUp is null) throw new Exception($"the bear W2 was refused: {followWhy}");
        lock (world.Sync) SpellCasts.Start(me, followUp);
        arena.Run(0.7);
        Check(!me.Combat.Multi.ContainsKey(16) && me.Combat.Cooldowns.TryGetValue(w2.Id, out var roarReady)
              && me.Combat.Cooldowns.TryGetValue(w.Id, out var holderReady) && holderReady >= roarReady,
              "casting W2 closes its window and carries W2's recast onto the returned holder W");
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
