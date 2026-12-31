using System.Numerics;
using AlbionLocal.Photon;
using AlbionLocal.Photon.Serialization;
using AlbionLocal.Server;
using AlbionLocal.Server.Data;
using AlbionLocal.Server.Entities;
using AlbionLocal.Server.Game;
using AlbionLocal.Server.Network;
using AlbionLocal.Server.Persistence;
using AlbionLocal.Server.Protocol;
using AlbionLocal.Server.Systems;
using static AlbionLocal.SelfTest.AlbionTests;

namespace AlbionLocal.SelfTest;

/// <summary>
/// The Abyssal Depths (analysis/work/stageR/abyss/SPEC.md): helldungeons.xml and the a9c layout of a floor and its cluster; a Hell Den's entrance (638)
/// and its Open/Closed cycle (639); op 532 refused and accepted, the push into floor 1 (622, the exits), a downward exit into floor 2 and an upward
/// exit back to the Hell Den, both only from the floor's opening time on.
/// </summary>
public static class AbyssTest
{
    public static IEnumerable<(string, Action)> All =>
    [
        ("abyss: helldungeons.xml, the a9c layout of floor 1 (tail, name, client reader) and its cluster (spawns, exits, shrines, mobs)", Layout),
        ("abyss: a Hell Den's entrance (638 keys) and its Open/Closed cycle (639)", Entrance),
        ("abyss: op 532 refused (closed, mode) and accepted, the push into floor 1 (622), its exits closed until 720 s, down to floor 2, up to the Hell Den", Enter),
        ("abyss: the party binding (534-536) leads a member into the same instance; the matchmaking joins strangers, not a guild, a party or a full floor", Matchmaking),
        ("abyss shrine: soul drops, the unified three-slot shrine delivery and rewards, timed treasures, scheduled keys, the key vault and chest exit, and the soul exit", Shrine),
        ("abyss: floor 3's loot (boss chests, treasures, mob camp nodes), a boss's soul, the soul exit, the keys and key chest, the shutdown damage, the chest exit", Loot),
    ];

    private const string Den = "0000-HellDen";

    private static ClusterStore Store => Client.Clusters!;

    private static (World World, ManualClock Clock, string Dir, SqliteCharacterRepository Characters) NewWorld(int seed, double exitDelay = -1)
    {
        var dir = NewDir();
        var characters = Repository(dir);
        var clock = new ManualClock();
        var anchor = DateTime.UtcNow.Ticks;
        var world = new World(new ServerConfig { JoinByCharacterId = true, AbyssalDepthsCheckItemPower = false, GuildCreateCost = 0, AbyssalDepthsExitDelay = exitDelay }, characters, Client.Items, Client.GameData, Client.Spells)
        {
            Sync = new object(), Clock = clock, Clusters = Store, MapSeed = seed, GameTicks = () => anchor + clock.Now.Ticks,
        };
        world.MobAi = false;
        return (world, clock, dir, characters);
    }

    private static void Layout()
    {
        var data = Store.HellDungeons;
        var mode = data.ModeById(0);
        Check(data.Modes.Count == 2 && mode is { Name: "HELL_DUNGEON_DUO_ORANGE", MaxTeam: 2, ItemPower: 900 } && data.ModeById(1)?.Name == "HELL_DUNGEON_TRIO_ORANGE"
              && data.MapSets["MAPSET_DUO_ORANGE_DUNGEON"].Select(m => m.Level).SequenceEqual([0, 1, 2]) && data.StaticOpenSeconds == 300 && data.StaticCloseSeconds == 300
              && data.Masters.TryGetValue("HELLDNG_MASTER_01_LVL1", out var master) && master.Slots.Count == 6,
              "helldungeons.xml: the duo (id 0) and trio (id 1) modes, 3 floors, the 300/300 s entrance cycle; the LVL1 master with 6 slots");
        var map = data.MapAt(mode!, 0, new Random(1))!;
        var id = HellDungeonIds.InstanceId(Guid.NewGuid());
        var layout = HellDungeonGenerator.Build(Store, data, mode!, map, "HERETIC", id, new Random(3));
        var bytes = layout.Write();
        var read = HellDungeonLayout.Read(bytes);
        Check(bytes[0] == 3 && read.Id == id && read.Name == "DUO-ORANGE-HELL-DUNGEON-01_HED_HL_DED_T6_HER_ROY" && read.Mode == mode!.Name && read.Map == map.Id && read.Level == 0
              && read.Variant == "default" && read.Offset == 0 && read.MiniMap.Preset == "HELL_DUNGEON_LEVEL_ALL" && layout.Templates.Count == 7
              && read.Templates[0].Template == "HELLDNG_MASTER_01_LVL1" && layout.Templates.Skip(1).All(t => t.Folder == "DEAD" && t.Layers.Count == 1)
              && ClusterNameInfo.Parse(read.Name) is { Type: 24, Biome: 2, SubBiome: 2, Tier: 6, Continent: 1 },
              $"a9c: type 3, the name, tail {{o mode, p map, r 0, q default, s 0}}, preset HELL_DUNGEON_LEVEL_ALL, master + 6 slot templates with their rolled layer ({bytes.Length} bytes)");
        var template = Store.FromLayout(layout);
        int Count(string kind) => template.MistsSpots.Count(s => s.Kind == kind);
        Check(template.Problems.Count == 0 && Count("HellDungeonPlayerSpawnpoint") >= 2 && Count("helldungeonupwardexit") >= 2 && Count("helldungeondownwardexit") >= 5
              && Count("resurrectionshrine") >= 2 && template.MobSpawnPoints.Count > 50,
              $"its cluster: {Count("HellDungeonPlayerSpawnpoint")} spawn points, {Count("helldungeonupwardexit")} up, {Count("helldungeondownwardexit")} down, "
              + $"{Count("resurrectionshrine")} shrines, {template.MobSpawnPoints.Count} mob spawn points; problems: {string.Join("; ", template.Problems.Take(2))}");
    }

