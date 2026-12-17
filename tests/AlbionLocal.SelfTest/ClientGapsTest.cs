using System.Numerics;
using AlbionLocal.Server;
using AlbionLocal.Server.Content;
using AlbionLocal.Server.Data;
using AlbionLocal.Server.Entities;
using AlbionLocal.Server.Game;
using AlbionLocal.Server.Protocol;
using AlbionLocal.Server.Systems;
using static AlbionLocal.SelfTest.AlbionTests;
using static AlbionLocal.SelfTest.CombatTest;

namespace AlbionLocal.SelfTest;

/// <summary>The mechanics the client's data describes and the server left out until 2026-12 (analysis/work/client-gaps/SPEC.md): one focus each.</summary>
public static class ClientGapsTest
{
    public static IEnumerable<(string, Action)> All =>
    [
        ("client gaps §1: the logout takes the zone's time: city 10 s, blue zone 10 (30 with a faction flag), red zone 60, black dungeon 300; a number in the config replaces it", Logout),
        ("client gaps §2: a faction cape is made from its base cape's quality (two capes of quality 4 and 2 give a 4 and a 2), the @1 recipe takes a T4_CAPE@1 only", KeptQuality),
        ("client gaps §3: area effects grow from the third unit on (FLAMEDASH_EXPLOSION_DAMAGE the same on 1 and 2, +8 % on 3, +48 % on 8 and 9; an area's hit and a slow's time too), AoeEscalation false: never", Escalation),
        ("client gaps §4: a fire staff's series from items.xml: damage 0.8, 0.8, 1.8, the next swing after 0.617, 0.617, 1.235 s, the hit after 200, 200, 400 ms; no skipping to the third; the Caerleon guard's half damage", Series),
        ("client gaps §5: the zone's item power cap: a T8 sword of 1400 counts 1240 in a blue zone and 1400 in a red one, its bars too; the pve preset has none; the inspect window shows the full figure", ZoneCap),
        ("client gaps §6: Disarray: 23 of one guild in a black zone get ZERGDEBUFF_LVL3, their hits and stuns on a loner × 0.97, its on them whole; four mammoths make it level 8, homesickness amplifies it; none in a red zone", Disarrayed),
        ("client gaps §7: fight wear as recorded: a swing 1 off the weapon, a spell 10 off its item (NewEquipmentItem), a hit 10 off everything but the main hand in one DurabilityChanged; none at Combat:FightWear 0", Worn),
    ];

    private static void Check(bool cond, string what) => AlbionTests.Check(cond, what);

    private static AlbionLocal.Server.Data.ClusterStore Store => Client.Clusters!;

    private static string ClusterOf(string type) => Store.World.Clusters.First(c => c.Type == type).Id;

    /// <summary>The map of a world.xml cluster of type <paramref name="type"/>, loaded.</summary>
    private static Map MapOf(World world, string type)
    {
        var id = ClusterOf(type);
        lock (world.Sync)
        {
            Store.Get(id); // loaded: the map takes it at once
            var map = world.Maps.Get(id);
            world.LoadTemplate(map);
            return map;
        }
    }

    private static void Logout()
    {
        using var arena = new Arena();
        var world = arena.World;
        double In(string type, byte flag = 0) => world.LogoutTimeIn(MapOf(world, type), flag).TotalSeconds;
        Check(In("PLAYERCITY_SAFEAREA_01") == 10 && In("SAFEAREA") == 10 && In("SAFEAREA", 3) == 30 && In("SAFEAREA", Pvp.Red) == 10
              && In("OPENPVP_RED") == 60 && In("OPENPVP_RED", 3) == 60 && In("OPENPVP_BLACK_1") == 60 && In("DUNGEON_BLACK_1") == 300,
              $"city {In("PLAYERCITY_SAFEAREA_01")}, blue {In("SAFEAREA")} / {In("SAFEAREA", 3)} flagged, red {In("OPENPVP_RED")}, black {In("OPENPVP_BLACK_1")}, black dungeon {In("DUNGEON_BLACK_1")} s");
        using var fixedTime = new Arena(config: new ServerConfig { JoinByCharacterId = true, LogoutTime = TimeSpan.FromSeconds(7) });
        Check(fixedTime.World.LogoutTimeIn(MapOf(fixedTime.World, "OPENPVP_RED")).TotalSeconds == 7, "World:LogoutSeconds 7: the same everywhere");
    }

