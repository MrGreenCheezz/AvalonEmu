using System.Numerics;
using AlbionLocal.Photon.Serialization;
using AlbionLocal.Server;
using AlbionLocal.Server.Bots;
using AlbionLocal.Server.Data;
using AlbionLocal.Server.Entities;
using AlbionLocal.Server.Game;
using AlbionLocal.Server.Network;
using AlbionLocal.Server.Persistence;
using AlbionLocal.Server.Protocol;
using AlbionLocal.Server.Systems;
using static AlbionLocal.SelfTest.AlbionTests;
using static AlbionLocal.SelfTest.MistsTest;

namespace AlbionLocal.SelfTest;

/// <summary>
/// The Mists, phase B (analysis/work/stageL/mists/SPEC.md §8, "SPEC" here; light: one check per item): Knightfall Abbey's layout (B1); then on
/// FakePeer sessions with a manual clock: its portal wave in a zone and the entry (B2), a boss chest and the way out (B3), the standing and the
/// City Trader's gate (B6), a portal wisp (B4), a Drifter of the population pass (B7); Brecilien's static entrance (B5); the official camp
/// free-for-all (B8).
/// </summary>
public static class MistsBTest
{
    public static IEnumerable<(string, Action)> All =>
    [
        ("mists B: hurt wisp (data, linked prop, pickup, PvP, mount lock, destination, reward, drop/hand-off)", HurtWisp),
        ("mists B: caged wisp (data, guards, channel, reward, cancellation, natural CAGED_WISPS roll)", CagedWisp),
        ("mists B: Knightfall Abbey's layout (124 room flags, 3 boss rooms 90 m apart, layers), the static entrance's mode ids, the presets", Data),
        ("mists B: a Knightfall Abbey wave, its entry, a boss chest unlocked by its boss, the standing and the trader's gate, the exit 538, a wisp's portal, a Drifter", Abbey),
        ("mists B: Brecilien's static entrance (op 477: 8 m, the push after 3 s, the 300 s block) and the official camp free-for-all (544, Hostile)", Brecilien),
    ];

    private static ClusterStore Store => Client.Clusters!;