    private static Vector2 EntranceSpot()
    {
        var den = Store.Get(Den);
        var member = den.Critical.Single(m => m.Type == "helldungeonstaticentrance");
        return member.Position;
    }

    private static void Entrance()
    {
        var spot = EntranceSpot();
        var (world, clock, dir, characters) = NewWorld(5);
        var hero = MistsTest.Hero(characters, Den, spot + new Vector2(0, 3));
        var (s, peer, _) = MistsTest.Join(world, hero.Id);
        var created = peer.Events.FirstOrDefault(e => MistsTest.Code(e) == (int)EventCodes.NewHellDungeonStaticEntrance);
        var entrance = world.Abyss.Entrances.SingleOrDefault();
        Check(created is not null && entrance is { State: AbyssEntranceState.Open } && Convert.ToInt64(created.Parameters[0]) == entrance.Id
              && created.Parameters[1] is byte[] { Length: 16 } g && g.Any(x => x != 0) && created.Parameters[2] is float[] && !created.Parameters.ContainsKey(4)
              && Convert.ToInt64(created.Parameters[5]) > world.GameNow,
              $"the Join in {Den}: 638 {{0 id, 1 the member's Guid, 2 position, 4 Open (left out), 5 the next change}} (got {string.Join(", ", created?.Parameters.Select(kv => $"{kv.Key}={kv.Value?.GetType().Name}:{kv.Value}") ?? [])}; {entrance?.State})");
        MistsTest.Tick(world, clock, 301);
        var update = peer.Events.LastOrDefault(e => MistsTest.Code(e) == (int)EventCodes.UpdateHellDungeonStaticEntranceState);
        Check(entrance!.State == AbyssEntranceState.Closed && Convert.ToInt32(update?.Parameters[1]) == 1 && Convert.ToInt64(update!.Parameters[2]) == entrance.NextChange,
              "after 300 s: Closed, 639 {1 Closed, 2 the next change}");
        MistsTest.Tick(world, clock, 300);
        Check(entrance.State == AbyssEntranceState.Open, "300 s later: Open again");
        world.Dispose();
        characters.Dispose();
        try { Directory.Delete(dir, true); } catch (IOException) { }
    }

