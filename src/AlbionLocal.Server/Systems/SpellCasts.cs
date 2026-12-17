using System.Globalization;
using System.Numerics;
using System.Xml.Linq;
using AlbionLocal.Photon;
using AlbionLocal.Server.Data;
using AlbionLocal.Server.Entities;
using AlbionLocal.Server.Protocol;

namespace AlbionLocal.Server.Systems;

/// <summary>Why a cast or auto-attack is refused (logged; the code the client gets is in the handler).</summary>
public enum CastRefusal
{
    None,
    NoSpell,
    NotInSlot,
    NoTarget,
    OutOfRange,
    Cooldown,
    NoEnergy,
    KnockedDown,
    Stunned,
    Silenced,

    /// <summary>An enemy spell at a unit that is not Hostile to the caster (stageJ pvp-spells SPEC §2.4).</summary>
    NotHostile,

    /// <summary>A friendly spell at a unit that is not the caster's Friend (a Hostile player, a mob, a stranger under Pvp:FriendlySpells).</summary>
    NotFriend,

    /// <summary>A friendly spell at or from a duelist under Pvp:DuelIsolation.</summary>
    InDuel,

    /// <summary>A spell with usableincombat="false" (OUTOFCOMBATHEAL) while the caster is in combat (stageM bots).</summary>
    InCombat,

    /// <summary>A spell with silvercosts the caster cannot pay (the noble robes' "Make it Rain"; stageR spell-effects).</summary>
    NoSilver,

    /// <summary>A multispell window elsewhere blocks the slot (blockspellslots: AIR_RAID, the gliding boots; spell-check SPEC §2.13).</summary>
    SlotBlocked,

    /// <summary>The charges its spellchargesspell must have are not there (AIR_RAID_BOLTS; spell-check SPEC §2.14).</summary>
    NoCharges,

    /// <summary>The equipment's slots in a shapeshifter form or polymorphed, a form's out of it (<see cref="Shapes.OutOfReach"/>; spell-check SPEC §2.29).</summary>
    Transformed,
}

/// <summary>
/// A player's auto-attacks and spells (stage 5b, analysis/work/stage5/SPEC.md §5b.1-§5b.4; ARCHITECTURE.md §6.4): the swing
/// of an AttackStart, the start, end and hit of a CastStart with its events to the caster and the observers, and the
/// effect tree of spells.xml run tag by tag at the hit (<see cref="Execute"/>). Every timed step is a map timer at the
/// GameTimeStamp the client predicted (<see cref="World.ClockAt"/>). Effects run: directattributechange on health and
/// energy (single target origin 2, with effectarearadius origin 3 on every enemy in the radius; changetype relativemax,
/// relativecurrent, relativemissing, absolute), attributechangeovertime (origin 5, its ticks at initialinterval and every
/// interval, × the stacks of its entry), applyspell and pulsingspell (the named spell on the effect's target, now or per
/// pulse), and since stageD (analysis/work/stageD/effects/SPEC.md §1-§3, batch 1 part A) every timed sub-effect a spell
/// leaves on its target as an entry of the target's list (<see cref="SpellEffects"/>, ActiveSpellEffectsUpdate 11 before the
/// hit's CastHit and HealthUpdate): buffovertime, spellimmunity (a blocked spell: CastHit hit type 2), cceffectimmunity,
/// dummy, invincibility, stun, root, silence, cannotattack; removeactivespell and removeactiveeffects; nop as a no-op. Part B
/// (§3.4, §3.5, §4, §5, §7 step 9): spelleffectarea (<see cref="SpellAreas"/>), dash, knockback, pull and forcedmovement
/// (<see cref="SpellMovement"/>), damageshield, aura, applyeffectoneventactive, nothittablebyothers and notselectable, and the
/// channel of a spell that has one (<see cref="EndChannel"/>). Conditions: not/and/or, IfTargetRange, IfTargetType, IfChance,
/// IfSpellActive, IfSpellCategoryActive, IfSpellEffectActive, IfConsumeCharges (takes the charges), IfOwnLoadPercent (
/// the carried load in %, Systems.Passives), IfOwnEnergyPercentage, IfOwnHealthPercentage, Event (a trigger: true); every other If* is
/// false. StageD effects batch 2/3 (SPEC §7, SpellCasts.Extra.cs): multispell, teleport, resetcooldowns, the threat effects, interruptcast,
/// spawnmob, removespelleffectareasinarea, generateloot, and the worn items' passives (<see cref="Passives"/>). Every other tag is a no-op
/// logged once with its count in spells.xml. StageD consumables (analysis/work/stageD/consumables/SPEC.md): the potion and food
/// slots (12/13, <see cref="Consumables"/>), the leading removals of a spell before its listing, the consumable hit order
/// (<see cref="ExecuteFirst"/>) and the tome, focus and silver tags. Toggles (togglespell): on until TerminateToggleSpell or their
/// effects run out, the cooldown from their end (<see cref="EndToggle"/>). Touched only under <see cref="World.Sync"/>.
/// </summary>
public static partial class SpellCasts
{
    /// <summary>How early a swing or cast may come before its interval or cooldown ends: the client predicts (SPEC §5b.1, §5b.5).</summary>
    public static readonly TimeSpan Early = TimeSpan.FromMilliseconds(150);

    /// <summary>The range tolerance on top of attackrange or castrange (SPEC §5b.1).</summary>
    public const float RangeTolerance = 1;

    /// <summary>How far a request's key 0 may lie in the past: start = clamp(key 0, now − 1 s, now) (SPEC §5b.1).</summary>
    public static readonly TimeSpan StartWindow = TimeSpan.FromSeconds(1);

    /// <summary>CastFinished key 6 without cooldown reduction (an official value too, §9 Q18).</summary>
    public const float CooldownFactor = 1f;

    /// <summary>
    /// CastFinished key 6 and the cooldown factor of a cast of <paramref name="p"/>: 1 / the rate its cooldowns run at now
    /// (<see cref="CooldownRateOf"/>); 1 without buffs and such items. Recorded: 0.9255533 with a T4 Mistcaller of item power 860.9, 0.95 with
    /// PASSIVE_ARMOR_CD_REDUCTION, 0.9512196 with two of PASSIVE_CD_REDUCTION (spell-check SPEC §2.24).
    /// </summary>
    public static float CooldownFactorOf(Player p) =>
        (float)(CooldownFactor / (p.Combat.CooldownRate > 0 ? p.Combat.CooldownRate : CooldownRateOf(p, p.World.GameNow)));

    /// <summary>How fast the cooldowns of <paramref name="p"/> run: its magiccooldownreduction (<see cref="Combat.Haste"/>) × (1 + Σ magiccooldownratemodifier).</summary>
    public static double CooldownRateOf(Player p, long now) =>
        Combat.Haste(p, "magiccooldownreduction", now) * (p.Effects.Idle ? 1 : Math.Max(0.01, 1 + p.Effects.Sum("magiccooldownratemodifier", now)));

    /// <summary>
    /// The cooldown in seconds <paramref name="spell"/> of <paramref name="source"/> starts, before the cooldown factor: recastdelay (or, after an
    /// interruption, recastdelayafterinterrupt when it has one) + itempowerrecastdelaymodifier × item power / 100, as the client works it
    /// out for its slot (ctp.af 0x18099b5e0; spell-check SPEC §2.11).
    /// </summary>
    public static double RecastOf(Player p, SpellTemplate spell, Item? source, bool interrupted = false)
    {
        double recast = interrupted && spell.RecastAfterInterrupt is { } after ? after : spell.RecastDelay;
        if (spell.RecastPerItemPower != 0 && source is not null) recast += spell.RecastPerItemPower * Combat.ItemPower(p, source) / 100;
        return Math.Max(0, recast);
    }

    /// <summary>The cooldown of spell <paramref name="id"/> ends at <paramref name="end"/>, or later when it already does (a48.u 0x1808f2330).</summary>
    private static void Cooldown(Player p, short id, long end, long span)
    {
        if (end <= p.Combat.Cooldowns.GetValueOrDefault(id)) return;
        p.Combat.Cooldowns[id] = end;
        p.Combat.CooldownSpans[id] = span;
    }

    /// <summary>The effect tags <see cref="Execute"/> runs, or skips on purpose (client-side: nop).</summary>
    public static readonly IReadOnlySet<string> Supported = new HashSet<string>(StringComparer.Ordinal)
    {
        "directattributechange", "attributechangeovertime", "applyspell", "pulsingspell", "dash", "nop", "dummy", "buffovertime",
        "spellimmunity", "cceffectimmunity", "invincibility", "stun", "root", "silence", "cannotattack", "removeactivespell",
        "removeactiveeffects",
        // Part B (stageD effects SPEC §3.4, §3.5, §4, §5).
        "spelleffectarea", "knockback", "pull", "forcedmovement", "damageshield", "aura", "applyeffectoneventactive", "nothittablebyothers",
        "notselectable",
        // StageD consumables (SPEC §4.3): what the items used from the inventory do.
        "adddestinyboardpvefame", "awardcraftingfocus", "awardsilver",
        // StageD mounts: DISMOUNTED's PvP flag, listed only (no PvP). castspellaftermoving is left out of the report's count: it runs
        // only in a mounted buff (Systems.Mounts.Update), not in the other spells that have it (AXE_CHARGE_CONDITION, …).
        "cannotattackplayers",
        // StageD effects batch 2 (SPEC §7): the passives of the worn items (Systems.Passives), the trigger, threat and slot effects.
        "buff", "applyeffectoneventpassive", "pulsingspellpassive", "healonhitpassive", "dummypassive", "healonhit", "reflectdamageactive",
        "clamphitpoints", "invisibility", "cannotreceivehealing", "multispell", "teleport", "resetcooldowns", "changeaggro",
        "maketargettopthreat", "matchhighestthreatlevel", "interruptcast",
        // Batch 3: summons, the carry load, loot items and chests, gathering yield, removing areas.
        "spawnmob", "weightbonus", "generateloot", "resourcegatheringbuff", "resourcegatheringbuffovertime", "removespelleffectareasinarea",
        "nothittable", // listed since part B (SpellEffects.NotHittable), not counted before
        // Batch 3, the rest that acts in a fight: the shapeshifter forms and their end, casts nothing interrupts, the mob buffs and threat,
        // chains, random picks, the slot and cooldown effects, removing areas, the diminishing returns, the timed carry load.
        "portalrestriction", "transformation", "endtransformation", "notinterruptible", "cannotaggro", "gainenergyondamage", "mobdamagemodifier",
        "mobhealthmodifier", "weightbonusovertime", "removespelleffectareasoftarget", "removespelleffectareasaffectingtarget", "chainspell",
        "cancelmultispell", "applyrandomspell", "setcrowdcontroldiminishingreturns", "terminatetogglespells", "setcooldowns", "removefromthreatlist",
        // StageN revive: the holy resurrection's offer (Systems.Revive.Offer).
        "resurrect",
        // StageN spells-bosses: learning point books (Consumables.Award ran them only in name), the gathering tomes, the fish food's
        // fishing fame, the repair kits, the fame buffs (Combat.Kill: FameBuff).
        "awardlearningpoints", "adddestinyboardgatheringfame", "adddestinyboardfishingfame", "repairequipment", "mobfamebycategoryovertime",
        // StageN spells2: the stored targets of the multispell follow-ups, and two tags run outside this list all along: a dungeon map's
        // activaterandomdungeon (Execute, Consumables) and castspellaftermoving (the mounts' speed buff, Systems.Mounts.Update).
        "storetargets", "removestoredtargets", "activaterandomdungeon", "castspellaftermoving",
        // StageR spell-effects (analysis/work/stageR/spell-effects/SPEC.md): the watchers (Systems.SpellWatchers), the blocks the server
        // checks, the client's transparency, the mount and dungeon effects of this executor (SpellCasts.Kinds.cs), and the tags of the
        // spells their own systems cast (OwnSystems).
        "castspellafterdistancemoved", "targetsinarea", "removeeffectoneventactive", "cannotuseobject", "cannotlootplayers", "transparency",
        "dismount", "escapedungeon", "useobject", "findtrack", "coupdegrace", "revivefrombleedout", "changeflagging",
        // StageR spell-effects, second round (SPEC §2.4): the kill-emote charges and lore scrolls (Consumables.Award, run since stageR
        // kill-vanity and lore but not counted), standings and challenge objectives, the silver throw, the carriables' effects (the carry
        // buffs' tracking and storage listed), the hideout debuffs (Systems.Hideouts), the zerg debuff's flag, the summons' move order, and the
        // fire dragons' own kinds (Systems.MobCasts.Kinds, AI.AggressiveAI's teleport home).
        "addvanityconsumablecharges", "claimloresnippet", "awardstanding", "triggerpvpchallenge", "silverspawn", "setcarriable",
        "dropcarriableobject", "playertracking", "storage", "cannotuseexit", "cannotenterhideout", "enterobjecttimeoverride",
        "useamplifiedzergdebuff", "settargetforcasterownedmobs", "turn", "teleporttohome", "killmob", "hideharvestable", "destroybuilding",
        // Community pull requests #54, #55 and #57: the premium items' days (Premium.GrantDays), IMMUNEAREA_SEA's marker pair
        // (SpellEffects.OnlyFromMarker), the cheat spells' movefreely (listed only), LEAVE_ISLAND, the cluster queue's notice (this server
        // has no queue), the mounted Journey Back's teleport (Systems.TownPortals) and SOUL_LINK's link (Systems.SoulLinks).
        "awardpremiumdays", "marker", "targetableonlyfrommarker", "movefreely", "leaveisland", "smartclusterqueuejoin",
        "townportal", "link",
    };

    /// <summary>
    /// The tags <see cref="Execute"/> takes as no-ops on purpose, logged once (the start-up report counts them apart): the avatar and
    /// vanity unlocks of the season rewards and skins. TODO: the account's unlocks (avatars, avatar rings, mount skins) once they are kept.
    /// </summary>
    public static readonly IReadOnlySet<string> NoOps = new HashSet<string>(StringComparer.Ordinal) { "unlockavatar", "unlockvanityunlock" };

    /// <summary>A request's start: its key 0 clamped to [now − 1 s, now].</summary>
    public static long StartOf(World world, long requested)
    {
        var now = world.GameNow;
        return Math.Clamp(requested, now - StartWindow.Ticks, now);
    }

    /// <summary>Runs <paramref name="action"/> at GameTimeStamp <paramref name="ticks"/>: now when that has come, else by a map timer.</summary>
    public static void At(World world, Map map, long ticks, Action action)
    {
        if (ticks <= world.GameNow) action();
        else map.Timers.At(world.ClockAt(ticks), action);
    }

    // ---- auto-attack (AttackStart) ----

    /// <summary>
    /// An accepted AttackStart (op 23) of <paramref name="p"/> on <paramref name="target"/>, combo index <paramref name="combo"/>,
    /// started at <paramref name="start"/>: Attack (13) to the players who see the attacker (never to itself: it predicts)
    /// {0 attacker, 1 start, 2 target, 3 type (1 melee, 2 ranged, 4 magic), 4 start + attackdamagetime × the weapon's
    /// attackdamagetimefactor × its series' (<see cref="AttackSeries"/>), 5 the impact (+ the projectile's flight for ranged and magic), 6 the combo index}, the attacker
    /// in combat, and at the impact the damage: attackdamage × attackdamageprogression^(IP/100) × the combo factor × the
    /// mob's resistance, HealthUpdate {5: 0 melee, 1 ranged/magic; 7: -1} stamped at the impact.
    /// </summary>
    public static void Swing(Player p, Mob target, byte combo, long start)
    {
        var world = p.World;
        var map = p.Map!;
        var weapon = Combat.WeaponOf(p);
        var damageTime = (world.GameData?.AttackDamageTimes.GetValueOrDefault(weapon.Type) ?? 0.25) * weapon.DamageTimeFactor * weapon.Step(combo).DamageTime;
        var damageAt = start + Seconds(damageTime);
        var flight = weapon.Type == "melee" ? 0 : Vector2.Distance(p.PositionAt(DateTime.UtcNow), target.Position) / (weapon.ProjectileSpeed ?? world.Combat.AutoAttackProjectileSpeed);
        var impact = damageAt + Seconds(flight);
        p.Combat.LastSwing = start;
        p.Combat.LastCombo = combo;
        p.SendToObservers(new AttackEvent
        {
            ddn = p.Id, bs0 = start, bs1 = target.Id, bs2 = weapon.AttackType, bs3 = damageAt, bs4 = impact, Extra = new() { [6] = combo },
        });
        FightWear.Attacked(p);
        SpellEffects.Trigger(p, "AutoAttackStart", target, start);
        if (!target.Immune) Combat.EnterCombat(p, target); // a mob running home (spell immunity, 5d) does not fight: no combat with it
        var raw = (weapon.Progression is { } prog ? Combat.AutoAttack(weapon.Damage, prog.AttackDamage, weapon.ItemPower) : weapon.Damage)
            * SpellEffects.DealtFactor(p, spell: false, weapon.Effect, vsPlayer: false, world.GameNow);
        var factor = world.Combat.Combo(weapon.Item?.Template.Name, combo) ?? weapon.Step(combo).Damage;
        At(world, map, impact, () =>
        {
            if (p.Map != map || p.Combat.Down is not null) return; // knocked down meanwhile (5e): the swing is lost
            SpellEffects.Trigger(p, "AutoAttack", target, impact);
            Combat.Damage(p, target, raw * factor * Combat.ResistanceOf(target, weapon.Effect), weapon.Effect, weapon.Origin, -1, impact);
        });
    }

    /// <summary>
    /// From the player's last swing to its next one: 1 / (attackspeed × (1 + Σ attackspeedbonus) × that swing's attackspeedfactor)
    /// (the buffs' and the worn items' own, a torch's; T4_MAIN_FIRESTAFF 1.35 × 1.2 → 0.617 s after the first two, × 0.6 → 1.235 s after the third; recorded 0.625 and 1.237).
    /// </summary>
    public static long SwingInterval(Player p)
    {
        var weapon = Combat.WeaponOf(p);
        return Seconds(1 / Math.Max(0.01, weapon.Speed * Math.Max(0.01, 1 + p.Effects.Sum("attackspeedbonus", p.World.GameNow) + Combat.Worn(p, "attackspeedbonus")) * weapon.Step(p.Combat.LastCombo).Speed));
    }

    /// <summary>What the client's own chain time may run over (the request's way, its frame).</summary>
    private const double ChainSlack = 0.5;

    /// <summary>The combo index that follows the player's last swing at <paramref name="start"/>: the next of its weapon's series within attackchaintime, else 0.</summary>
    public static byte NextCombo(Player p, long start, double slack = 0) =>
        Combat.WeaponOf(p).Series is { Steps.Count: > 1 } s && p.Combat.LastSwing != 0 && start - p.Combat.LastSwing <= Seconds(s.ChainSeconds + slack)
            ? (byte)((p.Combat.LastCombo + 1) % s.Steps.Count) : (byte)0;

    /// <summary>
    /// The combo index an AttackStart may have: the client's own when its weapon has no series, when it starts one anew (0) or when it is the
    /// next one, else 0 (a request that skips ahead to the strong last swing).
    /// </summary>
    public static byte ComboOf(Player p, byte requested, long start) =>
        requested == 0 || Combat.WeaponOf(p).Series is null || requested == NextCombo(p, start, ChainSlack) ? requested : (byte)0;