    private static void HurtWisp()
    {
        static Vector2 PositionOf(EventData e) => e.Parameters[2] switch
        {
            Vector2 v => v,
            float[] { Length: >= 2 } a => new Vector2(a[0], a[1]),
            _ => Vector2.Zero,
        };

        var options = Store.HurtWisps.All.ToList();
        var yellow0 = options.FirstOrDefault(o => !o.Black && o.Tier == 5 && o.Rarity == 0);
        var black3 = options.FirstOrDefault(o => o.Black && o.Tier == 5 && o.Rarity == 3);
        var yellowObjective = Store.CagedObjects.Objective("PVPCHALLENGE_POWER_CRYSTAL_WISPS_YELLOW_0");
        var blackObjective = Store.CagedObjects.Objective("PVPCHALLENGE_POWER_CRYSTAL_WISPS_BLACK_3");
        Check(options.Count >= 32 && yellow0 is { Mob: "MOB_UNIQUE_POWERCRYSTAL_WISP_YELLOW_R0", Carriable: "TREASURE_WISP_YELLOW", CarriableRarity: 0 }
              && black3 is { Carriable: "TREASURE_WISP_BLACK", CarriableRarity: 3 }
              && yellowObjective is { PveKillFame: 4936.28, MinDivisor: 2, Favor: 0 } && Math.Abs(yellowObjective.StandingReward("mistcity") - 506.86) < 0.001
              && blackObjective is { PveKillFame: 23136.596 } && Math.Abs(blackObjective.Might - 1410.5395) < 0.001
              && Math.Abs(blackObjective.Favor - 743.3542) < 0.001 && Math.Abs(blackObjective.StandingReward("mistcity") - 2375.688) < 0.001
              && Store.Treasures.ClientIndex("TreasureDestination", "CRYSTAL_DESTINATION") > 1,
              $"hurt-wisp data: {options.Count} options; yellow R0 and black R3 rewards; CRYSTAL_DESTINATION index {Store.Treasures.ClientIndex("TreasureDestination", "CRYSTAL_DESTINATION")}");

        var (world, clock, dir, characters) = World(ServerConfig.PveDefaults.Mists, PvpMode.Consensual, 43);
        var t5 = RoyalT5();
        var spot = t5.DungeonMarkers.First(m => m.Type == "SOLO").Position + new Vector2(3, 0);
        var hero = Hero(characters, t5.Id, spot);
        var (s, _, _) = Join(world, hero.Id);
        Enter(world, clock, s, Portal(world, t5.Id, spot, "MISTS_SOLO_YELLOW", 0), 1);
        var (s2, peer, _) = Join(world, hero.Id);
        var me = s2.Player!;
        var map = me.Map!;
        var zone = world.Mists.Find(map.Cluster)!;
        var natural = zone.Treasures.FirstOrDefault(t => t.Subtype == "WISPS" && t.Name == "HURT_WISP");
        Check(natural is not null, $"{zone.Mode.Name}: a hurt WISPS roll is planned for {(natural?.Due - zone.Created)?.TotalSeconds:0} s");

        var spawn = world.Mists.SpawnHurtWisp(zone, map, me.PositionAt(DateTime.UtcNow) + new Vector2(4, 0), yellow0)!;
        var shown = spawn.Drop.BuildCreate(me).OfType<NewCarriableObjectEvent>().Single();
        Check(spawn.Parent.Template.Name == yellow0!.Mob && spawn.Drop.Parent == spawn.Parent
              && shown is { cum: var typeIndex, cun: 0, cuq: true, cup: var parentId }
              && typeIndex == spawn.Drop.Type.Index && parentId == spawn.Parent.Id,
              $"the static {spawn.Parent.Template.Name} has a linked {spawn.Drop.Type.Name} carriable (486 keys 3/4/6/7)");

        lock (world.Sync) s2.OnRequest(Request(new PickupCarriableObjectStartRequest { wf = world.GameNow, x3 = spawn.Drop.Id }, 30), encrypted: false);
        var pickup = peer.Responses[^1];
        Tick(world, clock, 0.6);
        var destinationEvent = peer.Events.LastOrDefault(e => Code(e) == (int)EventCodes.NewTreasureDestinationObject);
        var destination = destinationEvent is null ? Vector2.Zero : PositionOf(destinationEvent);
        Check(pickup.ReturnCode == 0 && world.Carriables.Of(me) is { Type.Name: "TREASURE_WISP_YELLOW", Rarity: 0 }
              && !map.Objects.ContainsKey(spawn.Drop.Id) && !map.Objects.ContainsKey(spawn.Parent.Id)
              && destinationEvent is not null,
              "0.5 s pickup: the prop and ground carriable go, the wisp buff stays, and 41 adds the private destination");

        var otherChar = Hero(characters, map.Cluster, destination + new Vector2(2, 0));
        var other = Join(world, otherChar.Id).Session.Player!;
        Relation forced, beforePickup;
        lock (world.Sync)
        {
            forced = Pvp.Of(me, other);
            world.Carriables.Release(me);
            beforePickup = Pvp.Of(me, other);
            Check(world.Carriables.Take(me, spawn.Drop.Type, 0), "carry restored for the delivery test");
        }
        Check(forced == Relation.Hostile && beforePickup == Relation.Friendly && Mounts.Check(me, 0)?.Contains("carrying", StringComparison.Ordinal) == true,
              $"carrying the wisp: Hostile outside the party ({forced}) and no mount; dropping it returns Friendly ({beforePickup})");
        Tick(world, clock, 0.1);
        destinationEvent = peer.Events.Last(e => Code(e) == (int)EventCodes.NewTreasureDestinationObject);
        var destinationId = Convert.ToInt64(destinationEvent.Parameters[0]);
        destination = PositionOf(destinationEvent);
        lock (world.Sync) s2.OnRequest(Request(new DeliverCarriableObjectStartRequest { wf = world.GameNow, jn = destinationId }, 34), encrypted: false);
        var farDelivery = peer.Responses[^1];
        Move(world, s2, destination + new Vector2(1, 0));
        var mark = peer.Events.Count;
        lock (world.Sync) s2.OnRequest(Request(new DeliverCarriableObjectStartRequest { wf = world.GameNow, jn = destinationId }, 35), encrypted: false);
        var startedDelivery = peer.Responses[^1];
        lock (world.Sync) s2.OnRequest(Request(new DeliverCarriableObjectCancelRequest(), 36), encrypted: false);
        Tick(world, clock, 0.1);
        Check(farDelivery.ReturnCode != 0 && startedDelivery.ReturnCode == 0 && world.Carriables.Of(me) is not null
              && peer.Events.Skip(mark).Any(e => Code(e) == (int)EventCodes.DeliverCarriableObjectCancel),
              "delivery is refused from outside reach; an accepted channel can be cancelled without losing the wisp");

        var fameBefore = me.Character.Fame;
        var standingBefore = me.Character.MistStanding;
        mark = peer.Events.Count;
        lock (world.Sync) s2.OnRequest(Request(new DeliverCarriableObjectStartRequest { wf = world.GameNow, jn = destinationId }, 31), encrypted: false);
        var delivery = peer.Responses[^1];
        Tick(world, clock, 3.1);
        var expectedFame = Combat.Fame(yellowObjective!.PveKillFame, 1, yellowObjective.MinDivisor).Gain;
        var expectedStanding = (long)Math.Round(yellowObjective.StandingReward("mistcity") * 10000);
        Check(delivery.ReturnCode == 0 && world.Carriables.Of(me) is null && me.Character.Fame == fameBefore + expectedFame
              && me.Character.MistStanding == standingBefore + expectedStanding
              && peer.Events.Skip(mark).Any(e => Code(e) == (int)EventCodes.DeliverCarriableObjectFinished)
              && peer.Events.Skip(mark).Any(e => Code(e) == (int)EventCodes.CloseTreasureDestinationObject)
              && Pvp.Of(me, other) == Relation.Friendly,
              $"delivery 304/305: 3 s, {expectedFame / 10000.0:0.##} fame, {expectedStanding / 10000.0:0.##} Brecilien standing, destination closed, PvP ended");

        var second = world.Mists.SpawnHurtWisp(zone, map, me.PositionAt(DateTime.UtcNow) + new Vector2(4, 0), yellow0)!;
        lock (world.Sync) s2.OnRequest(Request(new PickupCarriableObjectStartRequest { wf = world.GameNow, x3 = second.Drop.Id }, 33), encrypted: false);
        Tick(world, clock, 0.6);
        CarriableDrop? dropped;
        lock (world.Sync) dropped = world.Carriables.Lose(me, "test knockdown/death");
        Tick(world, clock, 0.1);
        Check(dropped is { Parent: null, Type.Name: "TREASURE_WISP_YELLOW" } && world.Carriables.Of(me) is null
              && Pvp.Of(me, other) == Relation.Friendly,
              "a lost wisp becomes an unparented ground carriable and PvP ends");
        if (dropped is not null)
        {
            Move(world, s2, dropped.Position + new Vector2(1, 0));
            lock (world.Sync) s2.OnRequest(Request(new PickupCarriableObjectStartRequest { wf = world.GameNow, x3 = dropped.Id }, 32), encrypted: false);
            Tick(world, clock, 0.6);
            Check(world.Carriables.Of(me)?.Type.Name == "TREASURE_WISP_YELLOW" && peer.Events.Count(e => Code(e) == (int)EventCodes.NewTreasureDestinationObject) >= 3,
                  "the lost wisp can be picked up again and gets a fresh destination");
        }
        if (natural is not null)
        {
            var remaining = (natural.Due - world.Now).TotalSeconds;
            if (remaining > 0) Tick(world, clock, remaining + 1);
            Check(map.Objects.Values.OfType<CarriableDrop>().Any(d => d.Type.Name.StartsWith(Mists.HurtWispPrefix, StringComparison.Ordinal)),
                  "the natural WISPS treasure roll spawned a hurt wisp carriable");
        }
        Done(world, characters, dir);
    }