    private static void KeptQuality()
    {
        const string Cape = "T4_CAPEITEM_FW_MARTLOCK";
        var shop = Client.Clusters!.Buildings.All.First(b => b.Name.StartsWith("T8_", StringComparison.Ordinal) && b.CraftItems.Contains(Cape)).Name;
        using var town = new EconomyTest.Town(extra: shop);
        var world = town.World;
        var (session, peer, me) = town.Join("Tailor", 10_000, new InventoryItem("T4_CAPE") { Quality = 2 }, new InventoryItem("T4_CAPE") { Quality = 4 },
            new InventoryItem(Cape + "_BP", 5), new InventoryItem("T1_FACTION_HIGHLAND_TOKEN_1", 20));
        void Craft(string item, int count)
        {
            lock (world.Sync)
                session.OnRequest(Request(new ActionOnBuildingStartRequest { wf = world.GameNow, o = town.Station(shop).Id, p = 1, q = 1,
                    r = Pricing.CraftPrice(Client.Items.Find(item)!.Recipes[0], count), x = item, w = count }, 7), encrypted: false);
            town.Run(5);
        }
        IEnumerable<int> Made(string item) => me.Inventory.Bag.Items.Where(i => i.Template.Name == item).Select(i => i.Quality).Order();
        var refused = peer.Responses.Count;
        Craft(Cape + "@1", 1);
        Check(!Made(Cape + "@1").Any() && peer.Responses.Count == refused + 1 && Made("T4_CAPE").SequenceEqual([2, 4]), "the enchanted recipe does not take the plain capes");
        Craft(Cape, 2);
        Check(Made(Cape).SequenceEqual([2, 4]) && !Made("T4_CAPE").Any(), $"two faction capes of the base capes' qualities (got {string.Join(", ", Made(Cape))}; capes left {Made("T4_CAPE").Count()})");
    }

    private static void Disarrayed()
    {
        foreach (var zone in new[] { "OPENPVP_BLACK_1", "OPENPVP_RED" })
        {
            using var arena = new Arena(config: new ServerConfig { JoinByCharacterId = true, PvpResilience = false, GuildCreateCost = 0 }, pvp: Store.Archetypes.PvpOf(zone), spells: true);
            var world = arena.World;
            var horde = new List<Player>();
            for (var i = 0; i < 23; i++)
            {
                var rides = i < 4;
                arena.Setup = c =>
                {
                    c.Flag = Pvp.Red;
                    if (rides) c.Equipment[7] = new InventoryItem("T8_MOUNT_MAMMOTH_BATTLE");
                };
                horde.Add(arena.Join($"Horde{i}", new InventoryItem("T4_MAIN_SWORD")).Player);
            }
            var (_, _, lone) = arena.Join("Loner", new InventoryItem("T4_MAIN_SWORD"));
            lock (world.Sync)
            {
                Check(world.Guilds.Create(horde[0], "Horde", GuildLogo.Default, "", out _) == 0, "the guild is founded");
                var guild = world.Guilds.Of(horde[0].Character.Id)!;
                Check(world.Guilds.SetRecruitment(horde[0], new GuildRecruitment { Join = Guilds.JoinOpen }), "and open to all");
                foreach (var p in horde.Skip(1)) Check(world.Guilds.InstantJoin(p, guild.Id, out _, out _) == 0, $"{p.Character.Name} joins it");
            }
            arena.Run(21);
            string? Marker(Player p) => p.Effects.Spells.SingleOrDefault(s => s.Spell.Category == Disarray.Category)?.Spell.Name;
            float Hit(Player by, Player on)
            {
                lock (world.Sync)
                {
                    var before = on.Health.At(world.GameNow);
                    Pvp.Damage(by, on, 200, EffectType.Physical, HitOrigin.Direct, -1, world.GameNow);
                    var lost = before - on.Health.At(world.GameNow);
                    on.Health.Set(on.Health.Max, world.GameNow);
                    return lost;
                }
            }
            var (mine, its) = (Hit(horde[1], lone), Hit(lone, horde[1]));
            if (zone == "OPENPVP_RED")
            {
                Check(horde.All(p => Marker(p) is null) && mine == its, $"no Disarray in a red zone: {mine}, {its}");
                return;
            }
            Check(horde.All(p => Marker(p) == "ZERGDEBUFF_LVL3" && p.PvpState.Disarray.Level == 3) && Marker(lone) is null, $"level 3 on all 23 (got {Marker(horde[5])}), none on the loner");
            Check(its > 0 && Math.Abs(mine - its * 0.97) <= 1, $"hits: {mine} = {its} × 0.97");
            var stun = System.Xml.Linq.XElement.Parse("<stun target=\"enemy\" time=\"10\" donttriggerdiminishingreturns=\"true\" />");
            int Stun(Player by, Player on) => SpellEffects.Make(world, by, 100, 100, stun, 0, on, world.GameNow)!.DurationMs;
            Check(Math.Abs(Stun(horde[1], lone) - Stun(lone, horde[1]) * 0.97) <= 1, $"stuns: {Stun(horde[1], lone)} = {Stun(lone, horde[1])} × 0.97");
            lock (world.Sync)
            {
                foreach (var p in horde.Take(4))
                {
                    p.Character.MountedSince = world.GameNow;
                    Mounts.Restore(p);
                }
                Pvp.ApplySpell(horde[6], "PORTAL_RESTRICTION_HOMESICKNESS", world.GameNow);
            }
            arena.Run(21);
            Check(Marker(horde[5]) == "ZERGDEBUFF_LVL8" && horde[5].PvpState.Disarray.MountCost == 20 && Marker(horde[6]) == "ZERGDEBUFF_AMPLIFIED_LVL8",
                  $"mounts over the free 15 (got {Marker(horde[5])}, cost {horde[5].PvpState.Disarray.MountCost}), amplified (got {Marker(horde[6])})");
            Check(Math.Abs(Hit(horde[6], lone) - its * 0.72) <= 1, "an amplified hit × 0.72");
        }
    }