    // ---- casts (CastStart) ----

    /// <summary>
    /// The checks of a CastStart (SPEC §5b.1, in this order, after "the caster is alive": not knocked down, 5e): the spell
    /// is known and active and is in CharacterSpellSlot <paramref name="slot"/> (the stage-1 spell choice); the target (key 5,
    /// <see cref="CastTarget"/>) or the aim point (ground spells) is within castrange + 1 m (adjustgroundtargettorange: pulled in to it) and not
    /// within castrangemin (a ground point goes out to it, as the client's own cwc.u 0x1809d7720 does; spell-check SPEC §2.12); the slot's cooldown
    /// has run out (150 ms early allowed); the energy is there. Since stageD not stunned unless the spell is castablewhenstunned (the cleanses, HOLYTOUCH; stageJ
    /// pvp-spells phase 0), and not silenced unless it is castablewhensilenced; not in combat (a bot: in a fight) when it is
    /// usableincombat="false" (stageM bots: OUTOFCOMBATHEAL); the cast time is castingtime / its
    /// magiccasttimereduction (<see cref="Combat.Haste"/>; −0.2 makes 400 ms 480, recorded).
    /// <paramref name="mount"/>: the ridden mount item when <paramref name="slots"/> is its spell-slot layout (a mount spell,
    /// <see cref="Mounts.SpellSlots"/>): it grants the spell (ability power, energy) instead of the equipment in that slot.
    /// <paramref name="grantedBy"/>: the worn item an extra-slot spell comes from (<see cref="ExtraBars"/>; null for a module's override: the
    /// Returns the cast to start, or the refusal.
    /// </summary>
    public static (PendingCast? Cast, CastRefusal Why) Check(Player p, int[] slots, byte slot, int spellId, long targetId, Vector2 aim, byte counter, long start,
        Item? mount = null, Vector2? place = null)
    {
        var world = p.World;
        if (p.Combat.Down is not null) return (null, CastRefusal.KnockedDown);
        if (world.Spells?.Template(spellId) is not { Kind: "activespell" or "togglespell" } spell) return (null, CastRefusal.NoSpell);
        if (!spell.CastableWhenStunned && SpellEffects.Stunned(p, start)) return (null, CastRefusal.Stunned);
        if (!spell.CastableWhenSilenced && SpellEffects.Silenced(p, start)) return (null, CastRefusal.Silenced);
        if (!spell.UsableInCombat && (p.Combat.InCombat || p.Bot is { Fight.Active: true })) return (null, CastRefusal.InCombat);
        if (mount is null && Shapes.OutOfReach(p, slot)) return (null, CastRefusal.Transformed);
        Lapse(p, start);
        if (SlotSpell(p, slots, slot, start) != spellId && !MultiAllows(p, slot, spellId, start)) return (null, CastRefusal.NotInSlot);
        if (p.Combat.Multi.Any(m => m.Key != slot && m.Value.Blocks(slot) && start <= m.Value.End)) return (null, CastRefusal.SlotBlocked);
        if (spell.ChargesRequired > 0 && Charges(p, spell, start) < spell.ChargesRequired) return (null, CastRefusal.NoCharges);
        var own = slot < slots.Length && slots[slot] > 0 ? (short)slots[slot] : spell.Id;
        var here = p.IsBot ? SpellMovement.PositionOf(p, start) : p.PositionAt(DateTime.UtcNow); // a bot's samples are on the game clock (phase 4)
        IUnit? target = null;
        var point = here;
        var cls = SpellTargets.Parse(spell.Target);
        if (cls == SpellTargets.Cls.Ground)
        {
            // positionthenrotation: the range counts to the place picked first, the aim only turns it (cwc.u 0x1809d7720; spell-check SPEC §2.16).
            point = spell.PlacedThenTurned ? place ?? aim : aim;
            var d = Vector2.Distance(here, point);
            var far = d > spell.CastRange + RangeTolerance;
            if (far && !spell.AdjustGroundTargetToRange) return (null, CastRefusal.OutOfRange);
            if (far || d < spell.CastRangeMin && d > 0.01f) point = here + (point - here) * ((far ? spell.CastRange : spell.CastRangeMin) / d);
        }
        else if (cls == SpellTargets.Cls.StoredTarget)
        {
            if (Stored(p, spell, start) is not { } stored) return (null, CastRefusal.NoTarget); // gone: the orb burst at a wall
            // StageN spells2: the newest stored target of its tag (a unit, or a point such as AFTER_IMAGE's image), within castrange + 1 m; a spell
            // with castrange 0 goes wherever it is (ICE_SCULPTURE_EXPLODE: the sculpture is cast up to 12 m away; spell-check SPEC §2.33).
            target = stored.Unit;
            point = stored.At(start);
            if (spell.CastRange > 0 && Vector2.Distance(here, point) > spell.CastRange + RangeTolerance + (stored.Unit is Mob sm ? sm.Template.TargetRadius : 0)) return (null, CastRefusal.OutOfRange);
        }
        else if (SpellTargets.NamesTarget(cls))
        {
            var (unit, why) = CastTarget(p, spell, cls, targetId, here, start);
            if (why != CastRefusal.None) return (null, why);
            target = unit;
            if (unit is not null) point = SpellMovement.PositionOf(unit, start);
        }
        if (p.Combat.Cooldowns.TryGetValue(own, out var ready) && start < ready - Early.Ticks) return (null, CastRefusal.Cooldown);
        // The potion and food slots keep their own cooldown (stageD consumables SPEC §2.2): a swapped potion does not skip it.
        if (p.Combat.SlotCooldowns.TryGetValue(slot, out var slotReady) && start < slotReady.End - Early.Ticks) return (null, CastRefusal.Cooldown);
        var source = mount ?? Combat.SpellSource(p.Inventory, slot);
        var cost = Combat.EnergyCost(p, spell, source);
        if (p.Energy.At(start) < cost) return (null, CastRefusal.NoEnergy);
        if (spell.SilverCosts > 0 && p.Character.Silver < spell.SilverCosts * 10000) return (null, CastRefusal.NoSilver); // stageR: silvercosts
        var castTime = spell.IgnoresCastTimeBonus ? spell.CastingTime : spell.CastingTime / Combat.Haste(p, "magiccasttimereduction", start); // stageD SPEC §3.1 correction
        var end = start + Seconds(castTime);
        var cast = new PendingCast(spell, slot, counter, source, Combat.AbilityPowerOf(p, source), target, point, start, end, cost)
            { CcAbilityPower = Combat.CcAbilityPowerOf(p, source), MountSpell = mount is not null, Base = own };
        return (spell.PlacedThenTurned ? Turned(cast, here, place is null ? null : aim, p.Facing) : cast, CastRefusal.None);
    }

    /// <summary>
    /// A positionthenrotation cast: its <see cref="PendingCast.Place"/> is the point in range, its aim the second one the player picked; without
    /// one (a bot) it goes on the way the caster looks at the place.
    /// </summary>
    private static PendingCast Turned(PendingCast cast, Vector2 here, Vector2? aim, float facing)
    {
        var place = cast.Aim;
        if (aim is { } picked && Vector2.Distance(place, picked) > 0.01f) return cast with { Place = place, Aim = picked };
        var way = Vector2.Distance(here, place) > 0.01f ? Vector2.Normalize(place - here) : SpellMovement.Facing(facing);
        return cast with { Place = place, Aim = place + way };
    }

    /// <summary>
    /// The target of a CastStart whose class names one (stageJ pvp-spells SPEC §2.4; <see cref="SpellTargets.NamesTarget"/>): key 5 = 0 or
    /// the caster's own id is the caster (null), refused when the class does not take it (FriendOther, Other, Enemy); another player
    /// (a bot too) must be in view, match the class (<see cref="SpellTargets.Cast"/>: a Friend for a friendly spell, Hostile for an enemy one,
    /// phase 2: the auto-attacks' <see cref="Pvp.Refusal"/> under Pvp:Spells, refused as NotHostile) and stand within castrange + 1 m edge to
    /// edge; a mob must be known, attackable, match the class (a friendly spell on a
    /// hostile mob is refused) and be within reach. Anything else: no target.
    /// </summary>
    private static (IUnit? Target, CastRefusal Why) CastTarget(Player p, SpellTemplate spell, SpellTargets.Cls cls, long id, Vector2 here, long now)
    {
        if (id == 0 || id == p.Id) return (null, SpellTargets.Cast(cls, SpellTargets.Of(p, p, now)) ? CastRefusal.None : CastRefusal.NoTarget);
        var map = p.Map!;
        if (map.FindPlayer(id) is { } q)
        {
            // A companion sees no other bot (it has no client), nor does a world bot (bot support roles: a healer's group mates).
            if (!p.Observers.Contains(q) && !((p.IsCompanion || p.IsBot && q.IsBot) && q.Map == p.Map)) return (null, CastRefusal.NoTarget);
            var facts = SpellTargets.Of(p, q, now);
            if (!SpellTargets.Cast(cls, facts))
                return (null, Enemy(cls) ? CastRefusal.NotHostile
                    : p.World.Config.PvpDuelIsolation && (p.World.Duels.Of(p) is not null || p.World.Duels.Of(q) is not null) ? CastRefusal.InDuel : CastRefusal.NotFriend);
            return InRange(spell, Pvp.EdgeDistance(p, here, q)) ? (q, CastRefusal.None) : (null, CastRefusal.OutOfRange);
        }
        if (map.Objects.GetValueOrDefault(id) is not Mob mob || mob.Dead || mob.Removed
            || !p.Visibility.Knows(mob) && !p.IsCompanion) return (null, CastRefusal.NoTarget);
        var mobFacts = SpellTargets.Of(p, mob, now);
        if (!mobFacts.Targetable) return (null, CastRefusal.NoTarget);
        if (!SpellTargets.Cast(cls, mobFacts)) return (null, Enemy(cls) ? CastRefusal.NoTarget : CastRefusal.NotFriend);
        return InRange(spell, Combat.EdgeDistance(p, here, mob)) ? (mob, CastRefusal.None) : (null, CastRefusal.OutOfRange);
    }

    /// <summary>Whether a target <paramref name="edge"/> metres away (edge to edge) is within castrange and not within castrangemin (bio.n8 0x1806c1a10), 1 m either way.</summary>
    private static bool InRange(SpellTemplate spell, float edge) =>
        edge <= spell.CastRange + RangeTolerance && (spell.CastRangeMin <= 0 || edge >= spell.CastRangeMin - RangeTolerance);

    /// <summary>The charges <paramref name="p"/>'s own entry of <paramref name="spell"/>'s spellchargesspell has at <paramref name="now"/>.</summary>
    private static int Charges(Player p, SpellTemplate spell, long now)
    {
        p.Effects.Prune(now);
        return p.Effects.Spells.FirstOrDefault(s => s.Caster == p.Id && s.Spell.Name == spell.ChargesSpell)?.Stacks ?? 0;
    }

    /// <summary>The enemy classes (Enemy … EnemyAliveOrKnockedDownNotPassive, KnockedDownEnemyPlayer, EnemyFaction): their refusal is NotHostile, the others' NotFriend.</summary>
    internal static bool Enemy(SpellTargets.Cls cls) =>
        cls is >= SpellTargets.Cls.Enemy and <= SpellTargets.Cls.EnemyAliveOrKnockedDownNotPassive or SpellTargets.Cls.KnockedDownEnemyPlayer or SpellTargets.Cls.EnemyFaction;

    /// <summary>
    /// Whether a cast of <paramref name="spell"/> without another unit as its target names the caster in CastStart key 7, CastFinished key 1
    /// and CastSpell key 1 (stageJ pvp-spells SPEC §1.4, §2.4, phase 0: captured self 45/45, all 21/21): every class but Ground (and
    /// StoredTarget, None), whose cast names no unit.
    /// </summary>
    private static bool NamesCaster(SpellTemplate spell) =>
        SpellTargets.Parse(spell.Target) is not (SpellTargets.Cls.Ground or SpellTargets.Cls.StoredTarget or SpellTargets.Cls.None);

    /// <summary>
    /// Starts an accepted cast: a cast still under way is cancelled first; the observers get CastStart (14) {0 caster, 1 start, 2 aim (a
    /// ground cast only: left out for a cast at a unit or on oneself, as the official server, stageJ pvp-spells SPEC §2.10), 4 end (= start
    /// for instants), 5 spell, 6 the source item's items.xml index, 7 target (the caster itself for a cast on oneself, stageJ pvp-spells
    /// phase 0; left out for a ground cast), 8 counter, 9 slot}; an instant spell finishes in the same tick (the three result events in the
    /// request's batch), one with a cast time when its end comes (a map timer). A channel under way ends first (ChannelingEnded {1 2}).
    /// </summary>
    public static void Start(Player p, PendingCast cast)
    {
        if (p.Combat.Cast is { } running) Cancel(p, running, interrupted: false, flush: false); // the toggles' CastCancel waits for this one
        if (p.Combat.Channel is not null) EndChannel(p, ChannelEnd.Cancelled);
        p.SendToObservers(new CastStartEvent
        {
            ddn = p.Id, bwb = cast.Start, bwc = SpellTargets.Parse(cast.Spell.Target) == SpellTargets.Cls.Ground ? cast.Aim : default, bwe = cast.End, bwf = cast.Spell.Id, bwg = (short)(cast.Source?.Template.Index ?? -1),
            bwh = cast.Target?.Id ?? (NamesCaster(cast.Spell) ? p.Id : 0), Extra = new() { [8] = cast.Counter, [9] = cast.Slot },
            bwd = cast.Place is { } placed ? [placed.X, placed.Y] : null, // the client's vCastOriginPos (c1g.f5, OnCastStart)
        });
        // The caster turns to its aim: casterrotation areas and its own dashes go that way until its next step says otherwise [infer].
        if (p.PositionAt(DateTime.UtcNow) is var stands && Vector2.Distance(stands, cast.Place ?? cast.Aim) > 0.1f) p.Facing = AI.MotionMaster.Facing(stands, cast.Place ?? cast.Aim);
        SpellEffects.Trigger(p, "CastStarted", cast.Target, cast.Start, cast.Slot); // PASSIVE_CAPE_MORGANA: the third slot
        if (cast.End <= cast.Start)
        {
            Finish(p, cast);
            SendHeldToggleCancels(p);
            return;
        }
        p.Combat.Cast = cast;
        var map = p.Map!;
        At(p.World, map, cast.End, () =>
        {
            if (p.Combat.Cast != cast || p.Map != map) return;
            p.Combat.Cast = null;
            Finish(p, cast);
            SendHeldToggleCancels(p);
        });
    }

    /// <summary>
    /// Drops a cast under way. The observers get CastCancel (16) {0 caster, 1 true when interrupted, 2 counter, 9 byte 0};
    /// the caster gets nothing for its own CastCancel, and for a server-side interruption CastCancel {0, 1 true, 2 counter,
    /// 3 the cooldown factor} (SPEC §5b.4), upon which its slot goes on cooldown as if it had cast (cwa.aft 0x1809d6180; recastdelayafterinterrupt
    /// "the cooldown will be halved", ARMOR_CD_RESET; spell-check SPEC §2.11): so it does here. The toggles' CastCancel held back while it ran go out then, unless a new cast replaces
    /// it (<paramref name="flush"/> false, <see cref="Start"/>: the client is in that one's cast already).
    /// </summary>
    public static void Cancel(Player p, PendingCast cast, bool interrupted, bool flush = true)
    {
        if (p.Combat.Cast == cast) p.Combat.Cast = null;
        p.World.Modules.CastCancelled(p, cast, interrupted); // the modules' Spells.OnCancel
        p.SendToObservers(new CastCancelEvent { ddn = p.Id, buo = interrupted, bup = cast.Counter, Extra = new() { [9] = (byte)0 } });
        if (interrupted)
        {
            var now = p.World.GameNow;
            var factor = CooldownFactorOf(p);
            var span = Seconds(RecastOf(p, cast.Spell, cast.Source, interrupted: true) * factor);
            if (Consumables.IsSlot(cast.Slot)) p.Combat.SlotCooldowns[cast.Slot] = new SlotCooldown(now, now + span, span);
            else Cooldown(p, cast.CooldownId, now + span, span);
            p.Session.Send(new CastCancelEvent { ddn = p.Id, buo = true, bup = cast.Counter, buq = factor });
        }
        if (flush && p.Combat.Cast is null) SendHeldToggleCancels(p);
    }