    private static void CagedWisp()
    {
        var data = Store.CagedObjects;
        var morgana = data.Find("CAGED_WISP_MORGANA");
        var heretic = data.Find("CAGED_WISP_HERETIC");
        var undead = data.Find("CAGED_WISP_UNDEAD");
        var reward = morgana is null ? null : data.ObjectiveFor(morgana, "mistsyellow");
        Check(morgana is { Index: 0, OpenDurationSeconds: 3 } && heretic is { Index: 1 } && undead is { Index: 2 }
              && reward is { Name: "PVPCHALLENGE_MISTS_CAGED_WISP", PveKillFame: 1560, PveKillFameTier: 4, MinDivisor: 2 }
              && Math.Abs(reward.StandingReward("mistcity") - 160) < 0.001,
              "cagedobjects ids 0/1/2, 3 s open; PVPCHALLENGE_MISTS_CAGED_WISP fame 1560/2 and Brecilien standing 160");

        var (world, clock, dir, characters) = World(ServerConfig.PveDefaults.Mists, PvpMode.Consensual, 42);
        world.MistsSettings = world.MistsSettings with { CagedWispChance = 1 };
        var t5 = RoyalT5();
        var spot = t5.DungeonMarkers.First(m => m.Type == "SOLO").Position + new Vector2(3, 0);
        var hero = Hero(characters, t5.Id, spot);
        var (s, _, _) = Join(world, hero.Id);
        Enter(world, clock, s, Portal(world, t5.Id, spot, "MISTS_SOLO_YELLOW", 0), 1);
        var (s2, peer, _) = Join(world, hero.Id);
        var me = s2.Player!;
        var map = me.Map!;
        var zone = world.Mists.Find(map.Cluster)!;
        var wild = zone.Treasures.FirstOrDefault(t => t.Subtype == "CAGED_WISPS");
        Check(wild is not null, $"{zone.Mode.Name}: an independent caged-wisp roll is planned for {(wild?.Due - zone.Created)?.TotalSeconds:0} s");

        var mobs = map.Objects.Values.OfType<Mob>().Where(m => !m.Dead && !m.Removed).Select(m => m.Position).ToList();
        var min = map.Template!.Origin + new Vector2(30);
        var max = map.Template.Origin + map.Template.Size - new Vector2(30);
        var at = (from x in Enumerable.Range(0, 40)
                  from z in Enumerable.Range(0, 40)
                  let p = min + new Vector2(x * 12, z * 12)
                  where p.X <= max.X && p.Y <= max.Y && mobs.All(m => Vector2.Distance(m, p) > Mists.CagedWispGuardRadius + 2)
                  select p).First();
        Mob guard;
        MistsCagedWispObject cage;
        lock (world.Sync)
        {
            var template = map.Objects.Values.OfType<Mob>().FirstOrDefault()?.Template
                           ?? Store.Mobs.All.First(m => m.Faction.Length > 0 && !m.Faction.Equals("WISPS", StringComparison.OrdinalIgnoreCase));
            guard = SpawnManager.SpawnAt(map, template, at, 0, world);
            cage = world.Mists.SpawnCagedWisp(zone, map, at)!;
        }
        var shown = cage.BuildCreate(me).OfType<NewCagedObjectEvent>().Single();
        Check(cage.State == CagedObjectState.Protected && shown.eeq == cage.Definition.Index
              && shown.eet == "CAGED_WISP_" + zone.Build.Faction && shown.eeu == 0
              && Vector2.Distance(shown.eer, at) < 0.01f,
              $"532 {{1 {shown.eeq}, 4 {shown.eet}, 5 {shown.eeu}}}; the guard keeps it Protected");

        Move(world, s2, at + new Vector2(10, 0));
        lock (world.Sync) s2.OnRequest(Request(new DoSimpleActionStartRequest { wf = world.GameNow, jt = 7, ju = Mists.OpenCagedWispAction, jv = cage.Id }, 20), encrypted: false);
        var far = peer.Responses[^1];
        Move(world, s2, at + new Vector2(2, 0));
        lock (world.Sync) s2.OnRequest(Request(new DoSimpleActionStartRequest { wf = world.GameNow, jt = 8, ju = Mists.OpenCagedWispAction, jv = cage.Id }, 21), encrypted: false);
        var guarded = peer.Responses[^1];
        Check(far.ReturnCode != 0 && guarded.ReturnCode != 0 && cage.State == CagedObjectState.Protected,
              $"out of reach refused ({far.ReturnCode}); guards still stand refused ({guarded.ReturnCode})");

        lock (world.Sync) Combat.Damage(me, guard, 1e9, EffectType.Physical, HitOrigin.Direct, 0, world.GameNow);
        Tick(world, clock, 0.1);
        Check(cage.State == CagedObjectState.Closed, "the guard dead: 533 moves the cage Protected -> Closed");

        var mark = peer.Events.Count;
        var fameBefore = me.Character.Fame;
        var standingBefore = me.Character.MistStanding;
        lock (world.Sync) s2.OnRequest(Request(new DoSimpleActionStartRequest { wf = world.GameNow, jt = 9, ju = Mists.OpenCagedWispAction, jv = cage.Id }, 22), encrypted: false);
        var started = peer.Responses[^1];
        Tick(world, clock, 3.1);
        var events = peer.Events.Skip(mark).ToList();
        var opened = events.FirstOrDefault(e => Code(e) == (int)EventCodes.CagedObjectStateUpdated);
        var finished = events.FirstOrDefault(e => Code(e) == (int)EventCodes.DoSimpleActionFinished);
        var fame = events.FirstOrDefault(e => Code(e) == (int)EventCodes.UpdateFame);
        var standing = events.FirstOrDefault(e => Code(e) == (int)EventCodes.UpdateStanding);
        Check(started.ReturnCode == 0 && cage.State == CagedObjectState.Open
              && opened is not null && Convert.ToInt32(opened.Parameters[1]) == 2
              && finished is not null && Convert.ToInt64(finished.Parameters[3]) == cage.Id
              && fame is not null && Convert.ToInt64(fame.Parameters[2]) == 7_800_000
              && me.Character.Fame == fameBefore + 7_800_000 && me.Character.MistStanding == standingBefore + 1_600_000
              && standing is not null && Convert.ToInt64(standing.Parameters[2]) == 1_600_000,
              $"action 3: rc 0, 3 s, 533 Open, 494; +780 combat fame and +160 Brecilien standing");

        mark = peer.Events.Count;
        lock (world.Sync) s2.OnRequest(Request(new DoSimpleActionStartRequest { wf = world.GameNow, jt = 10, ju = Mists.OpenCagedWispAction, jv = cage.Id }, 23), encrypted: false);
        Check(peer.Responses[^1].ReturnCode != 0 && !peer.Events.Skip(mark).Any(e => Code(e) == (int)EventCodes.UpdateFame),
              "opening an open cage is refused and pays nothing again");

        MistsCagedWispObject second;
        lock (world.Sync) second = world.Mists.SpawnCagedWisp(zone, map, at + new Vector2(2, 0))!;
        mark = peer.Events.Count;
        lock (world.Sync) s2.OnRequest(Request(new DoSimpleActionStartRequest { wf = world.GameNow, jt = 11, ju = Mists.OpenCagedWispAction, jv = second.Id }, 24), encrypted: false);
        var secondStarted = peer.Responses[^1];
        lock (world.Sync) s2.OnRequest(Request(new DoSimpleActionCancelRequest { wf = world.GameNow, js = 11 }, 25), encrypted: false);
        Tick(world, clock, 3.1);
        Check(secondStarted.ReturnCode == 0 && second.State == CagedObjectState.Closed
              && peer.Events.Skip(mark).Any(e => Code(e) == (int)EventCodes.DoSimpleActionCancel)
              && !peer.Events.Skip(mark).Any(e => Code(e) == (int)EventCodes.DoSimpleActionFinished),
              "cancelling action 3 sends 493 and leaves the cage Closed without a reward");

        MistsCagedWispObject closing;
        lock (world.Sync) closing = world.Mists.SpawnCagedWisp(zone, map, me.PositionAt(DateTime.UtcNow) + new Vector2(4, 0))!;
        mark = peer.Events.Count;
        lock (world.Sync) s2.OnRequest(Request(new DoSimpleActionStartRequest { wf = world.GameNow, jt = 12, ju = Mists.OpenCagedWispAction, jv = closing.Id }, 26), encrypted: false);
        lock (world.Sync) world.Mists.Close(zone, "test");
        Tick(world, clock, 3.1);
        Check(closing.State == CagedObjectState.Closed && peer.Events.Skip(mark).All(e => Code(e) != (int)EventCodes.DoSimpleActionFinished)
              && peer.Events.Skip(mark).All(e => Code(e) != (int)EventCodes.UpdateFame),
              "closing the instance cancels a pending cage channel without paying");
        Done(world, characters, dir);
    }