    private static void Worn()
    {
        foreach (var factor in new[] { 1.0, 0 })
        {
            using var arena = new Arena(config: new ServerConfig { JoinByCharacterId = true, FightWear = factor });
            var world = arena.World;
            arena.Setup = c => c.Equipment[1] = new InventoryItem("T4_OFF_HORN_KEEPER");
            var (session, peer, me) = arena.Join("Worn", new InventoryItem("T4_MAIN_FIRESTAFF"));
            var ghoul = arena.Spawn("T4_MOB_ROAMING_UNDEAD_GHOUL", new Vector2(1.5f, 0));
            var items = Enumerable.Range(0, me.Inventory.Equipment.Count).Select(i => me.Inventory.Equipment[i]).OfType<Item>().Where(i => i.Template.MaxDurability > 0).ToList();
            var weapon = items[0];
            double[] Lost(Action act)
            {
                var before = items.Select(i => i.DurabilityRaw).ToList();
                world.WearRoll = () => 0.05;
                lock (world.Sync) act();
                world.WearRoll = () => 0.15;
                return [.. items.Select((i, n) => (before[n] - i.DurabilityRaw) / 10000.0)];
            }
            var mark = peer.Events.Count;
            var swing = Lost(() => SpellCasts.Swing(me, ghoul, 0, world.GameNow));
            var sent = Since(peer, mark).Count(e => e.Code == EventCodes.NewEquipmentItem && L(e.P, 0) == weapon.Id && L(e.P, 8) == weapon.DurabilityRaw);
            var cast = Lost(() => FightWear.Cast(me, weapon));
            mark = peer.Events.Count;
            var hit = Lost(() => Combat.DamagePlayer(ghoul, me, 60, EffectType.Physical, HitOrigin.MeleeAutoAttack, -1, world.GameNow));
            var changed = Since(peer, mark).Where(e => e.Code == EventCodes.DurabilityChanged).ToList();
            var tick = Lost(() => Combat.DamagePlayer(ghoul, me, 10, EffectType.Physical, HitOrigin.OverTime, -1, world.GameNow));
            Check(tick.All(x => x == 0), "a tick of damage over time wears nothing");
            if (factor == 0)
            {
                Check(swing.Concat(cast).Concat(hit).All(x => x == 0) && sent == 0 && changed.Count == 0, "Combat:FightWear 0: no wear");
                continue;
            }
            Check(swing[0] == 1 && swing.Skip(1).All(x => x == 0) && sent == 1, $"a swing: {string.Join("/", swing)}, {sent} NewEquipmentItem");
            Check(cast[0] == 10 && cast.Skip(1).All(x => x == 0), $"a cast: {string.Join("/", cast)}");
            Check(items.Count > 4 && hit[0] == 0 && hit.Zip(items).Skip(1).All(x => x.First == (x.Second.Template.Mount is null ? 10 : 0)) && changed.Count == 1,
                  $"a hit received on foot: {string.Join("/", hit)}, {changed.Count} DurabilityChanged");
            var untouched = weapon.DurabilityRaw;
            lock (world.Sync) SpellCasts.Swing(me, ghoul, 0, world.GameNow);
            Check(weapon.DurabilityRaw == untouched, "nine swings in ten wear nothing");
        }
    }