    /// <summary>
    /// The end of a cast (SPEC §5b.4): a cast whose target no longer matches its class is interrupted (an enemy mob died, a friend
    /// left, was knocked down or turned Hostile; stageJ pvp-spells SPEC §2.4); otherwise the energy is
    /// charged now (not at the start) and the caster and its observers get, in this order, EnergyUpdate (8) {0 caster, 1 now,
    /// 2 -cost (left out at 0), 3 new energy, 4 byte 7, 5 caster, 6 spell}, CastFinished (18) {0 caster, 1 target (left out
    /// for ground casts), 2 spell, 3 slot, 4 counter, 5 Int64 start + cast time, 6 cooldown factor} and CastSpell (19) {0
    /// caster, 1 target, 2 aim or target position, 3 spell, 4 cast end, 5 hit, 6 counter, 7 source item index 0}; the
    /// cooldown runs from the end. The hit comes hitdelay later (+ distance / flyspeed for a projectile), then the spell's
    /// channel, if it has one (<see cref="StartChannel"/>). The caster's CastFinished triggers (applyeffectoneventactive) run.
    /// StageD consumables (SPEC §2.1): a self spell names the caster in CastFinished key 1 and CastSpell key 1 (CastSpell key 2 its
    /// position), since stageJ pvp-spells phase 0 every cast on oneself but a ground cast; a cast from the potion or food slot (12/13) takes one item of the stack after the EnergyUpdate
    /// (<see cref="Consumables.UseSlotItem"/>; a stack moved out of the slot meanwhile interrupts the cast and costs nothing),
    /// starts the slot's cooldown and runs its effects in the consumable order (<see cref="Consumables.Hit"/>).
    /// </summary>
    public static void Finish(Player p, PendingCast cast)
    {
        var world = p.World;
        var map = p.Map;
        if (map is null) return;
        var consumable = Consumables.IsSlot(cast.Slot);
        var storedCast = SpellTargets.Parse(cast.Spell.Target) == SpellTargets.Cls.StoredTarget; // stageN spells2: its unit was checked when stored
        if (cast.Target is { } aimed && !storedCast && !SpellTargets.Cast(SpellTargets.Parse(cast.Spell.Target), SpellTargets.Of(p, aimed, cast.End))
            || consumable && !Consumables.InSlot(p, cast))
        {
            Cancel(p, cast, interrupted: true);
            return;
        }
        var spell = cast.Spell;
        // StageR spell-effects: silvercosts is taken when the cast goes off (a cast that cannot pay any more is interrupted, as an energy shortfall is not).
        if (spell.SilverCosts > 0 && !Wallet.TrySpend(p, spell.SilverCosts * 10000, spell.Name))
        {
            Cancel(p, cast, interrupted: true);
            return;
        }
        var energyBefore = p.Energy.At(cast.End);
        var energy = energyBefore - cast.EnergyCost;
        p.Energy.Set(energy, Math.Max(cast.End, p.Energy.Stamp));
        world.Modules.EnergyChanged(p, energyBefore, energy, p.Id, spell.Id); // the modules' Units.OnEnergyChange
        var point = cast.Target is { } at ? SpellMovement.PositionOf(at, cast.End) : spell.Target == "ground" || storedCast ? cast.Aim : p.PositionAt(DateTime.UtcNow);
        var flight
 = spell.ProjectileSpeed is { } speed ? Vector2.Distance(p.PositionAt(DateTime.UtcNow), point) / speed : 0;
        var hit = cast.End + Seconds(spell.HitDelay + flight);
        var targetId = cast.Target?.Id ?? (NamesCaster(spell) ? p.Id : 0);
        var cooldown = CooldownFactorOf(p);
        var seconds = RecastOf(p, spell, cast.Source) - MultiRefund(p, cast);
        // The modules' Formulas.OnCalcCooldown: the client is told the changed cooldown as CastFinished's factor (recast × key 6).
        var recast = world.Modules.CalcCooldown(p, spell, cast.Target, seconds * cooldown);
        if (seconds > 0 && recast != seconds * cooldown) cooldown = (float)(recast / seconds);
        var ready = cast.End + Seconds(seconds * cooldown);
        p.SendAround(new EnergyUpdateEvent { ddn = p.Id, b5b = cast.End, b5c = -cast.EnergyCost, b5d = p.Energy.Value, b5e = Combat.EnergyCast, b5f = p.Id, b5g = spell.Id });
        if (consumable) Consumables.UseSlotItem(p, cast);
        else FightWear.Cast(p, cast.Source);
        p.SendAround(new CastFinishedEvent
        {
            ddn = p.Id, bux = targetId, buy = spell.Id, bu1 = cast.End, bu2 = cooldown,
            Extra = new() { [3] = cast.Slot, [4] = cast.Counter },
        });
        p.SendAround(new CastSpellEvent
        {
            ddn = p.Id, bvw = targetId, bvx = point, bvy = spell.Id, bvz = cast.End, bv0 = hit,
            Extra = new() { [6] = cast.Counter, [7] = (short)0 },
        });
        // A toggle's cooldown runs from its end (TerminateToggleSpell, its effects running out, …), not from the cast (EndToggle).
        var toggle = !consumable && spell.Kind == "togglespell" ? StartToggle(p, cast, hit) : null;
        if (toggle is null)
        {
            p.Combat.Cooldowns[cast.CooldownId] = ready;
            p.Combat.CooldownSpans[cast.CooldownId] = ready - cast.End;
        }
        if (consumable) p.Combat.SlotCooldowns[cast.Slot] = new SlotCooldown(cast.End, ready, Seconds(seconds));
        MultiCast(p, cast);
        world.Modules.CastDone(p, cast, point, cast.AbilityPower); // the modules' Spells.OnCast, Mounts.OnMountSpell, a scripted spell's OnCast
        OpeningTutorial.SpellFinished(p, spell);
        Log.Debug("combat", string.Create(CultureInfo.InvariantCulture,
            $"'{p.Character.Name}' cast {spell} ({cast.EnergyCost} energy, AP {cast.AbilityPower:0.#}){(cast.Target is { } t ? $" on {t}" : "")}"));
        var context = new SpellContext(p, map, spell, cast.Counter, cast.AbilityPower, cast.Target, point, hit)
        {
            CcAbilityPower = cast.CcAbilityPower, Item = consumable ? cast.Source?.Template : null, Toggle = toggle,
            Place = cast.Place,
            CastEnd = cast.End, Direction = point - (cast.Place ?? SpellMovement.PositionOf(p, cast.End)), ItemPower = cast.Source is { } granted ? Combat.ItemPower(p, granted) : 0,
        };
        if (spell is { ChargesSpell: { } charged, ChargesRequired: > 0, ChargesConsumed: > 0 } // spell-check SPEC §2.14
            && SpellEffects.Remove(world, p, s => s.Caster == p.Id && s.Spell.Name == charged, spell.ChargesConsumed))
        {
            SpellEffects.Send(world, p);
            SpellEffects.Refresh(world, p);
        }
        SpellEffects.Trigger(p, "CastFinished", cast.Target, cast.End, cast.Slot);
        SpellEffects.Break(world, p, "casting", cast.End);
        At(world, map, hit, () =>
        {
            if (p.Map != map || context.ToggledOff) return;
            // The modules' Spells.OnBeforeHit (Cancel) and a scripted spell's OnHit (ReplaceEffects), then OnAfterHit.
            var unitsHit = 0;
            if (world.Modules.BeforeHit(context, cast))
            {
                if (consumable) Consumables.Hit(context, spell);
                else unitsHit = Execute(context, spell);
            }
            world.Modules.AfterHit(context, cast, unitsHit);
        });
        StartChannel(p, context, cast);
    }

    // ---- channels (stageD effects SPEC §7 step 9) ----

    /// <summary>How a channel ends: ChannelingEnded key 1 3 when completed, 2 when cancelled or interrupted (inferred from timing, SPEC §9 Q9).</summary>
    public enum ChannelEnd { Completed, Cancelled, Interrupted }

    /// <summary>A channel under way: the cast spell, its channel spell (the next id), the cast counter, its start (the cast end) and end.</summary>
    public sealed class ChannelState(SpellTemplate parent, SpellTemplate channel, byte counter, long start, long end)
    {
        public SpellTemplate Parent { get; } = parent;
        public SpellTemplate Template { get; } = channel;
        public ChannelInfo Info => Template.Channel!;
        public byte Counter { get; } = counter;

        /// <summary>The CharacterSpellSlot it was cast from.</summary>
        public byte Slot { get; init; }

        public long Start { get; } = start;
        public long End { get; } = end;

        /// <summary>Ended (completed, cancelled or interrupted): its ticks and linked areas stop.</summary>
        public bool Over { get; internal set; }

        /// <summary>The context its ticks and end effect run with.</summary>
        internal SpellContext? Context { get; set; }
    }

    /// <summary>
    /// The channel of a finished cast whose spell has one (PARRY, BLOCK, OUTOFCOMBATHEAL, PYROBLAST_SKILLSHOT): effectcount ticks of the
    /// channel spell at cast end + initialeffectinterval + k × effectinterval, then at the last one ChannelingEnded (24) {0 caster,
    /// 1 3, 2 counter, 3 the cooldown factor} (HAMMER_TREMOR 1.6 s, DEFLECTINGSTANCE 3.5 s, PYROBLAST 1.2 s after the cast end, as
    /// captured) and its endeffect. Its linktochanneling sub-effects and areas end with it (<see cref="EndChannel"/>).
    /// </summary>
    private static void StartChannel(Player p, SpellContext c, PendingCast cast)
    {
        var world = p.World;
        if (!cast.Spell.HasChannel || world.Spells?.Template(cast.Spell.Id + 1) is not { Channel: { } info } channel || p.Map is not { } map) return;
        if (p.Combat.Channel is not null) EndChannel(p, ChannelEnd.Cancelled);
        var state = new ChannelState(cast.Spell, channel, cast.Counter, cast.End, cast.End + Seconds(info.Seconds)) { Slot = cast.Slot };
        var context = c with { Channel = state, Depth = c.Depth + 1 };
        state.Context = context;
        p.Combat.Channel = state;
        Log.Debug("combat", $"'{p.Character.Name}' channels {channel}: {info.Count} ticks, {info.Seconds:0.##} s");
        for (var k = 0; k < info.Count; k++)
        {
            var ticks = cast.End + Seconds(info.Initial + k * info.Interval);
            var tick = k + 1; // IfChannelTick counts from 1
            At(world, map, ticks, () =>
            {
                if (p.Combat.Channel != state || p.Map != map || !Reaches(p, cast, ticks) || !PayChannel(p, state, cast, ticks)) return;
                var at = context with { Ticks = ticks, ChannelTick = tick, Point = c.Target is { } t ? SpellMovement.PositionOf(t, ticks) : cast.Spell.Target == "ground" ? cast.Aim : SpellMovement.PositionOf(p, ticks) };
                if (world.Modules.ChannelTick(p, cast, channel, tick, info.Count, at.Target, at.Point, at.AbilityPower)) Execute(at, channel); // Spells.OnTick, a script's OnTick
            });
        }
        At(world, map, state.End, () =>
        {
            if (p.Combat.Channel == state && p.Map == map) EndChannel(p, ChannelEnd.Completed);
        });
    }

    /// <summary>
    /// Whether the target of the channel of <paramref name="cast"/> is still within castrange + castrangetolerance (edge to edge, + 1 m); when not, the
    /// channel is interrupted ("If the target moves more than $castrangetolerance$, the channel will be interrupted", DISEMBOWEL; spell-check
    /// SPEC §2.12).
    /// </summary>
    private static bool Reaches(Player p, PendingCast cast, long ticks)
    {
        if (cast.Target is not { } target || target == p) return true;
        var here = SpellMovement.PositionOf(p, ticks);
        var edge = target is Mob mob ? Combat.EdgeDistance(p, here, mob) : Pvp.EdgeDistance(p, here, (Player)target);
        if (edge <= cast.Spell.CastRange + cast.Spell.CastRangeTolerance + RangeTolerance) return true;
        EndChannel(p, ChannelEnd.Interrupted);
        return false;
    }

    /// <summary>
    /// A channel's energyusage (spell-check SPEC §2.3): the channelling element's own cost is charged at every tick (HOLYEXPLOSION 4 per
    /// 0.5 s, INVULNERABILITY 5 per s, TRANSLUCENT 3 % of the maximum per 0.5 s; the statblocks name it "per second" / "per hit"), worked out as a
    /// cast's (<see cref="Combat.EnergyCost"/>: the item power, the cost reductions); EnergyUpdate origin 7 with the channel spell. A caster
    /// that cannot pay the next tick loses the channel (<see cref="ChannelEnd.Interrupted"/>) [infer]. Returns whether the tick runs.
    /// </summary>
    private static bool PayChannel(Player p, ChannelState state, PendingCast cast, long ticks)
    {
        var cost = Combat.EnergyCost(p, state.Template, cast.Source);
        if (cost <= 0) return true;
        var before = p.Energy.At(ticks);
        if (before < cost)
        {
            EndChannel(p, ChannelEnd.Interrupted);
            return false;
        }
        p.Energy.Set(before - cost, Math.Max(ticks, p.Energy.Stamp));
        p.World.Modules.EnergyChanged(p, before, before - cost, p.Id, state.Template.Id); // Units.OnEnergyChange
        p.SendAround(new EnergyUpdateEvent { ddn = p.Id, b5b = ticks, b5c = -cost, b5d = p.Energy.Value, b5e = Combat.EnergyCast, b5f = p.Id, b5g = state.Template.Id });
        return true;
    }

    /// <summary>
    /// The end of <paramref name="p"/>'s channel: ChannelingEnded {0 me, 1 3 completed / 2 otherwise, 2 counter, 3 the cooldown
    /// factor} to it and its observers; its linktochanneling sub-effects (on itself, the mobs and the other players: a friend's buff)
    /// switched off, the lists sent; its
    /// linked areas left; its endeffect run on the caster, towards its target (endeffecttarget channeltarget: on the target, DEATHMARK)
    /// unless a cancel with cancelpreventsendeffects or an interruption with interruptpreventsendeffects (both the client's default). Called at its end, by a Move (allowmovement="false"), CastCancel (allowcancel),
    /// a new cast, damage (damagecancelscasting), a stun and the knockdown.
    /// </summary>
    public static void EndChannel(Player p, ChannelEnd how)
    {
        if (p.Combat.Channel is not { } state) return;
        var world = p.World;
        p.Combat.Channel = null;
        state.Over = true;
        p.SendAround(new ChannelingEndedEvent
        {
            ddn = p.Id, bwu = how == ChannelEnd.Completed ? 3 : 2, bwv = state.Counter, bww = CooldownFactorOf(p),
        });
        Log.Debug("combat", $"'{p.Character.Name}' channel {state.Template} {how}");
        if (p.Map is not { } map) return;
        IEnumerable<IUnit> units = [p, .. map.Objects.Values.OfType<Mob>(), .. map.Characters.Where(q => q != p)];
        foreach (var unit in units)
        {
            var changed = false;
            foreach (var entry in unit.Effects.Spells.Where(s => s.Caster == p.Id && s.Start >= state.Start))
                foreach (var sub in entry.Subs.Where(s => s.Active && SpellTemplate.Bool(s.Node, "linktochanneling")))
                {
                    sub.Active = false;
                    changed = true;
                }
            if (!changed) continue;
            SpellEffects.Send(world, unit);
            SpellEffects.Refresh(world, unit);
        }
        SpellAreas.OwnerGone(p, state);
        var info = state.Info;
        if (info.EndEffect is not { } name || world.Spells?.Template(name) is not { } end || p.Combat.Down is not null) return;
        if ((how == ChannelEnd.Cancelled && info.CancelPreventsEnd) || (how == ChannelEnd.Interrupted && info.InterruptPreventsEnd)) return;
        var now = world.GameNow;
        var aimed = state.Context!.Target;
        var context = state.Context with { Ticks = now, Target = info.EndAtTarget ? aimed : null, Point = SpellMovement.PositionOf(aimed ?? p, now), Depth = 1 };
        // CastSpell of the end effect {1 whom it runs on, 2 where that stands, 4 the end, 5 its hit, 6 0}, as captured for PYROBLAST_SKILLSHOT_HIT (6 of 6).
        p.SendAround(new CastSpellEvent
        {
            ddn = p.Id, bvw = context.Unit.Id, bvx = SpellMovement.PositionOf(context.Unit, now), bvy = end.Id, bvz = now, bv0 = now + Seconds(Lag(context, end)),
            Extra = new() { [6] = (byte)0, [7] = (short)0 },
        });
        Execute(context, end);
    }

    // ---- toggles ----

    /// <summary>Why a toggle ends (logged; the client gets the same CastCancel for all but <see cref="ToggleEnd.Left"/>).</summary>
    public enum ToggleEnd { Terminated, Expired, Removed, NoEnergy, Recast, KnockedDown, Mount, Left }

    /// <summary>
    /// A toggle under way (togglespell, the client's bi5): the spell, its CharacterSpellSlot and cast counter, its start (the cast
    /// end) and when its effects run out (<see cref="ToggleSeconds"/> after the hit).
    /// </summary>
    public sealed class ToggleState(SpellTemplate spell, byte slot, byte counter, long start, long end)
    {
        public SpellTemplate Spell { get; } = spell;
        public byte Slot { get; } = slot;
        public byte Counter { get; } = counter;
        public long Start { get; } = start;
        public long End { get; } = end;

        /// <summary>Ended: its hit, pulses and over-time ticks still to come are dropped.</summary>
        public bool Over { get; internal set; }
    }

    /// <summary>
    /// How long a toggle's effects last (it ends by itself then): the longest of its effects' time, an over-time effect's or a
    /// pulse's last tick (initialinterval + (count − 1) × interval), and the same of the spells it applies (ENFEEBLEAURA 5 s,
    /// UNDEADARROWS 8 s, ASSASSINSPIRIT 15 s, MOUNTSPELL_SPRINT_* 600 s).
    /// </summary>
    public static double ToggleSeconds(World world, SpellTemplate spell, int depth = 0)
    {
        var longest = 0.0;
        foreach (var node in spell.Effects)
        {
            longest = Math.Max(longest, SpellTemplate.Float(node, "time"));
            if (node.Name.LocalName is "attributechangeovertime" or "pulsingspell")
                longest = Math.Max(longest, SpellTemplate.Float(node, "initialinterval") + (SpellTemplate.Float(node, "count", 1) - 1) * SpellTemplate.Float(node, "interval", 1));
            if (node.Name.LocalName == "applyspell" && depth < 4 && world.Spells?.Template((string?)node.Attribute("spell")) is { } applied)
                longest = Math.Max(longest, ToggleSeconds(world, applied, depth + 1));
        }
        return longest;
    }

    /// <summary>
    /// The spells a toggle leaves on units, by id: itself and every spell its effects name (applyspell, pulsingspell, the aura's
    /// spell, applyeffectoneventactive), recursively: what <see cref="EndToggle"/> takes off again.
    /// </summary>
    private static HashSet<short> ToggleSpells(World world, SpellTemplate spell)
    {
        var ids = new HashSet<short> { spell.Id };
        var open = new Stack<(SpellTemplate Spell, int Depth)>([(spell, 0)]);
        while (open.TryPop(out var next))
            foreach (var e in next.Spell.Effects.SelectMany(n => n.DescendantsAndSelf()))
                if (next.Depth < 4 && world.Spells?.Template((string?)e.Attribute("spell")) is { } named && ids.Add(named.Id))
                    open.Push((named, next.Depth + 1));
        return ids;
    }

    /// <summary>
    /// A finished cast of a togglespell (<see cref="Finish"/>): the client marks the slot's toggle active itself (ct4.c 0x1809b0310:
    /// a48.u, no cooldown for a bi5) and shows it until a CastCancel with key 4 (<see cref="EndToggle"/>). A toggle still on in that
    /// slot ends first. It ends by itself when its effects run out (<see cref="ToggleSeconds"/> after the hit).
    /// </summary>
    private static ToggleState StartToggle(Player p, PendingCast cast, long hit)
    {
        var world = p.World;
        if (p.Combat.Toggles.GetValueOrDefault(cast.Slot) is { } old) EndToggle(p, old, ToggleEnd.Recast);
        var state = new ToggleState(cast.Spell, cast.Slot, cast.Counter, cast.End, hit + Seconds(ToggleSeconds(world, cast.Spell)));
        p.Combat.Toggles[cast.Slot] = state;
        var map = p.Map!;
        Log.Debug("combat", string.Create(CultureInfo.InvariantCulture, $"'{p.Character.Name}' toggles {cast.Spell} on in slot {cast.Slot} for {(state.End - cast.End) / (double)TimeSpan.TicksPerSecond:0.##} s"));
        At(world, map, state.End, () =>
        {
            if (!state.Over && p.Map == map) EndToggle(p, state, ToggleEnd.Expired);
        });
        return state;
    }