    private static void Enter()
    {
        var spot = EntranceSpot();
        var (world, clock, dir, characters) = NewWorld(7);
        var hero = MistsTest.Hero(characters, Den, spot + new Vector2(0, 3));
        var (s, peer, _) = MistsTest.Join(world, hero.Id);
        var entrance = world.Abyss.Entrances.Single();
        List<EventData> Of(FakePeer on, EventCodes code) => [.. on.Events.Where(e => MistsTest.Code(e) == (int)code)];

        lock (world.Sync) world.Abyss.Force(entrance, AbyssEntranceState.Closed, 60);
        lock (world.Sync) s.OnRequest(Request(new HellDungeonUseStaticEntranceRequest { wf = world.GameNow, pz = entrance.Id, p0 = 0 }, 2), encrypted: false);
        var closed = peer.Responses[^1];
        lock (world.Sync) world.Abyss.Force(entrance, AbyssEntranceState.Open, 600);
        lock (world.Sync) s.OnRequest(Request(new HellDungeonUseStaticEntranceRequest { wf = world.GameNow, pz = entrance.Id, p0 = 7 }, 3), encrypted: false);
        var badMode = peer.Responses[^1];
        lock (world.Sync) s.OnRequest(Request(new HellDungeonUseStaticEntranceRequest { wf = world.GameNow, pz = entrance.Id, p0 = 0 }, 4), encrypted: false);
        var used = peer.Responses[^1];
        Check(closed.ReturnCode == AbyssalDepths.EntranceClosed && Convert.ToInt64(closed.Parameters[1]) > 0 && badMode.ReturnCode == AbyssalDepths.ModeNotAllowed
              && used.ReturnCode == 0 && world.Abyss.Waiting(s.Player!),
              $"532: closed → 21282 with key 1, mode 7 → 21286, then RC 0 and the player waits (got {closed.ReturnCode}, {badMode.ReturnCode}, {used.ReturnCode})");

        MistsTest.Tick(world, clock, 3.1);
        world.Abyss.Building().Wait(TimeSpan.FromSeconds(120));
        MistsTest.Tick(world, clock, 0.1);
        var push = peer.Responses[^1];
        var floor = world.Abyss.Instances.SingleOrDefault();
        Check(floor is { Level: 0 } && Convert.ToInt32(push.Parameters[ReservedKeys.OperationCode]) == (int)OperationCodes.ChangeCluster
              && push.Parameters.Keys.Where(k => k < 250).Order().SequenceEqual(new byte[] { 0, 3, 4, 5 }) && push.Parameters[0] is string pid && pid == floor.Id
              && pid.StartsWith(HellDungeonIds.Prefix, StringComparison.Ordinal) && push.Parameters[4] is "HELL_DUNGEON_DUO_ORANGE" && Convert.ToInt32(push.Parameters[5]) == 6
              && push.Parameters[3] is byte[] bytes && HellDungeonLayout.Read(bytes).Level == 0 && s.Status == SessionStatus.Transferring,
              $"after the delay: the push {{0 @HELLDUNGEON@<guid>, 3 a9c, 4 HELL_DUNGEON_DUO_ORANGE, 5 6}} (got keys {string.Join(",", push.Parameters.Keys)})");

        var (s2, peer2, join) = MistsTest.Join(world, hero.Id);
        var inside = s2.Player!.Map!;
        var info = Of(peer2, EventCodes.HellDungeonsPlayerJoinedInfo).SingleOrDefault();
        var ups = Of(peer2, EventCodes.NewHellDungeonUpwardExit);
        var downs = inside.Objects.Values.OfType<AbyssExit>().Where(e => e.Downward).ToList();
        var mobs = inside.Objects.Values.OfType<Mob>().Count();
        Check(join.a8i == floor!.Id && info is not null && Convert.ToInt64(info.Parameters[0]) > Convert.ToInt64(info.Parameters[1]) && Convert.ToInt64(info.Parameters[1]) > world.GameNow
              && inside.Objects.Values.OfType<AbyssExit>().Count(e => e.Upward) >= 2 && downs.Count(d => d.State == 1) is >= 5 and <= 8 && downs.All(d => d.State != 0) && mobs > 20
              && s2.Player.Character.DungeonReturn?.Cluster == Den,
              $"the Join in floor 1: 622 {{0 end, 1 start of the shutdown}}, {ups.Count} upward exit(s) in view, {downs.Count(d => d.State == 1)}/{downs.Count} downward Closed and the rest Broken, {mobs} mobs, the way back {Den}");

        // The exits: closed until clustershutdownstart, the stamp their tooltip counts down to.
        var start = Convert.ToInt64(info!.Parameters[1]);
        ChangeClusterRefusal Take(WorldSession on, FakePeer to, AbyssExit exit, int rid)
        {
            lock (world.Sync) on.OnRequest(Request(new ChangeClusterRequest { ee = exit.Id }, rid), encrypted: false);
            return (ChangeClusterRefusal)to.Responses[^1].ReturnCode;
        }
        var way = inside.Objects.Values.OfType<AbyssExit>().First(e => e.Upward);
        MistsTest.Move(world, s2, way.Position);
        MistsTest.Tick(world, clock, 30); // past the exit cooldown
        var early = Take(s2, peer2, way, 50);
        var down = downs.First(d => d.State == (int)AbyssDownwardState.Closed);
        MistsTest.Move(world, s2, down.Position);
        MistsTest.Tick(world, clock, (floor.Created + TimeSpan.FromSeconds(718) - world.Now).TotalSeconds);
        var early2 = Take(s2, peer2, down, 51);
        List<EventData> Shown(AbyssExit exit, FakePeer on) => [.. Of(on, exit.Upward ? EventCodes.NewHellDungeonUpwardExit : EventCodes.NewHellDungeonDownwardExit).Where(e => Convert.ToInt64(e.Parameters[0]) == exit.Id)];
        var shownClosed = Shown(down, peer2);
        Check(early == ChangeClusterRefusal.ExitNotConnected && early2 == ChangeClusterRefusal.ExitNotConnected && s2.Status == SessionStatus.InWorld && s2.Player.Map == inside
              && Shown(way, peer2).All(e => Convert.ToInt64(e.Parameters[3]) == start) && Shown(way, peer2).Count > 0
              && shownClosed.Count > 0 && shownClosed.All(e => Convert.ToInt64(e.Parameters[4]) == start && Convert.ToInt32(e.Parameters[5]) == 1),
              $"before 720 s: the upward exit (633 key 3) and the downward one (635 key 4, 5 Closed) carry the shutdown's start and refuse (got {early}, {early2})");
        MistsTest.Tick(world, clock, 2.5);
        var shownOpen = Shown(down, peer2);
        Check(shownOpen.Count == shownClosed.Count + 1 && Convert.ToInt32(shownOpen[^1].Parameters.GetValueOrDefault((byte)5) ?? 0) == 0
              && downs.Count(d => d.State == 0) is >= 5 and <= 8 && downs.All(d => d.State != 1) && way.Stamp <= world.GameNow,
              $"at 720 s: 635 again with Open for the one in view, {downs.Count(d => d.State == 0)} open, the others stay Broken");
        var before = peer2.Responses.Count;
        lock (world.Sync) s2.OnRequest(Request(new ChangeClusterRequest { ee = down.Id }, 5), encrypted: false);
        world.Abyss.Building().Wait(TimeSpan.FromSeconds(120));
        for (var i = 0; i < 200 && !peer2.Responses.Skip(before).Any(r => Convert.ToInt32(r.Parameters.GetValueOrDefault(ReservedKeys.OperationCode)) == (int)OperationCodes.ChangeCluster); i++)
        {
            Thread.Sleep(10);
            MistsTest.Tick(world, clock, 0.01);
        }
        var deeper = peer2.Responses.Skip(before).LastOrDefault(r => Convert.ToInt32(r.Parameters.GetValueOrDefault(ReservedKeys.OperationCode)) == (int)OperationCodes.ChangeCluster) ?? peer2.Responses[^1];
        var floor2 = world.Abyss.Instances.SingleOrDefault(i => i.Level == 1);
        Check(floor2 is not null && deeper.ReturnCode == 0 && deeper.Parameters[0] is string id2 && id2 == floor2.Id && deeper.Parameters[3] is byte[] b2 && HellDungeonLayout.Read(b2).Level == 1
              && floor2.Teams.Single().Members.Contains(hero.Id),
              $"a downward exit: built floor 2 ({floor2?.Map.Id}) and the answer {{0 its id, 3 a9c of level 1}} (got RC {deeper.ReturnCode}, {deeper.Parameters.GetValueOrDefault((byte)0)})");

        var (s3, peer3, join3) = MistsTest.Join(world, hero.Id);
        var up = s3.Player!.Map!.Objects.Values.OfType<AbyssExit>().Where(e => e.Upward).MinBy(e => Vector2.Distance(e.Position, s3.Player.PositionAt(DateTime.UtcNow)))!;
        MistsTest.Move(world, s3, up.Position);
        MistsTest.Tick(world, clock, 30);
        var early3 = Take(s3, peer3, up, 52);
        var shownUp = Shown(up, peer3).Count;
        lock (world.Sync) world.Abyss.OpenExits(floor2!);
        Check(early3 == ChangeClusterRefusal.ExitNotConnected && Shown(up, peer3) is var moved && moved.Count == shownUp + 1 && Convert.ToInt64(moved[^1].Parameters[3]) <= world.GameNow,
              $"floor 2 has its own 720 s (got {early3}); .abyss exits opens them early: 633 again with the new time");
        lock (world.Sync) s3.OnRequest(Request(new ChangeClusterRequest { ee = up.Id }, 6), encrypted: false);
        var (s4, _, home) = MistsTest.Join(world, hero.Id);
        Check(join3.a8i == floor2!.Id && home.a8i == Den && Vector2.Distance(home.a8j, spot) < 8 && s4.Player!.Character.DungeonReturn is null,
              $"an upward exit of floor 2: back in {Den} where the entrance was used (got {home.a8i} {home.a8j})");

        MistsTest.Tick(world, clock, 1100);
        Check(world.Abyss.Find(floor.Id) is null && world.Abyss.Find(floor2.Id) is null, "the floors close at their shutdown time (1020 s) or empty");
        world.Dispose();
        characters.Dispose();
        try { Directory.Delete(dir, true); } catch (IOException) { }

        var (atOnce, _, dir2, characters2) = NewWorld(7, exitDelay: 0);
        var build = atOnce.Abyss.Build(Store.HellDungeons.ModeById(0)!, 0, new Arrival(Den, spot, 0))!;
        build.Task.Wait(TimeSpan.FromSeconds(120));
        lock (atOnce.Sync)
        {
            var map = atOnce.Maps.Get(atOnce.Abyss.Complete(build).Id);
            atOnce.LoadTemplate(map);
            var exits = map.Objects.Values.OfType<AbyssExit>().ToList();
            Check(exits.Count(e => e is { Downward: true, State: 0 }) is >= 5 and <= 8 && exits.Where(e => e.Upward).All(e => e.Stamp <= atOnce.GameNow), "ExitOpenDelaySeconds 0: the exits are open from the start");
        }
        atOnce.Dispose();
        characters2.Dispose();
        try { Directory.Delete(dir2, true); } catch (IOException) { }
    }