    private static void Check(bool cond, string what) => AlbionTests.Check(cond, what);

    private static void Data()
    {
        var data = Store.Mists;
        var mode = data.Modes["MISTS_DUNGEON_SOLO_YELLOW"];
        var map = MistsGenerator.PickMap(data, mode, 0, new Random(3), tier: 6)!;
        var meta = data.DungeonMetas[map.Master];
        var layout = MistsLayout.Read(MistsGenerator.Dungeon(Store, data, mode, map, "UNDEAD", MistsIds.InstanceId(Guid.NewGuid(), mode.Type), new Random(7)).Write());
        var flags = layout.Templates is [{ Rooms: { } f }] ? f : [];
        var bosses = Enumerable.Range(0, flags.Length).Where(i => (flags[i] & MistsGenerator.RoomBoss) != 0).ToList();
        var layers = layout.Templates[0].Layers;
        bool OneSet(byte b) => (b & 7) is 1 or 2 or 4;
        bool OneKind(byte b) => (b & (MistsGenerator.RoomMobs | MistsGenerator.RoomBoss)) is MistsGenerator.RoomMobs or MistsGenerator.RoomBoss;
        Check(map.Tier == 6 && flags.Length == 124 && bosses.Count == 3 && flags.All(b => OneSet(b) && OneKind(b))
              && bosses.All(a => bosses.All(b => a == b || Vector2.Distance(meta.Rooms[a].Centre, meta.Rooms[b].Centre) >= mode.BossRoomRadius))
              && layers.Count == 248 && bosses.All(i => layers.Contains($"R#{i:000}_BOSS")) && layers.Count(l => l.EndsWith("_MOBS", StringComparison.Ordinal)) == 121
              && ClusterNameInfo.Parse(layout.Name) is { Type: 22, Tier: 6 } && layout.Id.StartsWith(MistsIds.DungeonPrefix, StringComparison.Ordinal) && layout.MiniMap.Preset == "Mists",
              $"Knightfall Abbey T{map.Tier}: {flags.Length} room flags, boss rooms {string.Join(", ", bosses)} (90 m apart), one set and one kind each, {layers.Count} layers, {layout.Name}");
        // B (SPEC §8 item 3): a resource zone: "@RESOURCEMISTS@", ClusterType 23, its MistsPlayerSpawnpoint arrivals and wisp spawns.
        var fiber = data.Modes["MISTS_RESOURCE_FIBER"];
        var resource = Store.FromLayout(MistsGenerator.Zone(Store, data, fiber, MistsGenerator.PickMap(data, fiber, 0, new Random(5))!, 0, "UNDEAD",
            MistsIds.InstanceId(Guid.NewGuid(), fiber.Type), new Random(5)));
        Check(resource.Info.Id.StartsWith(MistsIds.ResourcePrefix, StringComparison.Ordinal) && ClusterNameInfo.Parse(resource.Info.File) is { Type: 23 }
              && resource.MistsSpots.Count(x => x.Kind == "MistsSpawnpoint") >= 4 && resource.MistsSpots.Any(x => x.Kind == "mistswispspawn") && fiber.ExitsLeadTo == "MISTS_SOLO_BLACK",
              $"a resource zone {resource.Info.File}: {resource.MistsSpots.Count(x => x.Kind == "MistsSpawnpoint")} arrivals, {resource.MistsSpots.Count(x => x.Kind == "mistswispspawn")} wisp spawn(s)");
        Check(data.StaticMode(0)?.Name == "MISTS_SOLO_YELLOW" && data.StaticMode(1)?.Name == "MISTS_SOLO_YELLOW" && data.StaticMode(2)?.Name == "MISTS_SOLO_BLACK"
              && data.StaticMode(5)?.Name == "MISTS_DUO_BLACK" && data.StaticMode(7) is null
              && LoadTestConfig(Path.Combine(NewDir(), "none.json"), ["--Preset=pve"]).Mists is { StandingFactor: 2, StaticEntrance: true, DrifterNeedsRed: true }
              && LoadTestConfig(Path.Combine(NewDir(), "none.json"), ["--Preset=official"]).Mists.StandingFactor == 1,
              "op 477's mode id names the open mode 0- or 1-based (0/1 yellow, 2 black, 5 duo, 7 none); Mists:StandingFactor 2 under pve, 1 official");
    }