    /// <summary>
    /// The end of <paramref name="p"/>'s toggle <paramref name="t"/> (TerminateToggleSpell, its effects ran out or were removed, the
    /// energy for its next tick is gone, a recast, the knockdown, a mount or dismount, leaving the map): the spells it left (itself
    /// and those it applied, its aura's on the mobs, a friend's buffs: removeonleave) come off, the lists go out (the caster's only with
    /// <paramref name="send"/>: the knockdown and the mounts send their own), the cooldown runs from now and the caster gets CastCancel
    /// {0 me, 2 counter, 3 cooldown factor, 4 true, 5 slot, 6 cooldown end, 7 now, 8 the span (ticks), 9 0}: the client's cwa.aft
    /// 0x1809d6180 → cwa.u 0x1809d66a0 switches the toggle off (a48.an) and starts the slot's cooldown from keys 5-9 (a48.u
    /// 0x1808f28d0, the layout of SpellCooldownUpdate). Leaving the map ends it quietly (no events; its buffs are not saved).
    /// While another cast with a cast time runs, the CastCancel waits for its end: the client's handler cancels the cast it is in
    /// (state 3) without looking at keys 2 or 5 (<see cref="SendHeldToggleCancels"/>). Returns whether the caster's list changed.
    /// </summary>
    public static bool EndToggle(Player p, ToggleState t, ToggleEnd why, bool send = true)
    {
        if (t.Over) return false;
        t.Over = true;
        var world = p.World;
        if (p.Combat.Toggles.GetValueOrDefault(t.Slot) == t) p.Combat.Toggles.Remove(t.Slot);
        var now = world.GameNow;
        var factor = CooldownFactorOf(p); // before its own buffs come off
        var span = Seconds(t.Spell.RecastDelay * factor);
        p.Combat.Cooldowns[t.Spell.Id] = now + span;
        p.Combat.CooldownSpans[t.Spell.Id] = span;
        var ids = ToggleSpells(world, t.Spell);
        bool Left(ActiveSpell s) => s.Caster == p.Id && s.Start >= t.Start && ids.Contains(s.Spell.Id);
        var quiet = why == ToggleEnd.Left;
        var removed = SpellEffects.Remove(world, p, Left);
        if (removed && send && !quiet)
        {
            SpellEffects.Send(world, p);
            SpellEffects.Refresh(world, p);
        }
        if (p.Map is { } map && !quiet)
            foreach (var unit in map.Objects.Values.OfType<Mob>().Cast<IUnit>().Concat(map.Characters.Where(q => q != p)).ToList())
                if (SpellEffects.Remove(world, unit, Left))
                {
                    SpellEffects.Send(world, unit);
                    SpellEffects.Refresh(world, unit);
                }
        Log.Debug("combat", $"'{p.Character.Name}' toggle {t.Spell} in slot {t.Slot} off: {why}");
        if (quiet) return removed;
        var cancel = new CastCancelEvent { ddn = p.Id, bup = t.Counter, buq = factor, bur = true, bus = t.Slot, but = now + span, buu = now, buv = span };
        if (p.Combat.Cast is not null) p.Combat.HeldToggleCancels.Add(cancel);
        else p.Session.Send(cancel);
        return removed;
    }

    /// <summary>Ends every toggle of <paramref name="p"/> (<see cref="EndToggle"/>); whether the caster's list changed.</summary>
    public static bool EndToggles(Player p, ToggleEnd why, bool send = true)
    {
        var removed = false;
        foreach (var t in p.Combat.Toggles.Values.ToList()) removed |= EndToggle(p, t, why, send);
        if (why == ToggleEnd.Left) p.Combat.HeldToggleCancels.Clear();
        return removed;
    }

    /// <summary>The toggles' CastCancel held back while a cast ran (<see cref="EndToggle"/>), once it has finished or been cancelled.</summary>
    private static void SendHeldToggleCancels(Player p)
    {
        foreach (var cancel in p.Combat.HeldToggleCancels) p.Session.Send(cancel);
        p.Combat.HeldToggleCancels.Clear();
    }

    /// <summary>
    /// After a removal on <paramref name="p"/> (<see cref="SpellEffects.Remove"/>: IMMORTAL_CONDITION's removeactivespell IMMORTAL when
    /// the energy runs low, a cleanse, a mob's dispel): a toggle whose own entry has gone after its hit ends.
    /// </summary>
    internal static void ToggleEntriesGone(Player p)
    {
        var now = p.World.GameNow;
        foreach (var t in p.Combat.Toggles.Values.ToList())
            if (now > t.Start + Seconds(t.Spell.HitDelay) && p.Effects.Find(t.Spell.Id, p.Id) is null && t.Spell.Effects.Any(e => SpellEffects.Listed.Contains(e.Name.LocalName)))
                EndToggle(p, t, ToggleEnd.Removed);
    }

    // ---- the effect tree ----

    /// <summary>
    /// What a spell's effects run with: the caster, the root spell's counter, the ability power, the target or point and the time of the
    /// effect. The target is a mob or, since stageJ pvp-spells (D1), another player (a Friend); null = the caster.
    /// </summary>
    public sealed record SpellContext(Player Caster, Map Map, SpellTemplate Root, byte Counter, double AbilityPower, IUnit? Target, Vector2 Point, long Ticks)
    {
        /// <summary>Recursion depth of applyspell/pulsingspell (a spell that applies itself stops at 8).</summary>
        public int Depth { get; init; }

        /// <summary>The crowd control power of the cast's source (ActiveSpellEffectsUpdate key 3; the CC durations, stageD SPEC §3.2).</summary>
        public double CcAbilityPower { get; init; } = AbilityPower;

        /// <summary>The item power of the item the cast or passive comes from (itempowertimemodifier: the capes' cooldowns; spell-check SPEC §2.11); 0 = not known.</summary>
        public double ItemPower { get; init; }

        /// <summary>The units the effect reaches at once (<see cref="AoeEscalation"/>): an area's, or those of the radius node that led here.</summary>
        public TargetCount Reached { get; init; }

        /// <summary>CastHit key 4: the cast counter for the cast spell itself, 0 for a spell it triggers (as the captured CastHits of FIREWALL_EFFECT).</summary>
        public byte CounterOf(SpellTemplate spell) => spell == Root ? Counter : (byte)0;

        /// <summary>Where an area effect is centred: the target, else the point (a self spell: the caster).</summary>
        public Vector2 Center => Target is { } t ? SpellMovement.PositionOf(t, Ticks) : Point;

        /// <summary>The unit the context's effects act on: its target, else the caster.</summary>
        public IUnit Unit => Target ?? Caster;

        /// <summary>The spell's own target while an effect's conditions are asked for another unit it reaches (<see cref="TargetsHolding"/>); null = the same.</summary>
        public IUnit? Aimed { get; init; }

        /// <summary>The unit of who="SpellTarget" (spell-check SPEC §2.34).</summary>
        public IUnit SpellTarget => Aimed ?? Unit;

        /// <summary>Where a knockback or fear pushes away from: an area's centre; null = the caster.</summary>
        public Vector2? Source { get; init; }

        /// <summary>The way the root cast went, caster → aim (a knockback fromwhere castdirection or parentcastdirection); null = the caster's facing.</summary>
        public Vector2? Direction { get; init; }

        /// <summary>The nested spell whose own hit delay has passed (<see cref="Later"/>).</summary>
        public SpellTemplate? Landed { get; init; }

        /// <summary>The cast end that placed a ground area's origin and direction; 0 for a context without a player cast.</summary>
        public long CastEnd { get; init; }

        /// <summary>Where a positionthenrotation cast goes off, <see cref="Point"/> then being the point it is turned to (<see cref="PendingCast.Place"/>).</summary>
        public Vector2? Place { get; init; }

        /// <summary>Where the caster stood and looked as the cast went off, for the pulses of updatecasterposition="initialcast" (ICEROCK_EXPLODE's frost path); null = where it is now.</summary>
        public (Vector2 At, float Yaw)? Stand { get; init; }

        /// <summary>What an applyspell with <c>charges</c> applies, and how many (spell-check SPEC §2.18); null = one.</summary>
        public (SpellTemplate Spell, int Count)? Charged { get; init; }

        /// <summary>What this very hit has put on its units so far, which the conditions of the nodes after it count as there.</summary>
        public Taken? Taken { get; init; }

        /// <summary>Which application of its spell within one hit this is (<see cref="Plan.Visit"/>); 0 = the hit's own spell.</summary>
        public int Visit { get; init; }

        /// <summary>The charges <paramref name="spell"/> gives at once here; 0 = its own default.</summary>
        public int ChargesOf(SpellTemplate spell) => Charged is { } c && c.Spell == spell ? c.Count : 0;

        /// <summary>
        /// Applied by an area (stageD SPEC §4): the hit goes out as CastHits {2 [the effect, the spells it applies…]} after the list,
        /// the damage without its own CastHit, and ForcedMovement without key 9.
        /// </summary>
        public bool FromArea { get; init; }

        /// <summary>The channel the effects run in (its ticks): linktochanneling areas end with it; null = none.</summary>
        public ChannelState? Channel { get; init; }

        /// <summary>The channel tick the effects run in, from 1 (IfChannelTick); 0 = not a tick.</summary>
        public int ChannelTick { get; init; }

        /// <summary>The consumable whose spell this is (a potion, food or an item used from the inventory; a tome's UpdateFame key 7); null = none.</summary>
        public ItemTemplate? Item { get; init; }

        /// <summary>The roll of the spell's generateloot, made (and checked to fit) before the item was used (<see cref="Consumables"/>); null = roll there.</summary>
        public IReadOnlyList<(ItemTemplate Item, int Count)>? Loot { get; init; }

        /// <summary>The toggle the effects belong to (its hit, pulses and ticks): they stop when it ends; null = none.</summary>
        public ToggleState? Toggle { get; init; }

        /// <summary>Whether the effects belong to a toggle that has ended.</summary>
        public bool ToggledOff => Toggle is { Over: true };
    }

    /// <summary>
    /// What a hit has done to the lists so far (spell-check SPEC §2.26): the nodes of a spell act in document order, and their conditions see the
    /// entry the nodes before them made, its new charge and its named sub-effects included, and the charges they took. AUTOFIRE2_COUNT's
    /// sixth charge of six makes "the last attack explode", FROST_BITE's third stuns, MACE_CRYSTAL_FRAGMENT_STORM's first already raises a storm,
    /// whom TIME_FREEZE_EFFECT stuns is invincible; SEARING_FLAME_STACK asks before its dummy and still counts the casts before; BACK_SLASH_CONDITION
    /// and CLAYMORECHARGE_CONDITION strike for three charges, take them, and so no longer strike for two and for one. The spells it applies
    /// run after the last node, one whole after the other: PUNCHCOMBO_EFFECT marks its caster and then, while the caster has no mark, the enemy;
    /// WILD_MAGIC_ROTATION goes one step, not round; RENDINGSWING_DOT3's third bleed is the one that finds three.
    /// </summary>
    public sealed class Taken
    {
        /// <summary>The stacks of the spell on the unit once this hit is in force.</summary>
        public readonly Dictionary<(string Spell, long Unit), int> Stacks = [];

        /// <summary>The sub-effects with an effectname.</summary>
        public readonly HashSet<(string Spell, long Unit, string Effect)> Named = [];

        /// <summary>The stacks the hit's removals take off the entries that are there.</summary>
        public readonly Dictionary<ActiveSpell, int> Gone = [];

        /// <summary>The charges its conditions took of entries it only just lists (ATTACK_SHAPE_IMP_HIT's third hit): off once they are listed.</summary>
        public readonly List<(string Spell, IUnit Unit, long Caster, int Charges)> Consumed = [];

        /// <summary>What a node sees that looks for its own targets: only what is gone.</summary>
        public Taken Before
        {
            get
            {
                var before = new Taken();
                foreach (var (entry, stacks) in Gone) before.Gone[entry] = stacks;
                return before;
            }
        }

        /// <summary>The stacks <paramref name="entry"/> still has.</summary>
        public static int Left(Taken? taken, ActiveSpell entry) => entry.Stacks - (taken is null ? 0 : taken.Gone.GetValueOrDefault(entry));

        /// <summary>One more application of <paramref name="spell"/> to <paramref name="unit"/>, with <paramref name="charges"/> (0 = its default).</summary>
        public void Put(SpellTemplate spell, IUnit unit, long caster, int charges)
        {
            var key = (spell.Name, unit.Id);
            Stacks[key] = Stacks.TryGetValue(key, out var there) ? Math.Min(there + Math.Max(1, charges), spell.StackLimit) : SpellEffects.StacksAfter(unit, spell, caster, charges);
        }

        /// <summary>A removal of <paramref name="charges"/> stacks (0 = all) of the entries <paramref name="match"/> picks, and of what the hit has put there of the spells <paramref name="named"/> picks.</summary>
        public void Take(IUnit unit, Func<ActiveSpell, bool> match, Func<string, bool> named, int charges)
        {
            foreach (var entry in unit.Effects.Spells.Where(match)) Gone[entry] = charges > 0 ? Gone.GetValueOrDefault(entry) + charges : byte.MaxValue;
            foreach (var key in Stacks.Keys.Where(k => k.Unit == unit.Id && named(k.Spell)).ToList())
                if (charges > 0 && Stacks[key] > charges) Stacks[key] -= charges;
                else
                {
                    Stacks.Remove(key);
                    Named.RemoveWhere(n => n.Spell == key.Spell && n.Unit == key.Unit);
                }
        }
    }

    /// <summary>The entries a removal node takes: removeactivespell spell (casterchargesonly: <paramref name="caster"/>'s), removeactiveeffects category.</summary>
    internal static Func<ActiveSpell, bool> Removes(XElement node, long caster)
    {
        if (node.Name.LocalName == "removeactivespell")
        {
            var mine = SpellTemplate.Bool(node, "casterchargesonly");
            return (string?)node.Attribute("spell") is { } name ? s => s.Spell.Name == name && (!mine || s.Caster == caster) : _ => false;
        }
        return (string?)node.Attribute("category") is { Length: > 0 } category ? s => s.Spell.Category == category : _ => false;
    }

    /// <summary>The spells a removal node takes (<see cref="Removes"/>).</summary>
    internal static Func<SpellTemplate, bool> RemovesSpell(XElement node) => node.Name.LocalName == "removeactivespell"
        ? (string?)node.Attribute("spell") is { } name ? s => s.Name == name : _ => false
        : (string?)node.Attribute("category") is { Length: > 0 } category ? s => s.Category == category : _ => false;

    /// <summary>
    /// The decisions of one <see cref="Execute"/>, taken in its first pass and kept for the second, so both see the same: the
    /// conditions of each node (IfChance, IfConsumeCharges run once), which spells a spellimmunity blocks on which unit (as it
    /// was before this hit applied anything), and the spells to list, in pre-order (a spell before the spells it applies).
    /// </summary>
    private sealed class Plan
    {
        public readonly Dictionary<(int Visit, XElement Node, long Unit), bool> Holds = [];
        public readonly Dictionary<(short Spell, long Unit), (IUnit Unit, long Caster, byte Counter)?> Blocked = [];

        private readonly Dictionary<(int Visit, XElement Node, long Unit), int> _visits = [];

        /// <summary>The number of the application that applyspell <paramref name="node"/> of <paramref name="c"/> makes on <paramref name="unit"/>, the same in both passes: a spell applied twice decides twice.</summary>
        public int Visit(SpellContext c, XElement node, long unit)
        {
            var key = (c.Visit, node, unit);
            if (!_visits.TryGetValue(key, out var visit)) _visits[key] = visit = _visits.Count + 1;
            return visit;
        }
        public readonly List<Application> Applications = [];

        /// <summary>The units other than the caster that this hit acts on (Spells.OnAfterHit).</summary>
        public readonly HashSet<long> Hit = [];

        /// <summary>The entries this hit listed but that are not in force yet, by spell (<see cref="ActiveSpell.Pending"/>).</summary>
        public readonly Dictionary<short, List<(IUnit Unit, ActiveSpell Entry)>> Pending = [];

        /// <summary>An area's hit: the spells that reach each unit, in pre-order (CastHits key 2).</summary>
        public readonly List<(IUnit Unit, SpellTemplate Spell)> Reached = [];

        /// <summary>
        /// The removals that come before every listed sub-effect of their spell (a food's removeactiveeffects foodbuff before its
        /// buff, stageD consumables SPEC §4.2), or of those of the spells it applies (GENEROUSHEAL): run before the new entries are listed, so
        /// they never take one of them.
        /// </summary>
        public readonly List<(SpellContext Context, XElement Node, IUnit Unit)> Removals = [];

        /// <summary>Whether this removal is one of <see cref="Removals"/>.</summary>
        public readonly HashSet<(int Visit, XElement Node, long Unit)> Early = [];

        /// <summary>
        /// Spells applied to a unit whose client VFX listens for OnSpellHit. Their CastHit goes out after the active-effect
        /// lists, so the visual sees an entry that is already in force (DMG_BLINK_BUFF).
        /// </summary>
        public readonly List<(SpellContext Context, SpellTemplate Spell, IUnit Unit)> OnSpellHits = [];

        /// <summary>The applied spells with a hit delay of their own (<see cref="Lag"/>), by node and unit: they run at its end.</summary>
        public readonly Dictionary<(int Visit, XElement Node, long Unit), (SpellContext Context, SpellTemplate Spell)> Late = [];

        /// <summary>The spells the entries on a unit kept off (<see cref="SpellEffects.Kept"/>).</summary>
        public readonly HashSet<(short Spell, long Unit)> Kept = [];

        /// <summary>How often a nested &lt;Event&gt; has run in this hit (<see cref="Events"/>).</summary>
        public readonly Dictionary<XElement, int> Events = [];

        /// <summary>What the hit has listed so far, for the conditions of the nodes after it; null until there is something.</summary>
        public Taken? Taken;
    }

    /// <summary>
    /// The seconds from the start of a spell another one runs to its hit (spell-check SPEC §2.8): its own hitdelay + its projectile's
    /// flight from the caster, as a cast's. 0 for the cast spell itself (<see cref="Finish"/> waited for it) and once it has passed.
    /// Captured: DEADLYSHOT_EFFECT (0.2) hits 200 ms after its area reached the unit, SPINNING_SMASH_END (0.5) 500 ms after the dash,
    /// FIRESTAFFIGNITE2_SPREAD_AOE_VFX (1.6) with the pulse 1.6 s after the hit.
    /// </summary>
    internal static double Lag(SpellContext c, SpellTemplate spell) => spell == c.Root || spell == c.Landed ? 0
        : spell.HitDelay + (spell.ProjectileSpeed is { } speed && c.Target is { } t
            ? Vector2.Distance(SpellMovement.PositionOf(c.Caster, c.Ticks), SpellMovement.PositionOf(t, c.Ticks)) / speed : 0);

    /// <summary>
    /// Runs <paramref name="spell"/> after its <paramref name="lag"/>: on its target where it stands then, or around the caster where it
    /// stands when the context's point was its place. Nothing when one of them has left the map, or its toggle has ended. A visual that waits
    /// for the hit gets its CastHit.
    /// </summary>
    private static void Later(SpellContext c, SpellTemplate spell, double lag)
    {
        var at = c.Ticks + Seconds(lag);
        var along = c.Target is null && Vector2.DistanceSquared(c.Point, SpellMovement.PositionOf(c.Caster, c.Ticks)) < 0.25f;
        var quiet = SpellEffects.Triggering;
        At(c.Caster.World, c.Map, at, () =>
        {
            if (c.Caster.Map != c.Map || c.ToggledOff || (c.Target is { } t && t.Map != c.Map)) return;
            var hit = c with { Ticks = at, Landed = spell, Point = c.Target is null && !along ? c.Point : SpellMovement.PositionOf(c.Unit, at) };
            if (quiet) SpellEffects.Quietly(() => Execute(hit, spell));
            else Execute(hit, spell);
            if (!c.FromArea && spell.HasOnSpellHitVfx && !spell.EmitsHitDirectly && c.Unit.Map == c.Map)
                c.Unit.SendAround(Combat.CastHit(c.Unit.Id, c.Caster.Id, spell.Id, 0));
        });
    }

    /// <summary>Whether all <paramref name="subs"/> in force are knockbacks or pulls: the unit moves, its list does not change (captured: 4 of 4 knockbacks, no ActiveSpellEffectsUpdate).</summary>
    internal static bool MovesOnly(SubEffect?[] subs) => subs.All(s => s is null or { Tag: "knockback" or "pull" });