    private static void Matchmaking()
    {
        var spot = EntranceSpot();
        var (world, clock, dir, characters) = NewWorld(13);
        (WorldSession S, FakePeer Peer, Guid Id) Player(int i)
        {
            var hero = MistsTest.Hero(characters, Den, spot + new Vector2(i % 5 - 2, 3));
            var (s, peer, _) = MistsTest.Join(world, hero.Id);
            return (s, peer, hero.Id);
        }
        var (a, b, c, d, e, f, g, h, k) = (Player(0), Player(1), Player(2), Player(3), Player(4), Player(5), Player(6), Player(7), Player(8));
        var entrance = world.Abyss.Entrances.Single();
        List<EventData> Of(FakePeer on, EventCodes code) => [.. on.Events.Where(x => MistsTest.Code(x) == (int)code)];
        void Use((WorldSession S, FakePeer Peer, Guid Id) p, int mode)
        {
            lock (world.Sync) p.S.OnRequest(Request(new HellDungeonUseStaticEntranceRequest { wf = world.GameNow, pz = entrance.Id, p0 = mode }, 2), encrypted: false);
            Check(p.Peer.Responses[^1].ReturnCode == 0, $"the use is accepted (got {p.Peer.Responses[^1].ReturnCode})");
        }
        void Go()
        {
            MistsTest.Tick(world, clock, 3.1);
            world.Abyss.Building().Wait(TimeSpan.FromSeconds(120));
            MistsTest.Tick(world, clock, 0.1);
        }
        AbyssInstance? At((WorldSession S, FakePeer Peer, Guid Id) p) => world.Abyss.Instances.SingleOrDefault(i => i.Entered.Contains(p.Id));
        lock (world.Sync)
        {
            foreach (var m in new[] { b, c })
                Check(world.Parties.Invite(a.S.Player!, m.Id, null, out _) == 0 && world.Parties.AnswerInvitation(m.S.Player!, true, false, Parties.NoReason) == 0, "a party of three");
            Check(world.Guilds.Create(d.S.Player!, "Depth Seekers", GuildLogo.Default, "", out _) == 0
                  && world.Guilds.Invite(d.S.Player!, e.S.Player!.Character.Name, out _, out _) == 0 && world.Guilds.Accept(e.S.Player!, out _) == 0, "D and E in one guild");
        }
        var party = world.Parties.Of(a.Id)!.Id;

        Use(a, 0);
        Go();
        var floor = At(a)!;
        var created = Of(b.Peer, EventCodes.EntrancePartyBindingCreated).SingleOrDefault();
        Check(created is not null && Convert.ToInt64(created.Parameters[0]) == entrance.Id && created.Parameters[3] is string id && id == floor.Id && Convert.ToInt32(created.Parameters[5]) == party
              && Convert.ToInt64(created.Parameters[6]) > world.GameNow && Of(c.Peer, EventCodes.EntrancePartyBindingCreated).Count == 1 && Of(d.Peer, EventCodes.EntrancePartyBindingCreated).Count == 0,
              "A of the party went in (duo): its members at the entrance get 534 {0 entrance, 1 A, 2 name, 3 the instance, 5 party, 6 end}, a stranger does not");
        var (s2, peer2, _) = MistsTest.Join(world, b.Id);
        b = (s2, peer2, b.Id);
        var infos = Of(b.Peer, EventCodes.EntrancePartyBindingInfos).SingleOrDefault();
        Check(infos is not null && infos.Parameters[5] is string[] ids && ids.SequenceEqual([floor.Id]) && Convert.ToInt32(infos.Parameters[1]) == party, "a member who comes in again gets it as 536 after the 638");
        Use(b, 0);
        MistsTest.Tick(world, clock, 0.1);
        var cleared = Of(c.Peer, EventCodes.EntrancePartyBindingCleared).SingleOrDefault();
        Check(cleared?.Parameters[1] is string gone && gone == floor.Id && Convert.ToInt32(cleared.Parameters[3]) == party, "B took the duo's last place: the third member gets 535 {1 the instance, 3 party}");
        Go();
        Check(At(b) == floor && floor.Teams.Single().Entered.Count == 2, "B lands in A's instance, in A's team");

        Use(c, 0); // the party's third: not against its own party
        Use(d, 0);
        Go();
        Check(At(d) == floor && At(c) is { } own && own != floor, "a stranger is matched into the open instance; the party's third member gets a floor without its party");
        Use(e, 0);
        Go();
        Check(At(e) is { } other && other == At(c) && other != floor, "E is not matched against its guild mate D: into the other open floor");
        var crowd = world.Abyss.NewTeam(f.S.Player!, floor.Mode, 0);
        crowd.Members.Clear();
        for (var i = 0; i < floor.SoftLimit; i++) crowd.Members.Add(Guid.NewGuid());
        lock (world.Sync)
        {
            floor.Teams.Add(crowd);
            At(e)!.Teams.Add(crowd);
        }
        Use(f, 0);
        Go();
        Check(At(f) is { } fresh && fresh != floor && fresh != At(e), "both floors at the soft limit: a new one");
        MistsTest.Tick(world, clock, 301); // past clusterclosetime (and the entrance's Closed half)
        lock (world.Sync) world.Abyss.Force(entrance, AbyssEntranceState.Open, 600);
        lock (world.Sync)
            Check(world.Parties.Invite(g.S.Player!, h.Id, null, out _) == 0 && world.Parties.AnswerInvitation(h.S.Player!, true, false, Parties.NoReason) == 0, "a party of two");
        Use(g, 0);
        Use(h, 0);
        Use(k, 0);
        Go();
        Check(At(g) is { } late && late != floor && late != At(e) && late != At(f) && At(h) == late && At(k) == late && late.Teams.Count == 2,
              "past clusterclosetime the old floors take nobody; two party members and a stranger who press Join together share the one new floor, as two teams");
        world.Dispose();
        characters.Dispose();
        try { Directory.Delete(dir, true); } catch (IOException) { }
    }