    /// <summary>A world of the record's config with the given mists options and Pvp:Mode, on the real client data.</summary>
    private static (World World, ManualClock Clock, string Dir, SqliteCharacterRepository Characters) World(MistsOptions options, PvpMode pvp, int seed)
    {
        var dir = NewDir();
        var characters = Repository(dir);
        var clock = new ManualClock();
        var anchor = DateTime.UtcNow.Ticks;
        var world = new World(new ServerConfig { JoinByCharacterId = true, Mists = options, PvpMode = pvp }, characters, Client.Items, Client.GameData, Client.Spells)
        {
            Sync = new object(), Clock = clock, Clusters = Store, MapSeed = seed, GameTicks = () => anchor + clock.Now.Ticks,
        };
        world.MobAi = false;
        return (world, clock, dir, characters);
    }

    private static void Done(World world, SqliteCharacterRepository characters, string dir)
    {
        world.Dispose();
        characters.Dispose();
        try { Directory.Delete(dir, true); } catch (IOException) { }
    }

    /// <summary>The answer to a ChangeCluster the build of the next zone defers (through World.Post).</summary>
    private static OperationResponse Answer(World world, ManualClock clock, FakePeer peer, int before)
    {
        world.Mists.Building().Wait(TimeSpan.FromSeconds(60));
        for (var i = 0; i < 300 && peer.Responses.Count == before; i++)
        {
            Thread.Sleep(10);
            Tick(world, clock, 0.01);
        }
        return peer.Responses[^1];
    }