    /// <summary>A spell to list on a unit with its sub-effects by client index (null = inactive).</summary>
    private sealed record Application(SpellContext Context, SpellTemplate Spell, IUnit Unit, SubEffect?[] Subs);

    /// <summary>
    /// Runs <paramref name="spell"/> with <paramref name="c"/> (see the class summary) in the hit batch order of stageD SPEC
    /// §2: first every timed sub-effect of the spell and of the spells it applies goes into its unit's list
    /// (<see cref="SpellEffects.Apply"/>; the knockbacks, pulls and fears go out as ForcedMovement, then one ActiveSpellEffectsUpdate
    /// per changed unit, its stats, the damage shields and auras; an area's hit then its CastHits), then CastHit {3 2} for
    /// each spell a spellimmunity blocked on a unit (nothing else of it runs there), then the instant effects in document
    /// order (damage and heals with their CastHit and HealthUpdate, the over-time ticks, the pulses, the removals).
    /// </summary>
    public static int Execute(SpellContext c, SpellTemplate spell)
    {
        if (c.Depth > 8) return 0;
        if (Lag(c, spell) is > 0 and var lag)
        {
            Later(c, spell, lag);
            return 0;
        }
        var world = c.Caster.World;
        if (c.Visit != 0) c = c with { Visit = 0 };
        var plan = new Plan();
        Collect(c, spell, plan);
        if (world.Modules.Hooks.BuffCheck.Any) plan.Applications.RemoveAll(a => world.Modules.BuffBlocked(a.Unit, a.Spell, a.Context.Caster)); // Buffs.OnBeforeApply
        var changed = Removed(plan, refresh: false);
        // An effect on a Hostile player or bot is an attack (stageJ pvp-spells SPEC §2.5, D6): its bookkeeping once per hit and unit, before
        // the effect (a stun, a slow, a knockback; a damage hit runs it again in Pvp.Damage, which changes nothing then).
        foreach (var q in plan.Applications.Select(a => a.Unit).OfType<Player>().Where(q => q != c.Caster).Distinct().ToList())
            if (SpellTargets.Of(c.Caster, q, c.Ticks).Hostile) Pvp.Engage(c.Caster, q, c.Ticks);
        var entries = new List<(Application A, ActiveSpell Entry)>();
        foreach (var a in plan.Applications)
        {
            var entry = SpellEffects.Apply(world, a.Unit, a.Spell, a.Context.Caster.Id, a.Context.AbilityPower, a.Context.CcAbilityPower, a.Context.Ticks, a.Subs, pending: true, charges: a.Context.ChargesOf(a.Spell));
            entries.Add((a, entry));
            if (MovesOnly(a.Subs))
            {
                a.Unit.Effects.Remove(entry);
                continue;
            }
            if (entry.Pending)
            {
                if (!plan.Pending.TryGetValue(a.Spell.Id, out var list)) plan.Pending[a.Spell.Id] = list = [];
                list.Add((a.Unit, entry));
            }
            if (!changed.Contains(a.Unit)) changed.Add(a.Unit);
        }
        Consumed(world, plan.Taken);
        // The pushes and fears go out before the lists (FIREWALL: NewSpellEffectArea, ForcedMovement, ActiveSpellEffectsUpdate, CastHits).
        foreach (var (a, _) in entries)
            foreach (var sub in a.Subs)
                if (sub is { Tag: "knockback" or "pull" or "forcedmovement" })
                    SpellMovement.Push(world, a.Context.Caster, a.Spell, sub, a.Unit, a.Context.Source ?? SpellMovement.PositionOf(a.Context.Caster, a.Context.Ticks),
                        a.Context.Ticks, a.Context.FromArea, (end, on, at, ticks) => Execute(a.Context with
                        {
                            Target = on == a.Context.Caster ? null : on, Point = at, Ticks = ticks, Depth = a.Context.Depth + 1,
                        }, end), SpellMovement.PullTo(a.Context, sub.Node), a.Context.Direction, a.Context.Point);
        // The caster's own dash or blink goes out before its list (stageM movement NOTES §1 E: the official own dashes, 8 of 8, send
        // CastSpell, ForcedMovement and the ActiveSpellEffectsUpdate after them): its list waits for Run.
        var ownMove = !c.FromArea && c.Depth == 0 && spell.Effects.Any(n => n.Name.LocalName is "dash" or "teleport" && Holds(plan, c, n)) && changed.Contains(c.Caster);
        foreach (var u in changed)
        {
            if (!(ownMove && u == c.Caster)) SpellEffects.Send(world, u);
            SpellEffects.Refresh(world, u); // a re-applied entry (a stack more) is in force at once
        }
        var shielded = Started(entries);
        if (c.FromArea)
            foreach (var group in plan.Reached.GroupBy(r => r.Unit))
            {
                var spells = group.Select(r => r.Spell.Id).ToArray();
                group.Key.SendAround(spells.Length == 1
                    ? Combat.CastHit(group.Key.Id, c.Caster.Id, spells[0], 0)
                    : new CastHitsEvent { ddn = group.Key.Id, bu7 = [.. spells.Select(_ => c.Caster.Id)], bu8 = spells, bu9 = [.. spells.Select(_ => (byte)1)], bva = new byte[spells.Length] });
            }
        foreach (var ((id, _), blocked) in plan.Blocked)
            if (blocked is var (unit, caster, counter))
                unit.SendAround(new CastHitEvent { ddn = unit.Id, bu3 = caster, bu4 = id, bu5 = 2, Extra = new() { [4] = counter } });
        Run(c, spell, plan);
        if (ownMove) SpellEffects.Send(world, c.Caster);
        foreach (var (context, applied, unit) in plan.OnSpellHits)
            unit.SendAround(Combat.CastHit(unit.Id, context.Caster.Id, applied.Id, context.CounterOf(applied)));
        foreach (var id in plan.Pending.Keys.ToList()) InForce(world, plan, id);
        foreach (var u in shielded) SpellEffects.ShieldChanged(u, world.GameNow); // in force now: DamageShieldUpdate {1 left}
        foreach (var (context, late) in plan.Late.Values) Execute(context, late);
        return plan.Hit.Count;
    }

    /// <summary>
    /// <see cref="Execute"/> in the order of a consumable's hit (stageD consumables SPEC §2.1 step 5, §3.2): the leading removals
    /// (their stats worked out again: RegenerationHealthChanged with the base regeneration on a re-eaten food), the new entries
    /// in force at once (the stats again: the food's doubled regeneration), the instant effects (the first heal or energy
    /// tick, a tome's fame), and only then the caster's list (ActiveSpellEffectsUpdate) when the spell listed or removed
    /// anything. The caller sends the CastHit. Returns whether a list went out.
    /// </summary>
    public static bool ExecuteFirst(SpellContext c, SpellTemplate spell)
    {
        var world = c.Caster.World;
        var plan = new Plan();
        Collect(c, spell, plan);
        if (world.Modules.Hooks.BuffCheck.Any) plan.Applications.RemoveAll(a => world.Modules.BuffBlocked(a.Unit, a.Spell, a.Context.Caster)); // Buffs.OnBeforeApply
        var changed = Removed(plan, refresh: true);
        var entries = new List<(Application A, ActiveSpell Entry)>();
        foreach (var a in plan.Applications)
        {
            entries.Add((a, SpellEffects.Apply(world, a.Unit, a.Spell, a.Context.Caster.Id, a.Context.AbilityPower, a.Context.CcAbilityPower, a.Context.Ticks, a.Subs, charges: a.Context.ChargesOf(a.Spell))));
            if (!changed.Contains(a.Unit)) changed.Add(a.Unit);
        }
        Consumed(world, plan.Taken);
        foreach (var u in changed) SpellEffects.Refresh(world, u);
        var shielded = Started(entries); // a potion's aura or damage shield, as in Execute
        Run(c, spell, plan);
        foreach (var u in changed) SpellEffects.Send(world, u);
        foreach (var u in shielded) SpellEffects.ShieldChanged(u, world.GameNow);
        return changed.Count > 0;
    }

    /// <summary>The charges the hit took of the entries it has just listed (<see cref="Taken.Consumed"/>) go.</summary>
    private static void Consumed(World world, Taken? taken)
    {
        if (taken is null) return;
        foreach (var (spell, unit, caster, charges) in taken.Consumed)
            SpellEffects.Remove(world, unit, s => s.Spell.Name == spell && s.Caster == caster, charges);
    }

    /// <summary>Runs the plan's leading removals (<see cref="Plan.Removals"/>); returns the units whose list changed, their stats worked out again when <paramref name="refresh"/>.</summary>
    private static List<IUnit> Removed(Plan plan, bool refresh)
    {
        var changed = new List<IUnit>();
        foreach (var (c, node, unit) in plan.Removals)
            if (RemoveEffects(c, node, unit, send: false) && !changed.Contains(unit))
            {
                changed.Add(unit);
                if (refresh) SpellEffects.Refresh(c.Caster.World, unit);
            }
        return changed;
    }

    /// <summary>
    /// What starts with a listed entry (stageD SPEC §3.4, §3.5): an aura's ticks (<see cref="SpellAreas.Aura"/>). Returns the units
    /// that got a damage shield: their DamageShieldUpdate goes out once the entries are in force (end of the cast batch).
    /// </summary>
    private static HashSet<IUnit> Started(List<(Application A, ActiveSpell Entry)> entries)
    {
        var shielded = new HashSet<IUnit>();
        foreach (var (a, entry) in entries)
            for (var i = 0; i < a.Subs.Length; i++)
                switch (a.Subs[i]?.Tag)
                {
                    case "damageshield":
                        shielded.Add(a.Unit);
                        break;
                    case "aura":
                        SpellAreas.Aura(a.Context, entry, entry.Subs[i], a.Unit);
                        break;
                }
        return shielded;
    }

    /// <summary>The entries of spell <paramref name="id"/> this hit listed come in force: the stats are worked out again, a stun interrupts.</summary>
    private static void InForce(World world, Plan plan, short id)
    {
        if (!plan.Pending.Remove(id, out var entries)) return;
        foreach (var (unit, entry) in entries)
        {
            entry.Pending = false;
            SpellEffects.Refresh(world, unit);
            SpellEffects.Interrupt(unit, world.GameNow);
        }
    }

    /// <summary>The first pass: the conditions, the blocked spells and the timed sub-effects of <paramref name="spell"/> and of what it applies.</summary>
    private static void Collect(SpellContext c, SpellTemplate spell, Plan plan)
    {
        if (c.Depth > 8) return;
        var world = c.Caster.World;
        if (c.FromArea && !Blocked(plan, c, spell, c.Unit)) plan.Reached.Add((c.Unit, spell));
        var slot = plan.Applications.Count;
        var own = new Dictionary<long, Application>();
        var applies = new List<(SpellContext Child, SpellTemplate Spell)>(); // after the spell's own nodes (Taken)
        for (var i = 0; i < spell.Effects.Count; i++)
        {
            var node = spell.Effects[i];
            if (!Runs(plan, c, node)) continue;
            var tag = node.Name.LocalName;
            var targets = TargetsHolding(plan, c, node);
            var counted = Counted(c, node, targets.Count);
            foreach (var target in targets)
            {
                var unit = UnitOf(c, target);
                if (Blocked(plan, c, spell, unit)) continue;
                if (tag == "applyspell")
                {
                    // The applied spell's own class narrows by kind (SpellTargets.Kind: ARCANEORB2_SILENCE_PLAYERS never on a mob).
                    if (Sub(c, node) is { } applied && SpellTargets.Kind(applied, unit) && !Blocked(plan, c, applied, unit))
                    {
                        var child = As(Child(counted, target), node) with { Charged = Charges(node, applied), Visit = plan.Visit(c, node, unit.Id) };
                        if (Lag(child, applied) > 0) plan.Late[(c.Visit, node, unit.Id)] = (child, applied);
                        else applies.Add((child, applied));
                    }
                    continue;
                }
                if (tag is "removeactivespell" or "removeactiveeffects")
                {
                    var takes = RemovesSpell(node);
                    if (Leading(spell, i) && !plan.Applications.Any(a => a.Unit == unit && takes(a.Spell)))
                    {
                        plan.Removals.Add((c, node, unit));
                        plan.Early.Add((c.Visit, node, unit.Id));
                    }
                    (plan.Taken ??= new Taken()).Take(unit, Removes(node, c.Caster.Id), name => world.Spells?.Template(name) is { } put && takes(put), (int)SpellTemplate.Float(node, "charges"));
                    continue;
                }
                if (SpellEffects.Make(world, c.Caster, c.AbilityPower, c.CcAbilityPower, node, i, unit, world.GameNow, counted.Reached,
                        tag == "pull" ? SpellMovement.PullTo(c, node) : null, c.ItemPower) is not { } sub)
                {
                    // A pull of a unit that is there already (SKILLSHOT_PULL at arm's length): no path, its endeffect at once [assume].
                    if (tag == "pull" && SpellMovement.EndEffectOf(world, spell, node) is { } end && !SpellEffects.CcImmune(unit, "forcedmovement", world.GameNow)
                        && SpellMovement.Seconds(node, c.Caster, unit, c.Ticks, SpellMovement.PullTo(c, node)) <= 0)
                        plan.Late[(c.Visit, node, unit.Id)] = (Child(counted, target), end);
                    continue;
                }
                if (!own.TryGetValue(unit.Id, out var a))
                {
                    own[unit.Id] = a = new Application(c, spell, unit, new SubEffect?[spell.Effects.Count]);
                    plan.Applications.Insert(slot++, a);
                    unit.Effects.Prune(world.GameNow);
                    (plan.Taken ??= new Taken()).Put(spell, unit, c.Caster.Id, c.ChargesOf(spell));
                }
                a.Subs[i] = sub;
                if ((string?)node.Attribute("effectname") is { } name) plan.Taken!.Named.Add((spell.Name, unit.Id, name));
            }
        }
        foreach (var (child, applied) in applies) Collect(child, applied, plan);
    }