    private static void Shrine()
    {
        var data = Store.HellDungeons;
        var mode = data.ModeById(0)!;
        var mapData = data.MapAt(mode, 0, new Random(1))!;
        var setup = data.SoulDropSetups.GetValueOrDefault("HELL_DUNGEON_ORANGE_SOUL_SETUP");
        var vault = Store.LootChests.Chests.GetValueOrDefault("TREASURE_VAULT_HELL_DUNGEON_DUO");
        Check(data.SoulCarriable == "HELL_DUNGEON_SOUL" && data.SoulCarriableRarity == 0
              && setup is not null && Math.Abs(setup.Chance("standard") - 0.02) < 0.0001 && setup.Chance("champion") == 0.02
              && setup.Chance("miniboss") == 1 && setup.Chance("boss") == 1 && setup.Chance("summon") == 0
              && mapData.SoulDropSetup == "HELL_DUNGEON_ORANGE_SOUL_SETUP"
              && mode.SoulExitOpenSeconds == 30 && mode.Treasures.Any(t => t is { Subtype: "CHEST", Rolls: 1, MinDifficulty: 1 })
              && mode.Treasures.Any(t => t is { Subtype: "COFFER", Rolls: 3, InitialBlockSeconds: 180, FinalBlockSeconds: 480 })
              && mode.KeySpawns.Any(k => k is { Level: 2, DelaySeconds: 300, Amount: 3 })
              && vault is { RequiredCarriable: "HELL_DUNGEON_KEY", RequiredCarriableAmount: 3 },
              $"Day 7 data: {data.SoulCarriable}/{data.SoulCarriableRarity}; "
              + $"{string.Join(",", setup?.Chances.Select(kv => $"{kv.Key}={kv.Value}") ?? [])}; map={mapData.SoulDropSetup}; exit={mode.SoulExitOpenSeconds}; "
              + $"treasures={string.Join(",", mode.Treasures.Select(t => $"{t.Subtype}:{t.Rolls}:{t.InitialBlockSeconds}-{t.FinalBlockSeconds}:d{t.MinDifficulty}"))}; "
              + $"keys={string.Join(",", mode.KeySpawns.Select(k => $"L{k.Level}:{k.DelaySeconds}:{k.Amount}"))}; "
              + $"vault={vault?.RequiredCarriable}:{vault?.RequiredCarriableAmount}");

        var spot = EntranceSpot();
        var (world, clock, dir, characters) = NewWorld(71);
        var hero = MistsTest.Hero(characters, Den, spot + new Vector2(0, 3));
        var (entrySession, _, _) = MistsTest.Join(world, hero.Id);
        var build = world.Abyss.Build(mode, 2, new Arrival(Den, spot, 0)) ?? throw new InvalidOperationException("floor 3 cannot be built");
        build.Task.Wait(TimeSpan.FromSeconds(120));
        var floor = world.Abyss.Complete(build);
        world.Abyss.Send(entrySession.Player!, floor, world.Abyss.NewTeam(entrySession.Player!, mode, 2), new Arrival(Den, spot, 0));
        var (s, peer, join) = MistsTest.Join(world, hero.Id);
        var me = s.Player!;
        var map = me.Map!;
        var shrine = map.Objects.Values.OfType<AbyssSoulShrine>().FirstOrDefault() ?? throw new InvalidOperationException("the floor has no soul shrine");
        var soulExit = map.Objects.Values.OfType<AbyssExit>().FirstOrDefault(e => e.ExitKind == "helldungeosoulexit") ?? throw new InvalidOperationException("the floor has no soul exit");
        var keyChest = map.Objects.Values.OfType<LootChest>().FirstOrDefault(c => c.Template.RequiredCarriable == "HELL_DUNGEON_KEY") ?? throw new InvalidOperationException("the floor has no key vault");
        var bossChests = map.Objects.Values.OfType<LootChest>().Where(c => c.Template.Name.Contains("BOSS", StringComparison.Ordinal)).ToList();
        Check(join.a8i == floor.Id && floor.Level == 2 && bossChests.Count > 0 && keyChest.CarriablesDelivered == 0
              && bossChests.All(c => c.LockState == RandomDungeons.BossLocked),
              $"floor 3: {map.Objects.Values.OfType<AbyssSoulShrine>().Count()} soul shrine(s), the soul exit, a key vault and {bossChests.Count} locked boss chest(s)");

        lock (world.Sync) foreach (var mob in map.Objects.Values.OfType<Mob>()
            .Where(m => m.Template.Faction == "DEMON" && Vector2.Distance(m.Position, shrine.Position) <= 20).ToList())
            SpawnManager.Despawn(mob, world, respawn: false);
        MistsTest.Tick(world, clock, 0.1);
        Check(shrine.State == AbyssSoulShrineState.WaitingForSoul,
              $"clearing the shrine guards changes Protected to WaitingForSoul (got {shrine.State})");

        void PickUp(CarriableDrop drop)
        {
            MistsTest.Move(world, s, drop.Position);
            lock (world.Sync) s.OnRequest(Request(new PickupCarriableObjectStartRequest { wf = world.GameNow, x3 = drop.Id }, (ushort)(100 + drop.Id)), encrypted: false);
            MistsTest.Tick(world, clock, 0.6);
        }
        void Deliver(WorldObject target)
        {
            MistsTest.Move(world, s, target.Position);
            var responses = peer.Responses.Count;
            lock (world.Sync) s.OnRequest(Request(new DeliverCarriableObjectStartRequest { wf = world.GameNow, jn = target.Id }, (ushort)(200 + target.Id)), encrypted: false);
            Check(world.Abyss.Busy(me) && peer.Responses.Count == responses + 1 && peer.Responses[^1].ReturnCode == 0,
                  $"the unified Abyss delivery to {target.Kind} marks Busy without a refusal "
                  + $"(busy {world.Abyss.Busy(me)}, responses {responses}->{peer.Responses.Count}, "
                  + $"carried {world.Carriables.Of(me)?.Type.Name ?? "none"}, shrine {(target as AbyssSoulShrine)?.State.ToString() ?? "-"})");
            MistsTest.Tick(world, clock, 3.1);
            Check(!world.Abyss.Busy(me), $"the completed Abyss delivery to {target.Kind} clears Busy");
        }
        for (var i = 0; i < 3; i++)
        {
            var soul = world.Abyss.SpawnSoul(map, me.PositionAt(DateTime.UtcNow) + new Vector2(1, 0))!;
            PickUp(soul);
            Deliver(shrine);
        }
        var rewards = map.Objects.Values.OfType<LootChest>().Where(c => c.Template.Name == "HD_DEMON_SOUL_REWARD").ToList();
        Check(shrine.State == AbyssSoulShrineState.Depleted && shrine.Used == 3 && rewards.Count == 3
              && peer.Events.Any(e => MistsTest.Code(e) == (int)EventCodes.HellDungeonSoulShrineStateUpdate && Convert.ToInt32(e.Parameters[1]) == (int)AbyssSoulShrineState.Depleted),
              $"three souls fill the shrine, it becomes Depleted (3/3), and three HD_DEMON_SOUL_REWARD chests stand");

        var bosses = map.Objects.Values.OfType<Mob>().Where(m => m.Template.Category is "boss" or "miniboss").ToList();
        var soulDropsBefore = map.Objects.Values.OfType<CarriableDrop>().Count(d => d.Type.Name == "HELL_DUNGEON_SOUL");
        if (bosses.FirstOrDefault() is { } soulBoss)
            world.Abyss.Killed(map, me, soulBoss);
        Check(map.Objects.Values.OfType<CarriableDrop>().Count(d => d.Type.Name == "HELL_DUNGEON_SOUL") > soulDropsBefore,
              "a boss kill with the client's 100% soul chance leaves a HELL_DUNGEON_SOUL");
        foreach (var boss in bosses)
            lock (world.Sync) SpawnManager.Despawn(boss, world, respawn: false);
        MistsTest.Tick(world, clock, 0.1);
        Check(bossChests.All(c => c.LockState == 6),
              $"boss/miniboss deaths unlock {bossChests.Count} boss chest(s) (states {string.Join(",", bossChests.Select(c => c.LockState))})");

        MistsTest.Tick(world, clock, 541);
        var timed = map.Objects.Values.OfType<LootChest>()
            .Where(c => c.Template.Name is "TREASURE_HELL_DUNGEON" or "TREASURE_COFFER_HELL_DUNGEON").ToList();
        var keys = map.Objects.Values.OfType<CarriableDrop>().Where(d => d.Type.Name == "HELL_DUNGEON_KEY").ToList();
        Check(timed.Count >= 4 && timed.Any(c => c.Template.Name == "TREASURE_HELL_DUNGEON") && timed.Any(c => c.Template.Name == "TREASURE_COFFER_HELL_DUNGEON")
              && keys.Count >= 3,
              $"after the block window: {timed.Count} timed Hell Dungeon treasure(s) and {keys.Count} scheduled key(s)");

        for (var i = 0; i < keyChest.Template.RequiredCarriableAmount; i++)
        {
            var key = keys.FirstOrDefault(k => map.Objects.ContainsKey(k.Id) && k.TakenBy is null);
            if (key is null) break;
            PickUp(key);
            Deliver(keyChest);
        }
        var beforeExit = map.Objects.Values.OfType<AbyssChestExit>().Count();
        var open = world.Dungeons.UseChest(me, keyChest);
        var chestExit = map.Objects.Values.OfType<AbyssChestExit>().FirstOrDefault();
        Check(open is null && keyChest.CarriablesDelivered == 3 && keyChest.LockState == 7 && chestExit is not null && beforeExit == 0,
              $"3 keys unlock the vault; opening it rolls its loot and creates chest exit 636 (RC {open ?? "ok"}, {keyChest.CarriablesDelivered}/{keyChest.Template.RequiredCarriableAmount})");

        var exitSoul = world.Abyss.SpawnSoul(map, me.PositionAt(DateTime.UtcNow) + new Vector2(1, 0))!;
        PickUp(exitSoul);
        MistsTest.Move(world, s, soulExit.Position);
        var cancelResponses = peer.Responses.Count;
        lock (world.Sync) s.OnRequest(Request(new DeliverCarriableObjectStartRequest { wf = world.GameNow, jn = soulExit.Id }, 700), encrypted: false);
        Check(world.Abyss.Busy(me) && peer.Responses.Count == cancelResponses + 1 && peer.Responses[^1].ReturnCode == 0,
              "the unified soul-exit delivery starts and marks Busy");
        lock (world.Sync) s.OnRequest(Request(new DeliverCarriableObjectCancelRequest(), 701), encrypted: false);
        Check(!world.Abyss.Busy(me) && world.Carriables.Of(me)?.Type.Name == "HELL_DUNGEON_SOUL",
              "op 305 cancels the unified channel, clears Busy and leaves the soul carried");
        Deliver(soulExit);
        Check(soulExit.State == 0,
              $"offering a soul opens the floor's soul exit for {mode.SoulExitOpenSeconds:0} s");
        MistsTest.Move(world, s, soulExit.Position);
        clock.Advance(TimeSpan.FromSeconds(30));
        lock (world.Sync) s.OnRequest(Request(new ChangeClusterRequest { ee = soulExit.Id }, 900), encrypted: false);
        var (_, _, home) = MistsTest.Join(world, hero.Id);
        Check(home.a8i == Den && Vector2.Distance(home.a8j, spot) < 8,
              $"the soul exit returns to the Hell Den entrance (got {home.a8i} at {home.a8j})");

        world.Dispose();
        characters.Dispose();
        try { Directory.Delete(dir, true); } catch (IOException) { }
    }