    private static void ZoneCap()
    {
        ClusterPvp Of(string type) => Store.Archetypes.PvpOf(type);
        Check(Of("SAFEAREA").ItemPowerCap is { Cap: 1200, Factor: 0.2 } && Of("OPENPVP_YELLOW").ItemPowerCap is { Cap: 1200, Factor: 0.2 } && Of("OPENPVP_RED").ItemPowerCap is null
              && Of("OPENPVP_BLACK_1").ItemPowerCap is null && Of("PLAYERCITY_SAFEAREA_01").ItemPowerCap is null && Of("ARENA").ItemPowerCap is null, "the caps of the zones");
        (double Ip, float Health) In(string type, ServerConfig? config = null)
        {
            using var arena = new Arena(config: config ?? new ServerConfig { JoinByCharacterId = true }, pvp: Of(type));
            arena.Setup = c => c.Equipment[3] = new InventoryItem("T8_ARMOR_PLATE_SET1") { Quality = 5 };
            var (_, _, me) = arena.Join("Capped", new InventoryItem("T8_MAIN_SWORD@3"));
            var sword = me.Inventory.Equipment[0]!;
            var raw = Combat.ItemPower(me, sword, capped: false);
            var ip = Combat.ItemPower(me, sword);
            Check(raw == 1400 && ip == (me.ItemPowerCap is null ? raw : 1200 + (raw - 1200) * 0.2), $"{type}: T8.3 sword {raw} counts {ip}");
            return (ip, me.Health.Max);
        }
        var (blue, red, pve) = (In("SAFEAREA"), In("OPENPVP_RED"), In("SAFEAREA", ServerConfig.PveDefaults with { JoinByCharacterId = true }));
        Check(blue.Ip == 1240 && red.Ip == 1400 && pve.Ip == 1400 && blue.Health < red.Health && pve.Health == red.Health,
              $"blue {blue}, red {red}, pve preset {pve}");
    }