    /// <summary>The second pass: the instant effects of <paramref name="spell"/> in document order, with the first pass's decisions.</summary>
    private static void Run(SpellContext c, SpellTemplate spell, Plan plan)
    {
        if (c.Depth > 8) return;
        var world = c.Caster.World;
        var hits = new HashSet<long>();
        var dungeonPlaced = false; // stageG: of a dungeon map's activaterandomdungeon blocks only the first that holds places an exit
        for (var i = 0; i < spell.Effects.Count; i++)
        {
            var node = spell.Effects[i];
            if (!Runs(plan, c, node)) continue;
            var tag = node.Name.LocalName;
            switch (tag)
            {
                case "directattributechange":
                    if (!Attribute(node, spell)) break;
                    var struck = TargetsHolding(plan, c, node);
                    foreach (var target in struck)
                    {
                        var hitContext = Targeted(Counted(c, node, struck.Count), target);
                        Events(hitContext, node, plan, Blocked(plan, c, spell, UnitOf(c, target)) ? Landed.Blocked
                            : Change(hitContext, spell, node, target, Radius(node) > 0 ? HitOrigin.Area : HitOrigin.Direct, !c.FromArea && hits.Add(target?.Id ?? c.Caster.Id)));
                    }
                    break;
                case "attributechangeovertime":
                    if (!Attribute(node, spell)) break;
                    var burning = TargetsHolding(plan, c, node);
                    foreach (var target in burning)
                        if (!Blocked(plan, c, spell, UnitOf(c, target))) OverTime(Counted(c, node, burning.Count), spell, node, i, target);
                    break;
                case "applyspell":
                    if (Sub(c, node) is not { } applied) break;
                    var reached = TargetsHolding(plan, c, node);
                    foreach (var target in reached)
                    {
                        if (UnitOf(c, target) is var unit && !SpellTargets.Kind(applied, unit)) continue;
                        var child = As(Child(Counted(c, node, reached.Count), target), node) with { Charged = Charges(node, applied), Visit = plan.Visit(c, node, unit.Id) };
                        var landed = Blocked(plan, c, spell, unit) || Blocked(plan, c, applied, unit) ? Landed.Blocked : Landed.Hit;
                        if (landed != Landed.Blocked && !plan.Late.ContainsKey((c.Visit, node, unit.Id)))
                        {
                            Run(child, applied, plan);
                            if (applied.HasOnSpellHitVfx && !applied.EmitsHitDirectly
                                && !plan.OnSpellHits.Any(h => h.Spell == applied && h.Unit == unit))
                                plan.OnSpellHits.Add((child, applied, unit));
                        }
                        Events(Targeted(c, target), node, plan, landed); // SHAPE_Q_CAST: a ferocity stack for a hit
                    }
                    break;
                case "pulsingspell":
                    if (Sub(c, node) is not { } pulsed) break;
                    var pulseSelf = (string?)node.Attribute("target") == "self";
                    if (!Blocked(plan, c, spell, pulseSelf ? c.Caster : c.Unit) && (pulseSelf || Pulsed(c, node, pulsed, c.Ticks))) Pulses(c, spell, i, node, pulsed);
                    break;
                case "removeactivespell" or "removeactiveeffects":
                    foreach (var target in TargetsHolding(plan, c, node)) // Early: run before the listing
                        if (UnitOf(c, target) is var unit && !plan.Early.Contains((c.Visit, node, unit.Id)) && !Blocked(plan, c, spell, unit)) RemoveEffects(c, node, unit);
                    break;
                case "adddestinyboardpvefame" or "awardcraftingfocus" or "awardsilver" or "generateloot" or "awardlearningpoints"
                    or "adddestinyboardgatheringfame" or "adddestinyboardfishingfame" or "repairequipment" or "addvanityconsumablecharges"
                    or "claimloresnippet": // stageR lore: an unlock scroll
                    Consumables.Award(c, node);
                    break;
                case "activaterandomdungeon": // stageG dungeons SPEC §10: a dungeon map
                    if (!dungeonPlaced) dungeonPlaced = world.Dungeons.FromMap(c.Caster, node);
                    break;
                case "multispell":
                    Multi(c, spell, node, i);
                    break;
                case "teleport":
                    Blink(c, spell, node, i);
                    break;
                case "resetcooldowns":
                    ResetCooldowns(c, node);
                    break;
                case "resurrect": // stageN revive: ResurrectionOffer to the knocked-down friend
                    foreach (var target in TargetsHolding(plan, c, node))
                        if (target is Player q && !Blocked(plan, c, spell, q))
                            Revive.Offer(c.Caster, q, SpellTemplate.Float(node, "restoration") is var r and > 0 ? r : 0.3,
                                SpellTemplate.Float(node, "time") is var t and > 0 ? t : 10, (string?)node.Attribute("removespellonresurrectanswer"), c.Ticks);
                    break;
                case "changeaggro" or "maketargettopthreat" or "matchhighestthreatlevel" or "interruptcast":
                    foreach (var target in tag == "interruptcast" ? TargetsHolding(plan, c, node) : ThreatTargets(c, node))
                        if (target is Mob mob && !Blocked(plan, c, spell, mob)) // threat acts on mobs only
                        {
                            if (tag == "interruptcast") InterruptMob(mob);
                            else Threat(c, node, mob);
                        }
                        else if (tag == "interruptcast" && UnitOf(c, target) is Player q && !Blocked(plan, c, spell, q))
                        {
                            // A Hostile player or bot (stageJ pvp-spells phase 2): an attack without damage. The caster itself: MOVEMENTSHIELD_REMOVE.
                            if (q != c.Caster && SpellTargets.Of(c.Caster, q, c.Ticks).Hostile) Pvp.Engage(c.Caster, q, c.Ticks);
                            InterruptPlayer(q, c.Ticks, "interruptcast");
                        }
                    break;
                case "spawnmob":
                    Summons.Spawn(world, c.Map, c.Caster, node, c.Target, c.Point, c.Ticks);
                    break;
                case "removespelleffectareasinarea":
                    SpellAreas.RemoveInArea(c.Caster, c.Map, c.Center, node);
                    break;
                case var _ when PassiveTags.Contains(tag):
                    break; // the worn items' passives (Systems.Passives)
                case "spelleffectarea":
                    SpellAreas.Create(c, spell, node, i);
                    break;
                case "endtransformation" or "terminatetogglespells" or "setcrowdcontroldiminishingreturns":
                    foreach (var target in TargetsHolding(plan, c, node))
                        if (UnitOf(c, target) is var unit && !Blocked(plan, c, spell, unit)) OnUnit(c, node, unit);
                    break;
                case "removespelleffectareasoftarget":
                    SpellAreas.RemoveOf(c.Caster, (string?)node.Attribute("spell"), (string?)node.Attribute("areatags"));
                    break;
                case "removespelleffectareasaffectingtarget":
                    foreach (var target in TargetsHolding(plan, c, node))
                        SpellAreas.RemoveAffecting(c.Caster, UnitOf(c, target), node);
                    break;
                case "chainspell": // the first target as the other per-unit tags: a spellimmunity for this spell skips it
                    Chain(c, node, i, unit => !Blocked(plan, c, spell, unit));
                    break;
                case "applyrandomspell":
                    foreach (var target in TargetsHolding(plan, c, node))
                        if (UnitOf(c, target) is var unit && !Blocked(plan, c, spell, unit) && PickRandom(c, node) is { } picked && SpellTargets.Kind(picked, unit))
                            Execute(Child(c, target), picked);
                    break;
                case "cancelmultispell":
                    CancelMulti(c, node);
                    break;
                case "storetargets": // stageN spells2: what the follow-up spell is cast at
                    Store(c, spell, node);
                    break;
                case "removestoredtargets":
                    RemoveStored(c, node);
                    break;
                case "setcooldowns":
                    ResetCooldowns(c, node, set: true);
                    break;
                case var _ when NoOps.Contains(tag):
                    Combat.LogOnce("noop:" + tag, $"spell effect <{tag}> of {spell.Name} is a no-op (no account unlocks yet)");
                    break;
                case "dash":
                    SpellMovement.Dash(c, spell, node, i);
                    break;
                case "dismount": // stageR: the faction mounts' spells, the transformation tome
                    foreach (var target in TargetsHolding(plan, c, node))
                        if (UnitOf(c, target) is Player q && !Blocked(plan, c, spell, q)) DismountBy(c, node, q);
                    break;
                case "escapedungeon": // stageR: an escape spell run as any spell (BUFFSHRINE_ESCAPE_DUNGEON)
                    foreach (var target in TargetsHolding(plan, c, node))
                        if (UnitOf(c, target) is Player q && !Blocked(plan, c, spell, q)) EscapeBy(q, spell);
                    break;
                case "drag":
                    Drag(plan, c, spell, node, i);
                    break;
                case "townportal":
                    TownPortals.Teleport(c.Caster, spell);
                    break;
                case "awardstanding" or "triggerpvpchallenge" or "awardpremiumdays": // stageR item spells and Day 6 premium buys
                    foreach (var target in TargetsHolding(plan, c, node))
                        if (UnitOf(c, target) is Player q && !q.IsBot && !Blocked(plan, c, spell, q))
                        {
                            if (tag == "awardstanding") AwardStanding(c, node, q);
                            else if (tag == "triggerpvpchallenge") TriggerChallenge(c, node, q);
                            else Premium.GrantDays(q, Math.Max(1, (int)SpellTemplate.Float(node, "amount", 1)), c.Ticks);
                        }
                    break;
                case "leaveisland" or "smartclusterqueuejoin":
                    Journey(c, spell, tag);
                    break;
                case "silverspawn": // stageR: the noble robes' "Make it Rain"
                    SilverSpawn(c, spell, node);
                    break;
                case "setcarriable" or "dropcarriableobject": // stageR: on top of Systems.Carriables
                    foreach (var target in TargetsHolding(plan, c, node))
                        if (UnitOf(c, target) is Player q && !Blocked(plan, c, spell, q))
                        {
                            if (tag == "setcarriable") SetCarriable(spell, node, q);
                            else DropCarriable(spell, q);
                        }
                    break;
                case "settargetforcasterownedmobs": // stageR: the fox crop's "Dressage"
                    Summons.Reposition(world, c.Map, c.Caster, node, c.Target, c.Point);
                    break;
                case var _ when OwnSystems.Contains(tag):
                    break; // stageR: their spells are cast by their own systems (OwnSystems)
                case "nop":
                    break; // markers
                default:
                    if (SpellEffects.Listed.Contains(tag)) break; // listed in the first pass; what it does is read from the list
                    Combat.LogOnce("tag:" + tag, () =>
                        $"spell effect <{tag}> is not supported yet ({world.Spells?.EffectTags().GetValueOrDefault(tag) ?? 0} uses in spells.xml): {spell.Name} skips it");
                    break;
            }
            // The nested events of the other effects: a listed one lands when it is listed (MAJESTIC_SMASH_KNOCKBACK), a marker when it reaches the
            // unit (FLAMEDASH_EXPLOSION_DAMAGE), neither through a spell immunity (AMBUSH, INVISIBLE_WALK while revealed).
            if (node.Element("Event") is not null && tag is not ("directattributechange" or "applyspell"))
                foreach (var target in TargetsHolding(plan, c, node))
                {
                    var unit = UnitOf(c, target);
                    var lands = !Blocked(plan, c, spell, unit)
                        && (!SpellEffects.Listed.Contains(tag) || plan.Applications.Any(a => a.Unit == unit && a.Spell == spell && a.Subs[i] is not null));
                    Events(Targeted(c, target), node, plan, lands ? Landed.Hit : Landed.Blocked);
                }
        }
        InForce(world, plan, spell.Id); // its effects have run: what it listed acts from now on
    }

    /// <summary>The context of a spell applied to <paramref name="target"/> (null = the caster).</summary>
    private static SpellContext Targeted(SpellContext c, IUnit? target) =>
        c with { Target = target, Point = target is null ? c.Caster.PositionAt(DateTime.UtcNow) : SpellMovement.PositionOf(target, c.Ticks) };

    /// <summary>The context of a node that reaches <paramref name="units"/>: a radius node counts its own, any other keeps the count of what led to it.</summary>
    private static SpellContext Counted(SpellContext c, XElement node, int units) => Radius(node) > 0 ? c with { Reached = new TargetCount(units) } : c;

    /// <summary>charges of an applyspell (REJUVMUSHROOM_GRENADE_EFFECT_STRONG: 3 rejuvenation charges, SPEEDARCHER_KITE: 4 enchanted arrows); null without one.</summary>
    internal static (SpellTemplate Spell, int Count)? Charges(XElement node, SpellTemplate applied) =>
        (int)SpellTemplate.Float(node, "charges") is > 0 and var n ? (applied, n) : null;

    private static SpellContext Child(SpellContext c, IUnit? target) => Targeted(c, target) with { Depth = c.Depth + 1 };

    /// <summary>castspellas="spelltarget" of an applyspell or pulsingspell (the shrine buffs, CURSEDHANDS_STACKUP's charges): the unit it runs on casts the spell, on itself.</summary>
    private static SpellContext As(SpellContext c, XElement node) =>
        (string?)node.Attribute("castspellas") == "spelltarget" && c.Target is Player q && q != c.Caster ? c with { Caster = q, Target = null } : c;

    /// <summary>
    /// The nested &lt;Event type&gt;&lt;Spell name target&gt; entries of <paramref name="node"/> for the unit of <paramref name="c"/>, which the
    /// effect hit as <paramref name="landed"/> (<see cref="SpellEvents.Wanted"/>): each runs its spells, on the caster or on that unit, while its
    /// conditions hold and at most count times (default 1) for all the units of this hit (FLAMEPILLAR: half the cooldown back once, not per
    /// enemy). Shapeshifter Q/W and ENIGMA_BLADE run their follow-up effects so, MIGHTYBLOW its reset on a kill.
    /// </summary>
    private static void Events(SpellContext c, XElement node, Plan plan, Landed landed)
    {
        if (c.Caster.World.Spells is not { } spells) return;
        foreach (var trigger in node.Elements("Event"))
        {
            if (!SpellEvents.Wanted((string?)trigger.Attribute("type"), landed) || !Holds(plan, c, trigger)) continue;
            var used = plan.Events.GetValueOrDefault(trigger);
            if (used >= Math.Max(1, (int)SpellTemplate.Float(trigger, "count", 1))) continue;
            plan.Events[trigger] = used + 1;
            foreach (var nested in trigger.Elements("Spell"))
            {
                var name = (string?)nested.Attribute("name") ?? (string?)nested.Attribute("spell");
                if (spells.Template(name) is not { } spell) continue;
                var target = (string?)nested.Attribute("target") is "Caster" or "self" ? null : c.Target;
                Execute(Child(c, target), spell);
            }
        }
    }

    private static IUnit UnitOf(SpellContext c, IUnit? target) => target ?? c.Caster;

    /// <summary>
    /// Whether a spellimmunity on <paramref name="unit"/> blocks <paramref name="spell"/> in this Execute (decided once, before
    /// it applied anything). A mob running home is immune to all (MOB_RETURNHOME's spellname "*", <see cref="Mob.Immune"/>,
    /// SPEC §3.3), also before its buff is listed.
    /// </summary>
    private static bool Blocked(Plan plan, SpellContext c, SpellTemplate spell, IUnit unit)
    {
        var key = (spell.Id, unit.Id);
        if (plan.Blocked.TryGetValue(key, out var b)) return b is not null || plan.Kept.Contains(key);
        if (SpellEffects.Kept(unit, spell, c.Caster.Id, c.AbilityPower, c.Caster.World.GameNow)) // the stacking rules: no CastHit of an immunity
        {
            plan.Blocked[key] = null;
            plan.Kept.Add(key);
            return true;
        }
        var blocked = unit is Mob { Immune: true } || SpellEffects.Immune(unit, spell, c.Caster.World.GameNow)
            || c.Caster.World.Modules.EffectBlocked(c, spell, unit); // the modules' Spells.OnBeforeEffect (Cancel)
        plan.Blocked[key] = blocked ? (unit, c.Caster.Id, c.CounterOf(spell)) : null;
        if (blocked) Log.Debug("combat", $"{spell} on #{unit.Id} is blocked by a spell immunity");
        if (blocked) c.Caster.World.Modules.SpellAvoided(c.Caster, spell, unit, c.Caster.World.GameNow); // Combat.OnHitAvoided
        else if (unit != c.Caster) plan.Hit.Add(unit.Id);
        return blocked;
    }

    /// <summary>Whether the effect changes health or energy (the attributes so far; others are logged once).</summary>
    private static bool Attribute(XElement node, SpellTemplate spell)
    {
        var attribute = (string?)node.Attribute("attribute") ?? "";
        if (attribute is "health" or "energy") return true;
        Combat.LogOnce("attr:" + attribute, $"spell effect on attribute '{attribute}' is not supported yet: {spell.Name} skips it");
        return false;
    }

    private static float Radius(XElement node) => SpellTemplate.Float(node, "effectarearadius");

    /// <summary>
    /// Who an effect node acts on (stageJ pvp-spells SPEC §2.5; null in the list = the caster): target "self" the caster; with
    /// effectarearadius every unit within it (+ its collision radius) of the centre that matches the node's class
    /// (<see cref="SpellTargets.Effect"/>: enemy the attackable mobs, friendall the caster and its Friends, enemymobs / enemyplayers by
    /// kind; <see cref="Around"/>); else the context's unit (its target, or the caster) when it matches. The class is read for mobs too
    /// (phase 0: HELL_ARROW_DAMAGE's enemyplayers node no longer hits a mob). An empty or unknown class, and a ground cast's own node
    /// (its dummy, the vanity dice), keep the reading of before: enemy with a target in the context, else the caster. A radius node with
    /// maxeffectareatargets reaches that many at most (<see cref="Nearest"/>).
    /// </summary>
    private static List<IUnit?> Targets(SpellContext c, XElement node) => Nearest(c, node, AllTargets(c, node));

    /// <summary>
    /// maxeffectareatargets of a radius node (CIRCLEOFLIFE 15, HOLYEXPLOSION_EFFECT 10, ARCANE_METEOR 3, TRIPLE_KICK 1; 0 = no limit, the
    /// client's default, bi6.oh; spell-check SPEC §2.5): the units nearest to the centre [infer: the data names only the number], the
    /// caster first among the equally near.
    /// </summary>
    private static List<IUnit?> Nearest(SpellContext c, XElement node, List<IUnit?> units)
    {
        var max = Radius(node) > 0 ? (int)SpellTemplate.Float(node, "maxeffectareatargets") : 0;
        if (max <= 0 || units.Count <= max) return units;
        var center = c.Center;
        return [.. units.OrderBy(u => Vector2.Distance(SpellMovement.PositionOf(u ?? c.Caster, c.Ticks), center)).ThenBy(u => u is null ? 0 : u.Id).Take(max)];
    }

    /// <summary>Everyone <see cref="Targets"/> matches, before maxeffectareatargets.</summary>
    private static List<IUnit?> AllTargets(SpellContext c, XElement node)
    {
        var name = (string?)node.Attribute("target") ?? "";
        if (name == "self") return [null];
        var cls = SpellTargets.Parse(name);
        var unread = cls is SpellTargets.Cls.None or SpellTargets.Cls.Ground;
        if (unread) cls = SpellTargets.Cls.Enemy;
        var radius = Radius(node);
        if (radius > 0) return Around(c, cls, c.Center, radius);
        if (unread && c.Target is null) return [null];
        return SpellTargets.Effect(cls, SpellTargets.Of(c.Caster, c.Unit, c.Ticks)) ? [c.Target] : [];
    }

    /// <summary>
    /// Whether <paramref name="spell"/>, run by <paramref name="caster"/>'s area on <paramref name="unit"/>, would act on that unit at all
    /// (stageJ pvp-spells SPEC §2.6): one of its nodes matches it as <see cref="Targets"/> reads the class (an empty class: enemy, or the
    /// caster itself), an applyspell node also through the applied spell (its kind, then its nodes). A target="self" node counts for the
    /// caster and for a Hostile unit: an enemy that enters sets off the owner's own part (QSTAFF_COMBO_3RDHIT's buffs, CRYSTAL_SCYTHE's
    /// cooldown, WEREWOLF_TEAR_APART's area). Conditions are not weighed. An area of class all whose effect acts on enemies only
    /// (CALTROPS_EFFECT, GROUNDMINE_EFFECT2, ARMOR_WEB_EFFECT) thus neither counts a Friend who steps in as a hit (maxeffectareatargets)
    /// nor gives the owner its self part for it nor shows the Friend a CastHits.
    /// </summary>
    internal static bool Reaches(Player caster, SpellTemplate spell, IUnit unit, long now, int depth = 0)
    {
        if (depth > 8) return false;
        var facts = SpellTargets.Of(caster, unit, now);
        foreach (var node in spell.Effects)
        {
            var name = (string?)node.Attribute("target") ?? "";
            if (name == "self")
            {
                if (facts.Self || facts.Hostile) return true;
                continue;
            }
            var cls = SpellTargets.Parse(name);
            var unread = cls is SpellTargets.Cls.None or SpellTargets.Cls.Ground;
            if (!(unread ? facts.Self || SpellTargets.Effect(SpellTargets.Cls.Enemy, facts) : SpellTargets.Effect(cls, facts))) continue;
            if (node.Name.LocalName != "applyspell") return true;
            if (caster.World.Spells?.Template((string?)node.Attribute("spell")) is { } applied && SpellTargets.Kind(applied, unit)
                && Reaches(caster, applied, unit, now, depth + 1)) return true;
        }
        return false;
    }

    /// <summary>The units within <paramref name="radius"/> (+ their collision radius) of <paramref name="center"/> that match <paramref name="cls"/> for the caster: the mobs, then the players and bots (the caster as null).</summary>
    private static List<IUnit?> Around(SpellContext c, SpellTargets.Cls cls, Vector2 center, float radius)
    {
        var found = new List<IUnit?>();
        foreach (var m in c.Map.Objects.Values.OfType<Mob>())
            if (Vector2.Distance(m.Position, center) <= radius + m.Template.CollisionRadius && SpellTargets.Effect(cls, SpellTargets.Of(c.Caster, m, c.Ticks))) found.Add(m);
        var reach = radius + c.Caster.World.CollisionRadius;
        foreach (var q in c.Map.Characters)
            if (Vector2.Distance(SpellMovement.PositionOf(q, c.Ticks), center) <= reach && SpellTargets.Effect(cls, SpellTargets.Of(c.Caster, q, c.Ticks)))
                found.Add(q == c.Caster ? null : q);
        return found;
    }

    /// <summary>
    /// One directattributechange on <paramref name="target"/> (null = the caster), × <paramref name="stacks"/> (an over-time
    /// tick of an entry with stacks): damage (change &lt; 0) on a mob = change × AP / 100 × the caster's damage bonuses × the resistance
    /// of its effecttype, with a CastHit before the HealthUpdate (once per target and spell), and with interruptscasting="true" its cast
    /// under way cancelled (HOWL_EFFECT; stageJ pvp-spells phase 0); damage on a Hostile player or bot (stageJ pvp-spells SPEC §2.5, phase 2)
    /// the same with bonusdamagevsplayers and the player's resistance through <see cref="Pvp.Damage"/> (its CastHit, its PvP checks, a
    /// reflectdamage="never" node not reflected), interruptscasting there ending its cast, channel, flag cast or execute
    /// (<see cref="InterruptPlayer"/>); a heal (change &gt; 0) on the caster or a Friend (stageJ pvp-spells
    /// SPEC §2.5, phase 1) = change × (AP / 100)^0.6634 × (1 + the caster's healbonus, buffs and worn items) × the receiver's healmodifier
    /// sum (neither with usehealingmodifiers="false"), HealthUpdate {6 the caster} to the receiver and its observers. changetype (stageD
    /// SPEC §0.2, §3.4): relativemax × the maximum, relativecurrent × the current value, relativemissing × the missing part, none of them
    /// with the ability power (the client's tooltip, biu.n3 0x1806c5e30), absolute as without one (enum value 0; SKULLCURSE_EFFECT,
    /// UNDEADARROWS_EFFECT; spell-check SPEC §2.21), no more than changevaluecap when it has one (§2.31), ignoreabilitypowerscaling the raw value. attribute="energy": the receiver's energy, EnergyUpdate {4: 2, 5 the caster}; a drain
    /// (change &lt; 0) on the caster or a Hostile player or bot (an attack: <see cref="Pvp.Engage"/>; phase 3, <see cref="DrainEnergy(Player, double, SpellTemplate, long, long, HitOrigin)"/>).
    /// </summary>
    private static Landed Change(SpellContext c, SpellTemplate spell, XElement node, IUnit? target, HitOrigin origin, bool firstHit, int stacks = 1) =>
        SpellEvents.OnDamage(node, () => ChangeNow(c, spell, node, target, origin, firstHit, stacks));