    private static void Abbey()
    {
        var (world, clock, dir, characters) = World(ServerConfig.PveDefaults.Mists, PvpMode.Consensual, 31);
        var t5 = RoyalT5();
        var spot = t5.DungeonMarkers.First(m => m.Type == "SOLO").Position + new Vector2(3, 0);
        var hero = Hero(characters, t5.Id, spot);
        var (s, _, _) = Join(world, hero.Id);
        Enter(world, clock, s, Portal(world, t5.Id, spot, "MISTS_SOLO_YELLOW", 0), 1);
        var open = world.Mists.Zones.Single();
        var (s1, _, _) = Join(world, hero.Id);
        var me = s1.Player!;

        // B2: the first wave comes within initial..final block time x BlockFactor (60..300 s x 0.5): a 324 of MISTS_DUNGEON_SOLO_YELLOW; its entry.
        Check(open.NextWave is { } wave && wave <= open.Created + TimeSpan.FromSeconds(150), $"the first Knightfall Abbey wave within 150 s (at {(open.NextWave - open.Created)?.TotalSeconds:0} s)");
        Tick(world, clock, 151);
        var portal = me.Map!.Objects.Values.OfType<RandomDungeonExit>().FirstOrDefault(e => e.Info.MistsMode == "MISTS_DUNGEON_SOLO_YELLOW");
        var shown = portal?.BuildCreate(me).OfType<NewRandomDungeonExitEvent>().FirstOrDefault();
        Check(portal is not null && shown is { c83: "MISTS_DUNGEON_SOLO_YELLOW", c84: -1, c8r: null } && portal.Tier is >= 5 and <= 7 && portal.Prefab.StartsWith("SHARED_MIST_DUNGEON_ENTRANCE_", StringComparison.Ordinal),
              $"a wave's portal: 324 {{16 MISTS_DUNGEON_SOLO_YELLOW, 17 -1, no 4}}, T{portal?.Tier}, prefab {portal?.Prefab}");
        Move(world, s1, portal!.Position + new Vector2(2, 0));
        Enter(world, clock, s1, portal, 2);
        var (s2, peer2, join2) = Join(world, hero.Id);
        var abbey = world.Mists.Find(join2.a8i);
        var inside = s2.Player!;
        var doors = inside.Map!.Objects.Values.OfType<MistsDungeonExit>().Count();
        Check(abbey is { Mode.Name: "MISTS_DUNGEON_SOLO_YELLOW" } z && join2.a8i?.StartsWith(MistsIds.DungeonPrefix, StringComparison.Ordinal) == true && z.Tier == portal.Tier
              && inside.Character.DungeonReturn?.Cluster == t5.Id && doors == 14,
              $"entered {join2.a8i} (T{abbey?.Tier}), way back {inside.Character.DungeonReturn?.Cluster}, {doors} exits 538");

        // B3: a boss chest stays BossLocked until its boss dies; B6: the kill's fame raises the standing (87 {0 0, 1 total}).
        me = s2.Player!;
        var map = me.Map!;
        var locked = map.Objects.Values.OfType<LootChest>().Where(c => RandomDungeons.IsBossChest(c.SpawnpointName) && c.LockState == RandomDungeons.BossLocked).ToList();
        var chest = locked.FirstOrDefault();
        var boss = chest is null ? null : map.Objects.Values.OfType<Mob>().Where(m => m.Template.Category == "boss" && !m.Dead).MinBy(m => Vector2.Distance(m.Position, chest.Position));
        var early = map.Objects.Values.OfType<LootChest>().Count(c => c.SpawnpointName.Contains("_REWARD", StringComparison.Ordinal));
        Check(locked.Count >= 1 && boss is not null && Vector2.Distance(boss.Position, chest!.Position) < 20 && abbey!.RewardChests.Count > 0 && early == 0,
              $"{locked.Count} boss chest(s) BossLocked, the nearest boss {boss?.Template.Name}; {abbey?.RewardChests.Count} room chest(s) planned, {early} out before their room is cleared");
        Move(world, s2, boss!.Position + new Vector2(2, 0));
        lock (world.Sync) Combat.Damage(me, boss, 1e9, EffectType.Physical, HitOrigin.Direct, 0, world.GameNow);
        var standing = peer2.Events.LastOrDefault(e => Code(e) == (int)EventCodes.UpdateStanding);
        var token = Client.Items.Find("QUESTITEM_TOKEN_MISTS")!.Recipes[0];
        string? low, rich;
        bool capped;
        lock (world.Sync)
        {
            me.Character.MistStanding = 149_999L * 10000; // deterministic gate check: the roll and boss fame vary with the map seed
            low = world.Mists.TraderRefusal(me, token, 1);
            me.Character.MistStanding = 150_000L * 10000;
            me.Character.MistFavor = 675L * 10000;
            rich = world.Mists.TraderRefusal(me, token, 1);
            // At the standing's cap the favour still comes.
            var (standing0, favour0) = (me.Character.MistStanding, me.Character.MistFavor);
            me.Character.MistStanding = Mists.StandingRanks[^1] * 10000;
            world.Mists.GainStanding(me, 10_000L * 10000);
            capped = me.Character.MistFavor > favour0 && me.Character.MistStanding == Mists.StandingRanks[^1] * 10000;
            (me.Character.MistStanding, me.Character.MistFavor) = (standing0, favour0);
        }
        Check(chest!.LockState == 6 && standing is not null && Convert.ToInt32(standing.Parameters[0]) == 0 && Convert.ToInt64(standing.Parameters[2]) > 0
              && low is not null && rich is null && token.Standing is ("mistcity", 150000) && token.Currencies is [("FAVOR", 675)] && capped,
              $"the boss slain: its chest unlocked (state {chest.LockState}); 87 {{0 MistCity, 2 +{standing?.Parameters.GetValueOrDefault((byte)2)}}}; the token refused below 150 000 ({low}), sold at it; favour past the cap {capped}");

        // B3: an exit 538 leads into a zone of exitsleadtomode (MISTS_SOLO_YELLOW), answered {0, 3, 4, 5}.
        Tick(world, clock, 11);
        var exit = map.Objects.Values.OfType<MistsDungeonExit>().First();
        Move(world, s2, exit.Position);
        var n2 = peer2.Responses.Count;
        lock (world.Sync) s2.OnRequest(Request(new ChangeClusterRequest { ee = exit.Id }, 12), encrypted: false);
        var outward = Answer(world, clock, peer2, n2);
        Check(outward is { ReturnCode: 0 } && outward.Parameters[0] is string to && to.StartsWith(MistsIds.Prefix, StringComparison.Ordinal) && outward.Parameters[4] is "MISTS_SOLO_YELLOW",
              $"the exit 538: {{0 {outward.Parameters.GetValueOrDefault((byte)0)}, 4 {outward.Parameters.GetValueOrDefault((byte)4)}}}");

        // B4: a portal wisp near the player dies after its 4 s (the suicide) and leaves a 324 of its rarity; entering it gives a zone of that rarity.
        var (s3, _, join3) = Join(world, hero.Id);
        me = s3.Player!;
        var next = world.Mists.Find(join3.a8i)!;
        Mob? wisp;
        lock (world.Sync) wisp = world.Mists.SpawnWisp(next, me.Map!, next.Mode, 2, me.PositionAt(DateTime.UtcNow) + new Vector2(3, 0), next.Mode);
        Tick(world, clock, 0.1);
        Tick(world, clock, 4.1);
        var left = me.Map!.Objects.Values.OfType<RandomDungeonExit>().FirstOrDefault(e => e.Info.MistsMode == "MISTS_SOLO_YELLOW" && Vector2.Distance(e.Position, wisp!.Position) < 0.1f);
        Check(wisp is { Dead: true } && left is { Level: 2, Frozen: true }, $"the wisp {wisp?.Template.Name} burst (dead {wisp?.Dead}) into a portal of rarity {left?.Level}");
        var zones = world.Mists.Zones.ToHashSet();
        Enter(world, clock, s3, left!, 3);
        var rare = world.Mists.Zones.FirstOrDefault(z => !zones.Contains(z));
        Check(rare is { Level: 2, Mode.Name: "MISTS_SOLO_YELLOW" }, $"the wisp's portal leads into a zone of rarity {rare?.Level}");

        // B7: in pve a private zone with no Red player gets no Drifter from the population pass; a Red player does (on a route of the zone's walk
        // grid), and it is Hostile to him, never to a Blue one; the Red player Blue again, it goes.
        var (s4, _, _) = Join(world, hero.Id);
        me = s4.Player!;
        var zoneMap = me.Map!;
        var blue = Join(world, Hero(characters, zoneMap.Cluster, me.PositionAt(DateTime.UtcNow) + new Vector2(0, 3)).Id).Session.Player!;
        Player? Drifter() { lock (world.Sync) return zoneMap.Bots.Values.FirstOrDefault(b => b.Bot?.Role == BotRole.Drifter); }
        void Passes(int seconds, Func<bool> until)
        {
            for (var i = 0; i < seconds * 2 && !until(); i++)
            {
                Thread.Sleep(10);
                Tick(world, clock, 0.5);
            }
        }
        lock (world.Sync) world.Bots.Enabled = true;
        Passes(60, () => { lock (world.Sync) return world.Bots.NavOf(zoneMap) is { Usable: true }; });
        Passes(6, () => false);
        var before = Drifter();
        lock (world.Sync) me.Character.Flag = Pvp.Red;
        Passes(30, () => Drifter() is not null);
        var drifter = Drifter();
        Relation red, safe;
        lock (world.Sync) (red, safe) = drifter is null ? (Relation.Neutral, Relation.Neutral) : (BotPvp.Of(drifter, me), BotPvp.Of(drifter, blue));
        lock (world.Sync) me.Character.Flag = Pvp.Blue;
        Passes(6, () => Drifter() is null);
        Check(world.Bots.ZoneOf(zoneMap) == "Mists" && before is null && drifter is { Flag: Pvp.Red } && red == Relation.Hostile && safe != Relation.Hostile && Drifter() is null
              && zoneMap.Objects.Values.OfType<MistsUnrestrictedZone>().Count() == 0,
              $"zone class Mists ({world.Bots.NavOf(zoneMap)?.Summary()}); Blue: no Drifter; Red: {drifter?.Character.Name}, {red} to him, {safe} to the Blue one; Blue again: gone; no 544 under pve");
        Done(world, characters, dir);
    }