    private static void Series()
    {
        using var arena = new Arena();
        var world = arena.World;
        var (session, peer, me) = arena.Join("Serial", new InventoryItem("T4_MAIN_FIRESTAFF"));
        var mob = arena.Spawn("T4_MOB_ROAMING_UNDEAD_GHOUL", new Vector2(6, 0));
        var damage = new List<double>();
        var waits = new List<double>();
        void Attack(byte combo)
        {
            lock (world.Sync) mob.Health.Set(mob.Health.Max, world.GameNow);
            var mark = peer.Events.Count;
            Send(session, new AttackStartRequest { wf = world.GameNow, co = mob.Id, cp = combo });
            waits.Add(SpellCasts.SwingInterval(me) / (double)TimeSpan.TicksPerSecond);
            arena.Run(1.25);
            damage.Add(Since(peer, mark).Where(e => e.Code == EventCodes.HealthUpdate && L(e.P, 0) == mob.Id && L(e.P, 7) == -1).Sum(e => -F(e.P, 2)));
        }
        foreach (var combo in (byte[])[0, 1, 2, 0, 2]) Attack(combo);
        bool About(double a, double b) => Math.Abs(a / b - 1) < 0.05;
        Check(damage[0] > 10 && damage[1] == damage[0] && About(damage[2], damage[0] * 2.25) && damage[3] == damage[0] && damage[4] == damage[0],
              $"swings 0, 1, 2, 0 and a 2 right after a 0: {string.Join(", ", damage)}");
        Check(waits.Select(w => Math.Round(w, 3)).SequenceEqual([0.617, 0.617, 1.235, 0.617, 0.617]), $"until the next swing: {string.Join(", ", waits)} s");
        var staff = Client.Items.Find("T4_MAIN_FIRESTAFF@2")!;
        Check(staff.Attacks is { ChainSeconds: 2 } s && s.Steps.Select(x => Math.Round(360 * x.DamageTime)).SequenceEqual([200, 200, 400]) && staff.ProjectileSpeed == 30,
              "an enchanted staff keeps its base item's series and projectile (30 m/s)");
        var guard = Store.Mobs.Find("T4_MOB_CITY_CAMP_CAERLEON_GUARD_FEMALE")!;
        Check(guard.Attacks!.Steps.Select(x => x.Damage).SequenceEqual([0.5, 0.5]) && Store.Mobs.Find("T4_MOB_ROAMING_UNDEAD_MAGE") is { ProjectileSpeed: 20, Attacks: null }
              && Client.Items.Find("T4_MAIN_SWORD") is { Attacks: null, ProjectileSpeed: null }, "mobs: the guard's two half swings, the mage's projectile at the client's default 20 m/s");
    }

    private static void Escalation()
    {
        // The spell on ever more mobs around the caster: what it takes of the newest one, and how long its slow lasts there.
        List<(double Damage, int SlowMs)> Shots(string name, CombatSettings? combat, params int[] counts)
        {
            using var arena = new Arena(combat: combat);
            var world = arena.World;
            var (_, _, me) = arena.Join("Escalator", new InventoryItem("T4_MAIN_FIRESTAFF"));
            var spell = Client.Spells!.Template(name)!;
            var mobs = new List<Mob>();
            return [.. counts.Select(n =>
            {
                lock (world.Sync)
                {
                    while (mobs.Count < n) mobs.Add(arena.Spawn("T4_MOB_ROAMING_UNDEAD_GHOUL", new Vector2(1 + 0.1f * mobs.Count, 0)));
                    foreach (var m in mobs) m.Health.Set(m.Health.Max, world.GameNow);
                    SpellCasts.Execute(new SpellCasts.SpellContext(me, me.Map!, spell, 1, 100, null, me.PositionAt(DateTime.UtcNow), world.GameNow), spell);
                    return ((double)(mobs[^1].Health.Max - mobs[^1].Health.At(world.GameNow)),
                        mobs[^1].Effects.Spells.SelectMany(s => s.Subs).Where(s => s.Active && s.CcType == "slow").Select(s => s.DurationMs).FirstOrDefault());
                }
            })];
        }
        bool About(double a, double b) => Math.Abs(a / b - 1) < 0.02;
        var blast = Shots("FLAMEDASH_EXPLOSION_DAMAGE", null, 1, 2, 3, 8, 9).Select(s => s.Damage).ToList();
        Check(blast[0] > 50 && blast[1] == blast[0] && About(blast[2], blast[0] * 1.08) && About(blast[3], blast[0] * 1.48) && blast[4] == blast[3],
              $"the explosion on 1, 2, 3, 8, 9 mobs: {string.Join(", ", blast)}");
        var spin = Shots("SPINATTACK_AREA", null, 1, 3);
        Check(spin[0].Damage > 50 && About(spin[1].Damage, spin[0].Damage * 1.08), $"a spelleffectarea's hit on 1 and 3 mobs: {spin[0].Damage}, {spin[1].Damage}");
        var slow = Shots("CALTROPS_EFFECT", null, 1, 3);
        Check(slow[0].SlowMs > 0 && About(slow[1].SlowMs, slow[0].SlowMs * 1.08), $"a slow's time on 1 and 3 mobs: {slow[0].SlowMs}, {slow[1].SlowMs} ms");
        var flat = Shots("FLAMEDASH_EXPLOSION_DAMAGE", CombatSettings.Default with { AoeEscalation = false }, 1, 3);
        Check(flat[0].Damage == flat[1].Damage, "AoeEscalation false: the same on 3");
    }
}