    private static Landed ChangeNow(SpellContext c, SpellTemplate spell, XElement node, IUnit? target, HitOrigin origin, bool firstHit, int stacks)
    {
        var change = SpellConditions.Value(node, "change", Facts(c) with { EffectTarget = target ?? c.Caster }) * stacks
            * AoeEscalation.Factor(c.Caster.World, node, AoeEscalation.Value, c.Reached);
        if (change == 0) return Landed.Hit;
        var energy = (string?)node.Attribute("attribute") == "energy";
        var changeType = (string?)node.Attribute("changetype") ?? "";
        var raw = SpellTemplate.Bool(node, "ignoreabilitypowerscaling");
        var plain = SpellTemplate.Bool(node, "ignorebonusdamagescaling"); // without the caster's bonuses (spell-check SPEC §2.21)
        double Relative(double scaled, float current, float max) => changeType switch
        {
            "relativemax" => Capped(change * max),
            "relativecurrent" => Capped(change * current),
            "relativemissing" => Capped(change * Math.Max(0, max - current)),
            _ => raw ? change : scaled,
        };
        // changevaluecap (PANTHER_CLAWS_MAX_DAMAGE: -0.4 of a mob's missing health, at most -150): grown with the ability power as a change is, times
        // changevaluecapabilitypowerprogressionfactor, or plain with ignorechangevaluecapabilitypowerscaling (bl4.oe 0x1806DB200, bej.b 0x180623B00).
        double Capped(double value)
        {
            if (SpellTemplate.Float(node, "changevaluecap") is var cap && cap == 0) return value;
            var most = SpellTemplate.Bool(node, "ignorechangevaluecapabilitypowerscaling") ? Math.Abs(cap)
                : Math.Abs(cap > 0 && !energy ? Combat.Heal(cap, c.AbilityPower) : Combat.SpellChange(cap, c.AbilityPower)) * SpellTemplate.Float(node, "changevaluecapabilitypowerprogressionfactor", 1);
            return Math.Clamp(value, -most, most);
        }
        if (change > 0)
        {
            // Heals and energy on the caster or a Friend (the node's class chose it); none on a mob (no player summons as friends yet, SPEC Q5).
            if ((target ?? c.Caster) is not Player p) return Landed.Blocked;
            if (energy)
            {
                GainEnergy(p, Relative(change * c.AbilityPower / 100, p.Energy.At(c.Ticks), p.Energy.Max), spell, c.Ticks, origin, c.Caster.Id);
                return Landed.Hit;
            }
            if (c.Caster != p) PvpDetails.Healed(c.Caster, p, c.Ticks); // stageP: healing sickness by distinct healers, before this heal
            var amount = Relative(Combat.Heal(change, c.AbilityPower), p.Health.At(c.Ticks), p.Health.Max);
            if (SpellTemplate.Bool(node, "usehealingmodifiers", true)) amount *= (plain ? 1 : Combat.HealBonusFactor(c.Caster, c.Ticks)) * SpellEffects.HealFactor(p, c.Ticks);
            var modules = c.Caster.World.Modules; // Formulas.OnCalcHeal, Spells.OnBeforeDamage / OnAfterDamage
            if (modules.DamageEarly(c.Caster, spell, p, amount, heal: true, energy: false, origin == HitOrigin.OverTime, origin == HitOrigin.Area || c.FromArea, magic: true) is not { } healed) return Landed.Blocked;
            var healLate = modules.WantsDamageLate(spell);
            var healBefore = healLate ? Modules.ModuleHost.HealthOf(p, c.Caster.World.GameNow) : 0;
            Combat.HealPlayer(c.Caster, p, healed, origin, spell.Id, c.Ticks);
            if (healLate) modules.DamageLate(c.Caster, spell, p, healBefore, heal: true, energy: false, origin == HitOrigin.OverTime, origin == HitOrigin.Area || c.FromArea, magic: true);
            return Landed.Hit;
        }
        if (energy)
        {
            // Energy drain (stageJ pvp-spells SPEC §2.5, phase 3): the caster's own (HYPER_FOCUS) or a Hostile player's or bot's (the node's
            // class chose it; the PvP rules again at the hit, an attack without damage: Pvp.Engage). Every negative energy node a player
            // can cast today is target="self"; the other-player path waits for a spell that drains others. A mob's energy: not modelled.
            if ((target ?? c.Caster) is not Player drained) return Landed.Blocked;
            if (drained != c.Caster)
            {
                if (Pvp.Refusal(c.Caster, drained, c.Ticks) is not null) return Landed.Blocked;
                Pvp.Engage(c.Caster, drained, c.Ticks, origin);
            }
            var amount = -Relative(change * c.AbilityPower / 100, drained.Energy.At(c.Ticks), drained.Energy.Max);
            if (drained == c.Caster) DrainEnergy(c, spell, amount, origin);
            else DrainEnergy(drained, amount, spell, c.Caster.Id, c.Ticks, origin);
            return Landed.Hit;
        }
        var type = TypeOf(node);
        var ignoreArmor = SpellTemplate.Bool(node, "ignorearmor");
        if (target is Player q && q != c.Caster)
        {
            // A Hostile player or bot (the node's class chose it; stageJ pvp-spells SPEC §2.5, phase 2): through Pvp.Damage, which checks the
            // PvP rules again at the hit, × bonusdamagevsplayers, its armour or magic resistance and bonusdefensevsplayers.
            var dealt = Relative(Combat.SpellChange(change, c.AbilityPower) * (plain ? 1 : SpellEffects.DealtFactor(c.Caster, spell: true, type, vsPlayer: true, c.Ticks)),
                q.Health.At(c.Ticks), q.Health.Max);
            var cast = firstHit ? Combat.CastHit(q.Id, c.Caster.Id, spell.Id, c.CounterOf(spell)) : null;
            var lands = Pvp.Refusal(c.Caster, q, c.Ticks) is null;
            var pvpModules = c.Caster.World.Modules; // Spells.OnBeforeDamage / OnAfterDamage
            var area = origin == HitOrigin.Area || c.FromArea;
            var resistance = ignoreArmor ? 1 : Combat.ResistanceOf(q, type);
            if (pvpModules.DamageEarly(c.Caster, spell, q, -dealt * resistance, heal: false, energy: false, origin == HitOrigin.OverTime, area, type == EffectType.Magic) is not { } pvpDamage)
            {
                if (cast is not null) q.SendAround(cast);
                return Landed.Blocked; // the CastHit still goes out: the client shows the hit, no damage
            }
            var healthBefore = q.Health.At(c.Ticks);
            var open = lands && healthBefore > 0 && !q.Combat.Untouchable && !SpellEffects.Invincible(q, c.Ticks) && !SpellEffects.NotHittable(q, c.Ticks);
            var pvpLate = pvpModules.WantsDamageLate(spell);
            var pvpBefore = pvpLate ? Modules.ModuleHost.HealthOf(q, c.Caster.World.GameNow) : 0;
            Pvp.Damage(c.Caster, q, pvpDamage, type, origin, spell.Id, c.Ticks, cast,
                reflectable: (string?)node.Attribute("reflectdamage") != "never");
            if (pvpLate) pvpModules.DamageLate(c.Caster, spell, q, pvpBefore, heal: false, energy: false, origin == HitOrigin.OverTime, area, type == EffectType.Magic);
            if (lands && SpellTemplate.Bool(node, "interruptscasting")) InterruptPlayer(q, c.Ticks, "interruptscasting"); // after the hit, as on a mob
            return DamageLanded(c, spell, node, target, healthBefore, q.Health.At(c.Ticks), origin, open, q.Combat.Down is not null || q.Map != c.Map || q.Health.At(c.Ticks) <= 0);
        }
        if ((target ?? c.Caster) is Player self && self == c.Caster)
        {
            var amount = Relative(Combat.SpellChange(change, c.AbilityPower), self.Health.At(c.Ticks), self.Health.Max);
            if (!ignoreArmor) amount *= Combat.ResistanceOf(self, type);
            var cast = firstHit ? Combat.CastHit(self.Id, self.Id, spell.Id, c.CounterOf(spell)) : null;
            var modules = c.Caster.World.Modules;
            var area = origin == HitOrigin.Area || c.FromArea;
            if (modules.DamageEarly(c.Caster, spell, self, -amount, heal: false, energy: false,
                    origin == HitOrigin.OverTime, area, type == EffectType.Magic) is not { } selfDamage)
            {
                if (cast is not null) self.SendAround(cast);
                return Landed.Blocked;
            }
            var healthBefore = self.Health.At(c.Ticks);
            var late = modules.WantsDamageLate(spell);
            var before = late ? Modules.ModuleHost.HealthOf(self, c.Caster.World.GameNow) : 0;
            Combat.DamageSelf(self, selfDamage, type, origin, spell.Id, c.Ticks, cast);
            if (late)
                modules.DamageLate(c.Caster, spell, self, before, heal: false, energy: false,
                    origin == HitOrigin.OverTime, area, type == EffectType.Magic);
            return DamageLanded(c, spell, node, target, healthBefore, self.Health.At(c.Ticks), origin, open: true, killed: false);
        }
        if (target is not Mob mob) return Landed.Blocked;
        var value = Relative(Combat.SpellChange(change, c.AbilityPower)
            * (plain ? 1 : SpellEffects.DealtFactor(c.Caster, spell: true, type, vsPlayer: false, c.Ticks)),
            mob.Health.At(c.Ticks), mob.Health.Max);
        var hit = firstHit ? Combat.CastHit(mob.Id, c.Caster.Id, spell.Id, c.CounterOf(spell)) : null;
        var mobModules = c.Caster.World.Modules; // Spells.OnBeforeDamage / OnAfterDamage
        var inArea = origin == HitOrigin.Area || c.FromArea;
        var mobResistance = ignoreArmor ? 1 : Combat.ResistanceOf(mob, type);
        if (mobModules.DamageEarly(c.Caster, spell, mob, -value * mobResistance, heal: false, energy: false, origin == HitOrigin.OverTime, inArea, type == EffectType.Magic) is not { } mobDamage)
        {
            if (hit is not null) mob.Map?.SendToObservers(mob, hit); // the CastHit still goes out: the client shows the hit, no damage
            return Landed.Blocked;
        }
        var mobHealthBefore = mob.Health.At(c.Ticks);
        var openMob = mob is { Attackable: true, Immune: false, Dead: false } && mob.FoeOf(c.Caster) && !SpellEffects.Invincible(mob, c.Ticks) && !SpellEffects.NotHittable(mob, c.Ticks);
        var mobLate = mobModules.WantsDamageLate(spell);
        var mobBefore = mobLate ? Modules.ModuleHost.HealthOf(mob, c.Caster.World.GameNow) : 0;
        Combat.Damage(c.Caster, mob, mobDamage, type, origin, spell.Id, c.Ticks, hit);
        if (mobLate) mobModules.DamageLate(c.Caster, spell, mob, mobBefore, heal: false, energy: false, origin == HitOrigin.OverTime, inArea, type == EffectType.Magic);
        if (SpellTemplate.Bool(node, "interruptscasting") && mob.Attackable) InterruptMob(mob); // as interruptcast, after the hit
        return DamageLanded(c, spell, node, target, mobHealthBefore, mob.Health.At(c.Ticks), origin, openMob, mob.Dead);
    }

    /// <summary>
    /// The damage type of a directattributechange / attributechangeovertime node: its effecttype, magic without one (the client's parsers
    /// bl4.oh and bjw.oh default to EffectType.Magic 2; analysis/work/spell-check SPEC §2.1). 40 damage nodes of the item spells have none: the cursed, frost,
    /// holy staffs and more; before, they were read as physical and met the armour instead of the magic resistance.
    /// </summary>
    internal static EffectType TypeOf(XElement node) => (string?)node.Attribute("effecttype") == "physical" ? EffectType.Physical : EffectType.Magic;

    /// <summary>
    /// The health damage of one node landed: <paramref name="before"/> − <paramref name="after"/> is the life actually lost after
    /// resistance, PvP mitigation, shields, health floors and module hooks. attributestealfactor heals the caster by that share,
    /// after the victim's HealthUpdate so a lifesteal hit produces the victim update first (BLOODTHIRSTYBLADE, DYNAMIC_CURSE_LEATHER,
    /// the werewolf and lifesteal-aura effects). What it tells the nested events: a hit on a damage shield is a successful one that cost no
    /// health (the client has onDealDamage and onDealHealthDamage beside onSuccessfullHit [infer]); one that the rules, an invincibility or
    /// nothittable refused (not <paramref name="open"/>) is none.
    /// </summary>
    private static Landed DamageLanded(SpellContext c, SpellTemplate spell, XElement node, IUnit? target, double before, double after, HitOrigin origin, bool open, bool killed)
    {
        var lost = Math.Max(0, before - after);
        var factor = SpellTemplate.Float(node, "attributestealfactor");
        if (lost > 0 && factor > 0 && UnitOf(c, target) != c.Caster)
            Combat.HealPlayer(c.Caster, c.Caster, lost * factor, origin, spell.Id, c.Ticks);
        return !open ? Landed.Blocked : Landed.Hit | Landed.Damage | (lost > 0 ? Landed.Health : 0) | (killed ? Landed.Kill : 0);
    }

    /// <summary>
    /// <paramref name="amount"/> energy for <paramref name="p"/> by <paramref name="spell"/> (ENERGY_BARRIER_MANA, the energy
    /// potions): up to the maximum; EnergyUpdate (8) {0 me, 1 ticks, 2 +gain, 3 energy, 4 origin, 5 me (<paramref name="source"/>: a
    /// Friend's spell names its caster, stageJ pvp-spells SPEC §2.5 [inference]), 6 spell} to it and its observers (captured +10 with
    /// key 4 = 2). StageD consumables SPEC §4.1: key 4 is 2 direct and 5 over time; key 2 is the
    /// unclamped gain (POTION_ENERGY_P3 +127 at full energy 342/342), rounded when direct (0.371 × 342 = 126.88 → 127), not over
    /// time (0.053 × 342 → 18.125999).
    /// </summary>
    internal static void GainEnergy(Player p, double amount, SpellTemplate spell, long ticks, HitOrigin origin, long source = 0)
    {
        if (p.Combat.Down is not null) return;
        var overTime = origin == HitOrigin.OverTime;
        var gain = Math.Max(0, overTime ? (float)amount : Combat.Rounded(amount));
        var energyBefore = p.Energy.At(ticks);
        var after = Math.Min(p.Energy.Max, energyBefore + gain);
        p.Energy.Set(after, Math.Max(ticks, p.Energy.Stamp));
        p.World.Modules.EnergyChanged(p, energyBefore, after, source != 0 ? source : p.Id, spell.Id); // Units.OnEnergyChange
        p.SendAround(new EnergyUpdateEvent { ddn = p.Id, b5b = ticks, b5c = gain, b5d = after, b5e = (byte)(overTime ? 5 : 2), b5f = source != 0 ? source : p.Id, b5g = spell.Id });
    }

    /// <summary>
    /// <paramref name="amount"/> energy the caster's own spell takes from it (HYPER_FOCUS and IMMORTAL: −2 % of the maximum per
    /// second): EnergyUpdate {0 me, 1 ticks, 2 −amount, 3 energy, 4 origin (5 over time, 2 direct), 5 me, 6 spell} as
    /// <see cref="GainEnergy"/>. A toggle whose next tick can no longer be paid ends (<see cref="EndToggle"/>, energy exhaustion).
    /// </summary>
    private static void DrainEnergy(SpellContext c, SpellTemplate spell, double amount, HitOrigin origin)
    {
        var p = c.Caster;
        if (p.Combat.Down is not null || amount <= 0) return;
        var after = DrainEnergy(p, amount, spell, p.Id, c.Ticks, origin);
        if (c.Toggle is { Over: false } toggle && after < amount) EndToggle(p, toggle, ToggleEnd.NoEnergy);
    }

    /// <summary>
    /// <paramref name="amount"/> energy taken from <paramref name="p"/> (a player or a bot; stageJ pvp-spells SPEC §2.5, phase 3:
    /// a Hostile player's by a player's spell, a player's by a mob's, UNDEAD_HARVESTER_ENERGY_DRAIN −10 % of the maximum) down to 0:
    /// EnergyUpdate (8) {0 p, 1 ticks, 2 −taken, 3 energy, 4 origin (5 over time, 2 direct), 5 <paramref name="source"/> (the caster
    /// [inference], as a Friend's gain names it), 6 spell} to it and its observers. A knocked-down player loses none. Returns the energy left.
    /// </summary>
    internal static float DrainEnergy(Player p, double amount, SpellTemplate spell, long source, long ticks, HitOrigin origin)
    {
        var before = p.Energy.At(ticks);
        if (p.Combat.Down is not null || amount <= 0) return before;
        var after = (float)Math.Max(0, before - amount);
        p.Energy.Set(after, Math.Max(ticks, p.Energy.Stamp));
        p.World.Modules.EnergyChanged(p, before, after, source, spell.Id); // Units.OnEnergyChange
        p.SendAround(new EnergyUpdateEvent
        {
            ddn = p.Id, b5b = ticks, b5c = after - before, b5d = after, b5e = (byte)(origin == HitOrigin.OverTime ? 5 : 2), b5f = source, b5g = spell.Id,
        });
        return after;
    }

    /// <summary>
    /// attributechangeovertime: count ticks, the first initialinterval after the hit, then every interval, each a change as
    /// <see cref="Change"/> with origin 5 and no CastHit (FIRESTAFFBOLT2: -4 × AP / 100, 4 ticks at +0.3, +1.3, +2.3, +3.3 s),
    /// × the stacks of its entry in the target's list (stageD SPEC §1: a second bolt within 3.3 s, ticks of 2 × the per-stack
    /// value). A new application (a stack more) drops the older ticks; the ticks stop when the entry leaves the list (the
    /// mob died or reset, a removal, the caster's knockdown).
    /// </summary>
    private static void OverTime(SpellContext c, SpellTemplate spell, XElement node, int index, IUnit? target)
    {
        var count = (int)SpellTemplate.Float(node, "count", 1);
        var first = SpellTemplate.Float(node, "initialinterval");
        var interval = SpellTemplate.Float(node, "interval", 1);
        var unit = UnitOf(c, target);
        var entry = unit.Effects.Find(spell.Id, c.Caster.Id);
        var sub = entry is not null && index < entry.Subs.Length && entry.Subs[index].Active ? entry.Subs[index] : null;
        var generation = sub is null ? 0 : ++sub.Generation;
        for (var k = 0; k < count; k++)
        {
            var ticks = c.Ticks + Seconds(first + k * interval);
            At(c.Caster.World, c.Map, ticks, () =>
            {
                if (c.Caster.Map != c.Map || c.ToggledOff || target is Player { Map: var there } && there != c.Map) return; // a Friend who left
                if (sub is not null && (entry!.Cancelled || sub.Generation != generation)) return;
                c.Caster.World.Modules.BuffTicked(unit, entry); // the modules' Buffs.OnTick
                Change(c with { Ticks = ticks }, spell, node, target, HitOrigin.OverTime, firstHit: false, entry?.Stacks ?? 1);
            });
        }
    }