    private static void Brecilien()
    {
        // B5: op 477 out of 8 m refused; within: {0 now + 3 s}, the push after 3 s, a second use within 300 s refused.
        var (world, clock, dir, characters) = World(ServerConfig.PveDefaults.Mists with { UnrestrictedZones = true }, PvpMode.Consensual, 33);
        var city = Store.Get("5001");
        var gate = city.Critical.First(m => m.Type == "mistsstaticentrance").Position;
        var hero = Hero(characters, "5001", gate + new Vector2(20, 0));
        var (s, peer, _) = Join(world, hero.Id);
        var entrance = s.Player!.Map!.Objects.Values.OfType<MistsStaticEntrance>().Single();
        lock (world.Sync) s.OnRequest(Request(new MistsUseStaticEntranceRequest { wf = world.GameNow, vx = entrance.Id, vy = 0 }, 1), encrypted: false);
        var far = peer.Responses[^1];
        Move(world, s, gate + new Vector2(3, 0));
        lock (world.Sync) s.OnRequest(Request(new MistsUseStaticEntranceRequest { wf = world.GameNow, vx = entrance.Id, vy = 0 }, 2), encrypted: false);
        var near = peer.Responses[^1];
        var stamp = near.Parameters.GetValueOrDefault((byte)0) is { } v ? Convert.ToInt64(v) : 0;
        world.Mists.Building().Wait(TimeSpan.FromSeconds(60));
        Tick(world, clock, 3.1);
        var push = peer.Responses[^1];
        Check(far.ReturnCode != 0 && near.ReturnCode == 0 && Math.Abs(stamp - (world.GameNow - TimeSpan.FromSeconds(3.1).Ticks + TimeSpan.FromSeconds(3).Ticks)) < TimeSpan.TicksPerSecond / 2
              && push.Parameters[0] is string id && id.StartsWith(MistsIds.Prefix, StringComparison.Ordinal) && push.Parameters[4] is "MISTS_SOLO_YELLOW" && !push.Parameters.ContainsKey(ReservedKeys.RequestId),
              $"477 at 20 m refused ({far.ReturnCode}); at 3 m {{0 the stamp + 3 s}}; then the push {{0 {push.Parameters.GetValueOrDefault((byte)0)}, 4 MISTS_SOLO_YELLOW}}");
        var (s2, _, _) = Join(world, hero.Id);
        var zone = world.Mists.Find(s2.Player!.Map!.Cluster)!;
        lock (world.Sync) world.Mists.Close(zone, "test");
        var (s3, peer3, back) = Join(world, hero.Id);
        lock (world.Sync) s3.OnRequest(Request(new MistsUseStaticEntranceRequest { wf = world.GameNow, vx = s3.Player!.Map!.Objects.Values.OfType<MistsStaticEntrance>().Single().Id, vy = 0 }, 3), encrypted: false);
        Check(back.a8i == "5001" && Vector2.Distance(back.a8j, gate) < 8 && peer3.Responses[^1].ReturnCode != 0 && world.Mists.StaticBlockedUntil(s3.Player) is not null
              && !world.Mists.CampsUnrestricted,
              $"back in 5001 at the entrance ({back.a8j}); a second use within 300 s refused; Consensual keeps the camps restricted (UnrestrictedZones true)");
        Done(world, characters, dir);

        // B8: the official preset: a zone's camps send 544; two Blue players in the circle of a camp whose quest is under way are Hostile.
        var (off, oclock, odir, ochars) = World(new MistsOptions(), PvpMode.Official, 35);
        var t5 = RoyalT5();
        var spot = t5.DungeonMarkers.First(m => m.Type == "SOLO").Position + new Vector2(3, 0);
        var a = Hero(ochars, t5.Id, spot);
        var (sa, _, _) = Join(off, a.Id);
        Enter(off, oclock, sa, Portal(off, t5.Id, spot, "MISTS_SOLO_YELLOW", 0), 1);
        var (sa2, _, _) = Join(off, a.Id);
        var pa = sa2.Player!;
        var circle = pa.Map!.Objects.Values.OfType<MistsUnrestrictedZone>().FirstOrDefault();
        Check(circle is not null && circle.BuildCreate(pa).OfType<NewUnrestrictedPvpZoneEvent>().Single() is { dc4: > 0 } shown && shown.dc4 == circle.Radius,
              $"544 for the camps (radius {circle?.Radius})");
        var b = Hero(ochars, pa.Map.Cluster, circle!.Position + new Vector2(1, 0));
        var pb = Join(off, b.Id).Session.Player!;
        Relation outside;
        lock (off.Sync) outside = Pvp.Of(pa, pb);
        Move(off, sa2, circle.Position);
        Tick(off, oclock, 1);
        Relation inside;
        lock (off.Sync) inside = Pvp.Of(pa, pb);
        Check(outside != Relation.Hostile && inside == Relation.Hostile, $"two Blue players: {outside} with one outside, {inside} both in the circle of a camp under way");
        Done(off, ochars, odir);
    }
}