    private static void Loot()
    {
        var spot = EntranceSpot();
        var (world, clock, dir, characters) = NewWorld(11);
        var hero = MistsTest.Hero(characters, Den, spot + new Vector2(0, 3));
        var (s, _, _) = MistsTest.Join(world, hero.Id);
        var mode = Store.HellDungeons.ModeById(0)!;
        var back = new Arrival(Den, spot, 0);
        AbyssInstance floor;
        lock (world.Sync)
        {
            var build = world.Abyss.Build(mode, 2, back)!;
            build.Task.Wait();
            floor = world.Abyss.Complete(build);
            world.Abyss.Send(s.Player!, floor, world.Abyss.NewTeam(s.Player!, mode, 2), back);
        }
        var (s2, peer, _) = MistsTest.Join(world, hero.Id);
        var p = s2.Player!;
        var map = p.Map!;
        var f = floor.Floor;
        var chests = map.Objects.Values.OfType<LootChest>().ToList();
        var camps = floor.Template.Resources?.MobSpawnPoints.Count ?? 0;
        Check(f.Guarded.Count > 0 && f.Guarded.All(c => c.LockState == RandomDungeons.BossLocked) && f.KeyChest is { LockState: AbyssalDepths.LockedByCarriables }
              && f.Treasures.Count(t => t.Subtype == "COFFER") == 3 && f.Treasures.Count(t => t.Subtype == "CHEST") == 1 && f.Keys.Count == 3 && camps > 0 && floor.Template.Resources!.Invalid is null,
              $"floor 3 ({floor.Map.Id}): {chests.Count} chests ({f.Guarded.Count} boss-locked, key chest {f.KeyChest?.Template.Name} state {f.KeyChest?.LockState}), "
              + $"treasures {string.Join(",", f.Treasures.Select(t => t.Spawnpoint))}, {f.Keys.Count} key spawns, {camps} mob camp spawn points on its mobcamp resource nodes ({floor.Template.Resources?.Preset}{floor.Template.Resources?.Invalid})");

        var guarded = f.Guarded.ToList();
        foreach (var id in map.Objects.Values.OfType<Mob>().Where(m => m.Template.Category is "boss" or "miniboss").Select(m => m.Id).ToList())
            if (map.Objects.GetValueOrDefault(id) is Mob { Dead: false } m) lock (world.Sync) Combat.Damage(p, m, 1e9, EffectType.Physical, HitOrigin.Direct, 0, world.GameNow);
        var souls = map.Objects.Values.OfType<CarriableDrop>().Where(d => d.Type.Name == "HELL_DUNGEON_SOUL").ToList();
        Check(f.Guarded.Count == 0 && guarded.All(c => c.LockState == 6) && souls.Count > 0,
              $"the guards killed: their chests Unlocked ({string.Join(",", guarded.Select(c => c.LockState))}), {souls.Count} soul(s) on the ground (boss/miniboss chance 1)");

        var types = world.Smugglers.Data!;
        var exit = map.Objects.Values.OfType<AbyssExit>().First(e => e.Soul);
        void Deliver(CarriableType type, WorldObject to, Vector2 offset, int rid)
        {
            lock (world.Sync) world.Carriables.Take(p, type, 0);
            MistsTest.Move(world, s2, to.Position + offset);
            lock (world.Sync) s2.OnRequest(Request(new DeliverCarriableObjectStartRequest { wf = world.GameNow, jn = to.Id }, rid), encrypted: false);
            MistsTest.Tick(world, clock, 3.1);
        }
        Deliver(types.Carriable("HELL_DUNGEON_SOUL")!, exit, new Vector2(0, exit.Size.Y / 2 + 1), 10);
        var opened = exit.State;
        MistsTest.Tick(world, clock, floor.Mode.SoulExitOpenSeconds + 1);
        Check(opened == 0 && exit.State == 1 && world.Carriables.Of(p) is null && p.Map == map,
              $"a soul at the soul exit: Open (got {opened}) for {floor.Mode.SoulExitOpenSeconds} s, then Closed (got {exit.State}); the carrier beside it stays");

        MistsTest.Tick(world, clock, (floor.Created + TimeSpan.FromSeconds(300.5) - world.Now).TotalSeconds);
        var keys = map.Objects.Values.OfType<CarriableDrop>().Count(d => d.Type.Name == "HELL_DUNGEON_KEY");
        var vault = f.KeyChest!;
        for (var i = 0; i < vault.Template.RequiredCarriableAmount; i++) Deliver(types.Carriable("HELL_DUNGEON_KEY")!, vault, new Vector2(0, 2), 20 + i);
        Check(keys == 3 && vault.CarriablesDelivered == 3 && vault.LockState == 6,
              $"300 s: {keys} keys on helldungeonkeyspawn markers; 3 delivered at the key chest: {vault.CarriablesDelivered}, state {vault.LockState} (Unlocked)");

        MistsTest.Tick(world, clock, (floor.Created + TimeSpan.FromSeconds(floor.Map.ShutdownDamageSeconds + 0.5) - world.Now).TotalSeconds);
        MistsTest.Tick(world, clock, 60);
        var spells = p.Effects.Spells.Select(a => a.Spell.Name).ToList();
        Check(spells.Contains("HELLDUNGEON_DAMAGE") && spells.Contains("HELLDUNGEON_STACK") && f.Stacks == 2,
              $"from clustershutdowndamagestart: HELLDUNGEON_DAMAGE and a HELLDUNGEON_STACK each 60 s up to 2 (got {string.Join(",", spells)}; {f.Stacks} stacks)");

        lock (world.Sync) world.Abyss.Opened(vault);
        var chestExit = map.Objects.Values.OfType<AbyssChestExit>().SingleOrDefault();
        MistsTest.Move(world, s2, chestExit?.Position ?? Vector2.Zero);
        lock (world.Sync) s2.OnRequest(Request(new ExitEnterStartRequest { wf = world.GameNow, kq = chestExit?.Id ?? 0 }, 30), encrypted: false);
        MistsTest.Tick(world, clock, 2.1);
        var (s3, _, home) = MistsTest.Join(world, hero.Id);
        Check(chestExit is not null && home.a8i == Den && !s3.Player!.Effects.Spells.Any(a => a.Spell.Name.StartsWith("HELLDUNGEON_", StringComparison.Ordinal)),
              $"the key chest opened: the chest exit (636), 2 s of 237 on it lead to {home.a8i}; the shutdown spells end there");
        world.Dispose();
        characters.Dispose();
        try { Directory.Delete(dir, true); } catch (IOException) { }
    }

    private static void Check(bool cond, string what) => AlbionTests.Check(cond, what);
}