    /// <summary>
    /// pulsingspell: the named spell count times, initialinterval after the hit and then every interval. target="self": on the caster.
    /// Else on the context's unit (its target, or the caster) while it still matches the node's class (<see cref="Pulsed"/>, stageJ pvp-spells
    /// SPEC §2.6): ARMOR_WEB_EFFECT's enemy pulse skips a Friend in the web, MAGICCIRCLE_PULSING's friendall pulse buffs its owner too.
    /// They stop with the entry that lists them (removed, or started anew by a new application), as <see cref="OverTime"/>'s and a mob's do
    /// (ICEROCK_COLLISION_EFFECT ends the frost path; spell-check SPEC §2.17). updatecasterposition="initialcast": the caster's place and
    /// direction stay those of the cast.
    /// </summary>
    private static void Pulses(SpellContext c, SpellTemplate spell, int index, XElement node, SpellTemplate pulsed)
    {
        var count = (int)SpellTemplate.Float(node, "count", 1);
        var first = SpellTemplate.Float(node, "initialinterval");
        var interval = SpellTemplate.Float(node, "interval", 1);
        var self = (string?)node.Attribute("target") == "self";
        // TRIPLE_KICK's self pulses carry the aimed impact; its root drag is what makes the pulse an aimed ground hit.
        // Other ground roots with self pulses (SWORD_SPIN, SPINNING_SMASH) are centred on or follow the caster.
        var selfAtAim = self && SpellTargets.Parse(c.Root.Target) == SpellTargets.Cls.Ground
            && (c.Root.Name is "TRIPLE_KICK" or "MOB_ANNIVERSARY_TRIPLE_KICK"
                || c.Root.Effects.Any(e => e.Name.LocalName == "drag" && (string?)e.Attribute("target") == "enemyplayers"));
        var entry = (self ? c.Caster : c.Unit).Effects.Find(spell.Id, c.Caster.Id);
        var sub = entry is not null && index < entry.Subs.Length && entry.Subs[index].Active ? entry.Subs[index] : null;
        var generation = sub is null ? 0 : ++sub.Generation;
        var stays = string.Equals((string?)node.Attribute("updatecasterposition"), "initialcast", StringComparison.OrdinalIgnoreCase);
        (Vector2 At, float Yaw)? stand = !stays ? c.Stand
            : (SpellMovement.PositionOf(c.Caster, c.Ticks), c.Direction is { } way && way.LengthSquared() > 1e-4f ? AI.MotionMaster.Facing(Vector2.Zero, way) : c.Caster.Facing);
        for (var k = 0; k < count; k++)
        {
            var ticks = c.Ticks + Seconds(first + k * interval);
            At(c.Caster.World, c.Map, ticks, () =>
            {
                if (c.Caster.Map != c.Map || c.ToggledOff) return;
                if (sub is not null && (entry!.Cancelled || sub.Generation != generation)) return;
                if (!self && !Pulsed(c, node, pulsed, ticks)) return;
                var point = selfAtAim ? c.Point : self ? stand?.At ?? c.Caster.PositionAt(DateTime.UtcNow) : c.Center;
                Execute(As(c with { Target = self ? null : c.Target, Point = point, Ticks = ticks, Depth = c.Depth + 1, CastEnd = 0, Stand = stand }, node), pulsed);
            });
        }
    }

    /// <summary>
    /// Whether a pulse of a non-self pulsingspell <paramref name="node"/> runs on the context's unit at <paramref name="ticks"/>: the unit
    /// (its target, or the caster) matches the node's class for the caster (<see cref="SpellTargets.Effect"/>; empty = enemy, as
    /// <see cref="Targets"/> reads it) and the pulsed spell's own class takes its kind (<see cref="SpellTargets.Kind"/>). A mob that died or
    /// went home, a Friend who left or turned Hostile no longer matches.
    /// </summary>
    private static bool Pulsed(SpellContext c, XElement node, SpellTemplate pulsed, long ticks)
    {
        var cls = SpellTargets.Parse((string?)node.Attribute("target"));
        if (cls is SpellTargets.Cls.None or SpellTargets.Cls.Ground) cls = SpellTargets.Cls.Enemy;
        var unit = c.Unit;
        if (unit is Player { Map: var there } && there != c.Map) return false;
        return SpellTargets.Effect(cls, SpellTargets.Of(c.Caster, unit, ticks)) && SpellTargets.Kind(pulsed, unit);
    }

    /// <summary>
    /// removeactivespell spell="X" (charges n: n stacks; casterchargesonly: only the caster's entries) and removeactiveeffects
    /// category="C" (every entry of that category) on <paramref name="unit"/> (stageD SPEC §3.3): the list goes out at once.
    /// </summary>
    private static bool RemoveEffects(SpellContext c, XElement node, IUnit unit, bool send = true)
    {
        var world = c.Caster.World;
        if (!SpellEffects.Remove(world, unit, Removes(node, c.Caster.Id), (int)SpellTemplate.Float(node, "charges"))) return false;
        if (!send) return true;
        SpellEffects.Send(world, unit);
        SpellEffects.Refresh(world, unit);
        return true;
    }

    /// <summary>
    /// Whether effect <paramref name="index"/> of <paramref name="spell"/> is a removal (removeactivespell, removeactiveeffects)
    /// before every sub-effect the spell lists (<see cref="SpellEffects.Listed"/>): in document order it acts before them, so it
    /// runs before the listing (<see cref="Plan.Removals"/>) and cannot take the spell's own new entry (FOOD_*: removeactiveeffects
    /// foodbuff, then the buff; stageD consumables SPEC §4.2). An applyspell counts as listing after it, wherever it stands (<see cref="Taken"/>):
    /// BUFFSHRINE_RANDOM_BUFFS removes its three buffs, then applies them again (stageN shrines SPEC §4).
    /// </summary>
    private static bool Leading(SpellTemplate spell, int index)
    {
        if (spell.Effects[index].Name.LocalName is not ("removeactivespell" or "removeactiveeffects")) return false;
        var lists = false;
        for (var i = 0; i < spell.Effects.Count; i++)
        {
            var tag = spell.Effects[i].Name.LocalName;
            if (i < index && SpellEffects.Listed.Contains(tag)) return false;
            lists |= tag == "applyspell" || SpellEffects.Listed.Contains(tag);
        }
        return lists;
    }

    /// <summary>The spell an applyspell/pulsingspell names; logged once and null when spells.xml has none.</summary>
    private static SpellTemplate? Sub(SpellContext c, XElement node)
    {
        var name = (string?)node.Attribute("spell");
        if (c.Caster.World.Spells?.Template(name) is { } sub) return sub;
        Combat.LogOnce("spell:" + name, $"spell {name} named by {c.Root.Name} is not in spells.xml");
        return null;
    }

    // ---- conditions ----

    /// <summary>
    /// Whether <paramref name="node"/> runs in this Execute: its conditions hold and its chance (applyspell chance="p") comes
    /// up; decided once per node and context target.
    /// </summary>
    private static bool Holds(Plan plan, SpellContext c, XElement node)
    {
        var key = (c.Visit, node, c.Target?.Id ?? 0);
        if (plan.Holds.TryGetValue(key, out var holds)) return holds;
        // A node that looks for its own targets looks before the hit (PROTOTYPE_ICESHIELD_EXPLOSION: the first slows, the second stuns).
        holds = Conditions(plan.Taken is null ? c : c with { Taken = node.Attribute("effectarearadius") is null ? plan.Taken : plan.Taken.Before }, node) && (node.Attribute("chance") is null || c.Map.Random.NextDouble() < SpellTemplate.Float(node, "chance", 1));
        plan.Holds[key] = holds;
        return holds;
    }

    /// <summary>Whether every condition child of <paramref name="node"/> holds (nodes without conditions always run).</summary>
    private static bool Conditions(SpellContext c, XElement node) => node.Elements().Where(IsCondition).All(e => Holds(c, e));

    /// <summary>
    /// Whether the answer of a condition of <paramref name="node"/> changes with the unit the effect reaches: who="EffectTarget", or one
    /// of the target's own (IfTargetType, IfTargetHealthPercentage, IfTargetItemTypeEquipped, IfIsTargetChanneling, …), which name nobody. The node's
    /// conditions are then asked for each unit (ARMORCHAIN_EFFECT pulls only the enemy carrying ARMORCHAIN, QS_WHIRLWIND2 disarms the
    /// players and slows the swings of the mobs round its caster, MIMIC_COOLDOWN asks for its caster's own staff; spell-check SPEC §2.34),
    /// else once, with the spell's target (<see cref="SpellContext.SpellTarget"/>). So too for a tag that acts once for the cast, on no unit
    /// of its own (POTION_MOB_RESET's changeaggro on allmobs asks for its drinker).
    /// </summary>
    private static bool EffectTargetCondition(XElement node) => !Once.Contains(node.Name.LocalName) && node.Elements().Any(TargetCondition);

    private static readonly HashSet<string> Once = new(StringComparer.Ordinal)
    {
        "spelleffectarea", "chainspell", "multispell", "storetargets", "dash", "teleport", "spawnmob",
        "changeaggro", "maketargettopthreat", "matchhighestthreatlevel",
    };

    private static bool TargetCondition(XElement condition)
    {
        var name = condition.Name.LocalName;
        return (string?)condition.Attribute("who") switch
        {
            "EffectTarget" => true,
            "Caster" or "SpellTarget" => false,
            _ => name.StartsWith("IfTarget", StringComparison.Ordinal) || name.StartsWith("IfIsTarget", StringComparison.Ordinal)
                 || (name is "not" or "and" or "or" && condition.Elements().Any(TargetCondition)),
        };
    }

    /// <summary>Whether <paramref name="node"/> does anything in this Execute: its conditions hold, those about its targets for one of them at least.</summary>
    private static bool Runs(Plan plan, SpellContext c, XElement node) =>
        EffectTargetCondition(node) ? TargetsHolding(plan, c, node).Count > 0 : Holds(plan, c, node);

    /// <summary>The node's targets that hold its target-dependent conditions in their own context.</summary>
    private static List<IUnit?> TargetsHolding(Plan plan, SpellContext c, XElement node)
    {
        if (!EffectTargetCondition(node)) return Targets(c, node);
        return Nearest(c, node, [.. AllTargets(c, node).Where(target =>
        {
            var targetContext = c with
            {
                Target = target,
                Aimed = c.SpellTarget,
                Point = target is null ? c.Point : SpellMovement.PositionOf(target, c.Ticks),
            };
            return Holds(plan, targetContext, node);
        })]);
    }

    /// <summary>Whether the conditions of <paramref name="node"/> hold for <paramref name="c"/> (a passive's trigger, <see cref="Passives.Trigger"/>).</summary>
    internal static bool ConditionsHold(SpellContext c, XElement node) => Conditions(c, node);

    private static bool IsCondition(XElement e) => e.Name.LocalName is "not" or "and" or "or" or "Event" || e.Name.LocalName.StartsWith("If", StringComparison.Ordinal);

    /// <summary>The unit a condition asks about: the caster, the spell's target, else (EffectTarget) the context's unit.</summary>
    private static IUnit Who(SpellContext c, XElement e) => (string?)e.Attribute("who") switch
    {
        "Caster" => c.Caster,
        "SpellTarget" => c.SpellTarget,
        _ => c.Unit,
    };

    /// <summary>The live entries of spell <paramref name="name"/> on <paramref name="unit"/> (casterchargesonly: only <paramref name="c"/>'s caster's).</summary>
    private static IEnumerable<ActiveSpell> Entries(SpellContext c, XElement e, IUnit unit, string? name)
    {
        var now = c.Caster.World.GameNow;
        unit.Effects.Prune(now);
        var mine = SpellTemplate.Bool(e, "casterchargesonly");
        return unit.Effects.Spells.Where(s => s.Spell.Name == name && (!mine || s.Caster == c.Caster.Id) && s.Live(now));
    }

    private static bool Holds(SpellContext c, XElement e)
    {
        var name = e.Name.LocalName;
        switch (name)
        {
            // by3.tf 0x1807bf040: true when none of its children holds (PASSIVE_CAPE_BRIDGEWATCH: not cape_cooldown, not the dismount debuff).
            case "not": return !e.Elements().Where(IsCondition).Any(x => Holds(c, x));
            case "and": return e.Elements().Where(IsCondition).All(x => Holds(c, x));
            case "or": return e.Elements().Where(IsCondition).Any(x => Holds(c, x));
            case "Event": return true; // a trigger (onSuccessfullHit): the effect runs with its hit
            case "IfTargetType": // stageJ pvp-spells SPEC §2.5, phase 0: of the context's unit (its target, else the caster)
            {
                var unit = c.Unit;
                return ((string?)e.Attribute("type") ?? "") switch
                {
                    "mob" => unit is Mob,
                    "player" => unit is Player,
                    "self" => unit == c.Caster,
                    "enemy" => SpellTargets.Of(c.Caster, unit, c.Ticks).Hostile,
                    "friendall" => SpellTargets.Of(c.Caster, unit, c.Ticks).Friend,
                    "groupmember" => unit is Player q && Pvp.SameParty(c.Caster, q),
                    "guildmember" => unit is Player g && c.Caster.World.Guilds.Same(c.Caster.Character.Id, g.Character.Id),
                    "alliancemember" => unit is Player al && c.Caster.World.Alliances.SameAlliance(c.Caster.Character.Id, al.Character.Id),
                    _ => false,
                };
            }
            case "IfChance": return c.Map.Random.NextDouble() < SpellTemplate.Float(e, "value", 1);
            case "IfTargetRange":
                if (c.Target is null) return false;
                return Compare(e, Vector2.Distance(c.Caster.PositionAt(DateTime.UtcNow), SpellMovement.PositionOf(c.Target, c.Ticks)));
            case "IfSpellActive":
                // spell, casterchargesonly, atleastcharges (stacks).
            {
                var least = Math.Max(1, (int)SpellTemplate.Float(e, "atleastcharges", 1));
                var spell = (string?)e.Attribute("spell");
                if (spell is not null && c.Taken?.Stacks.TryGetValue((spell, Who(c, e).Id), out var stacks) == true && stacks >= least) return true;
                return Entries(c, e, Who(c, e), spell).Any(s => Taken.Left(c.Taken, s) >= least);
            }
            case "IfSpellCategoryActive":
            {
                var unit = Who(c, e);
                var category = (string?)e.Attribute("category");
                var now = c.Caster.World.GameNow;
                return unit.Effects.Spells.Any(s => s.Spell.Category == category && s.Live(now) && Taken.Left(c.Taken, s) > 0);
            }
            case "IfSpellEffectActive":
            {
                var effect = (string?)e.Attribute("effectname");
                var now = c.Caster.World.GameNow;
                var spell = (string?)e.Attribute("spell");
                return (spell is not null && effect is not null && c.Taken?.Named.Contains((spell, Who(c, e).Id, effect)) == true) || Entries(c, e, Who(c, e), spell)
                    .Any(s => Taken.Left(c.Taken, s) > 0 && s.Subs.Any(sub => s.On(sub, now) && (string?)sub.Node.Attribute("effectname") == effect));
            }
            case "IfConsumeCharges":
            {
                // True, and takes the charges, when the unit has that many stacks of the spell.
                var unit = Who(c, e);
                var charges = Math.Max(1, (int)SpellTemplate.Float(e, "charges", 1));
                var spell = (string?)e.Attribute("spell");
                if (spell is not null && c.Taken is { } taken && taken.Stacks.TryGetValue((spell, unit.Id), out var put)) // with the hit's own charge
                {
                    if (put < charges) return false;
                    taken.Consumed.Add((spell, unit, c.Caster.Id, charges));
                    taken.Take(unit, s => s.Spell.Name == spell && s.Caster == c.Caster.Id, name => name == spell, charges);
                    return true;
                }
                if (Entries(c, e, unit, spell).FirstOrDefault(s => Taken.Left(c.Taken, s) >= charges) is not { } entry) return false;
                var world = c.Caster.World;
                if (SpellEffects.Remove(world, unit, s => s == entry, charges))
                {
                    SpellEffects.Send(world, unit);
                    SpellEffects.Refresh(world, unit);
                }
                return true;
            }
            case "IfTargetCCEffect": // CLEANSE: the unit is under that crowd control (stun, root, silence, slow, …)
            {
                var type = (string?)e.Attribute("type");
                return Who(c, e).Effects.On(c.Caster.World.GameNow).Any(x => x.Sub.CcType == type);
            }
            case "IfClusterArcheType": // stageG: the worldsettings archetype of the caster's cluster type (the dungeon maps: GREEN, TUNNEL, …)
            {
                var type = c.Map.Template?.Info.Type;
                string? archetype = null;
                try { archetype = type is null ? null : c.Caster.World.Clusters?.Archetypes.Of(type).Archetype; }
                catch (Exception x) when (x is InvalidDataException or IOException) { }
                var equal = string.Equals(archetype, (string?)e.Attribute("value"), StringComparison.OrdinalIgnoreCase);
                return ((string?)e.Attribute("op") ?? "equals") is "equals" or "equal" ? equal : !equal;
            }
            case "IfOwnLoadPercent": // the carried load in % (weightbonus, maxload buffs)
            {
                var load = (float)Passives.LoadPercent(c.Caster);
                if (Compare(e, load)) return true;
                // The dashes and blinks need less than 150 % (SWORD_SPIN, FLAMEDASH, …): an overloaded caster's spell runs without its move.
                Log.Info("combat", string.Create(CultureInfo.InvariantCulture,
                    $"'{c.Caster.Character.Name}' {c.Root}: load {load:0.#} % of {Passives.MaxLoad(c.Caster):0.#} kg, its <{e.Parent?.Name.LocalName}> is skipped ({(string?)e.Attribute("op")} {(string?)e.Attribute("value")} % needed)"));
                return false;
            }
            case "IfOwnHealthPercentage": // the caster's health share (the capes' low-health triggers)
                return Compare(e, c.Caster.Health.Max > 0 ? c.Caster.Health.At(c.Ticks) / c.Caster.Health.Max : 0);
            case "IfOwnEnergyPercentage": // the caster's energy share (IMMORTAL_CONDITION: less 0.02 ends the toggle)
                return Compare(e, c.Caster.Energy.Max > 0 ? c.Caster.Energy.At(c.Ticks) / c.Caster.Energy.Max : 0);
            case "IfNumberOfTargetsHit": // the units the condition's node reaches (ROOTFIELD's later ticks root only 3 or more)
                return e.Parent is { } node && Compare(e, Targets(c, node).Count);
            default:
                if (SpellConditions.Holds(e, Facts(c)) is { } known) return known;
                Combat.LogOnce("cond:" + name, $"spell condition <{name}> is not supported yet: read as false");
                return false;
        }
    }

    /// <summary><paramref name="v"/> against the condition's value with its op (<see cref="SpellConditions.Compare"/>).</summary>
    private static bool Compare(XElement e, float v) => SpellConditions.Compare(e, v);

    /// <summary>What the shared conditions are asked with: the context's unit is the effect's target.</summary>
    private static SpellConditions.Facts Facts(SpellContext c) => new(c.Caster, c.SpellTarget, c.Unit, c.Map, c.Ticks, c.ChannelTick);

    /// <summary>Seconds as GameTimeStamp ticks.</summary>
    public static long Seconds(double seconds) => (long)Math.Round(seconds * TimeSpan.TicksPerSecond);
}
