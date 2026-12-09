using System.Numerics;
using AlbionLocal.Photon;
using AlbionLocal.Photon.Serialization;
using AlbionLocal.Server;
using AlbionLocal.Server.Content;
using AlbionLocal.Server.Data;
using AlbionLocal.Server.Entities;
using AlbionLocal.Server.Network;
using AlbionLocal.Server.Protocol;
using AlbionLocal.Server.Systems;
using static AlbionLocal.SelfTest.AlbionTests;

namespace AlbionLocal.SelfTest;

/// <summary>
/// Dragon areas (analysis/work/stageR/dragon-areas/SPEC.md): dragonarea.xml, an entrance in an Outlands cluster (694) and its life cycle; part two:
/// the a88 layout of DRAGON_001 and its cluster, the use (699) and the entry (550 → the push {0, 3, 4, 5}), the instance's exits (695) and mobs,
/// the way out (237 → in front of the entrance), and the entrances drawn by treasuredistribution.xml on a royal yellow map.
/// </summary>
public static class DragonAreaTest
{
    public static IEnumerable<(string, Action)> All =>
    [
        ("dragon areas: dragonarea.xml, an entrance (694 keys), closed after its lifetime, gone after despawn", Entrance),
        ("dragon areas: the a88 layout of DRAGON_001 (type 4 tail, name, drake islands, client reader) and its cluster (exits, mobs)", Layout),
        ("dragon areas: use 549 (699 Channeling → WaitingToEnter), enter 550, the push into the instance, its exits and mobs, out by an exit", Enter),
        ("dragon areas: entrances drawn by treasuredistribution.xml on a royal yellow map's tracking spots", Natural),
    ];

    private const string Cluster = "2325";

    private static ClusterStore Store => Client.Clusters!;

    private static void Entrance()
    {
        var store = Store;
        _ = store.Get(Cluster);
        var dir = NewDir();
        var characters = Repository(dir);
        var clock = new ManualClock();
        var world = new World(new ServerConfig { JoinByCharacterId = true }, characters, Client.Items) { Sync = new object(), Clock = clock, Clusters = store };
        var data = store.DragonAreas;
        Check(data.EntranceTypes.Count == 6 && data.Entrance("DRAGON_AREA_ORANGE_SMALL") is ({ Tile: "DRAGON_AREA_ENTRANCE_SMALL", LifeSeconds: 600, DespawnSeconds: 300 }, 0)
              && data.Modes.TryGetValue("DRAGON_AREA_1_TO_1_ORANGE", out var mode) && mode.MapSet == "MAPSET_1_TO_1_PLAYERS_ORANGE"
              && data.MapSets[mode.MapSet] is [{ Master: "DRAGON_001", Pool: "ORANGE_SOLO_TEMPLATEPOOL", Tier: 6, RestrictRotation: true }],
              "dragonarea.xml: 6 entrance types, ORANGE_SMALL first (DRAGON_AREA_ENTRANCE_SMALL, 600 s open, 300 s closed), the 1-to-1 mode on DRAGON_001");

        var hero = StarterKit.Default.NewCharacter("D" + Guid.NewGuid().ToString("N")[..10]);
        (hero.Cluster, hero.PositionX, hero.PositionY) = (Cluster, 0, 0);
        Check(characters.Create(hero), "character created");
        var peer = new FakePeer();
        var s = new WorldSession(peer, world);
        s.OnRequest(Request(new JoinRequest { ss = hero.Id }, null), encrypted: true);
        var map = world.Maps.Find(Cluster)!;
        var start = s.Player!.PositionAt(DateTime.UtcNow);
        var (entrance, why) = world.DragonAreas.Spawn(map, start + new Vector2(0, 4), 0, "DRAGON_AREA_ORANGE_SMALL");
        Check(entrance is not null && s.Player.Visibility.Known.Contains(entrance)
              && entrance.Event() is { edv: 0, edy: "STEPPE_RED_DRAGON_AREA_ENTRANCE_PORTAL", edz: 1 } e && e.ed0 > world.GameNow,
              $"an open entrance next to the player, in view: 694 {{1 type 0, 4 STEPPE_RED_DRAGON_AREA_ENTRANCE_PORTAL, 5 Open, 6 the state's end}} (got {why})");

        clock.Advance(TimeSpan.FromSeconds(601));
        world.DragonAreas.Update();
        Check(entrance!.State == DragonAreaEntranceState.Closed && map.Objects.ContainsKey(entrance.Id), "after 600 s: Closed, still standing");
        clock.Advance(TimeSpan.FromSeconds(300));
        world.DragonAreas.Update();
        Check(!map.Objects.ContainsKey(entrance.Id) && world.DragonAreas.Entrances.Count == 0, "after 300 s more: gone");
        world.Dispose();
        characters.Dispose();
        try { Directory.Delete(dir, true); } catch (IOException) { }
    }

    private static void Layout()
    {
        var data = Store.DragonAreas;
        var mode = data.Modes["DRAGON_AREA_1_TO_1_ORANGE"];
        var map = DragonAreaGenerator.PickMap(data, mode, new Random(1))!;
        var master = data.Masters.GetValueOrDefault("DRAGON_001");
        Check(master is { Slots.Count: 28 } && master.Slots.Count(s => s.Tags.Contains("DRAKE_ISLAND")) == 4 && data.Pools.ContainsKey(map.Pool)
              && data.Templates.ContainsKey("M_DR_Drake_01") && map.RollTags is [("orangesolo", _)],
              $"dragonareatemplatemetadata.xml: DRAGON_001 with 28 slots, 4 of them DRAKE_ISLAND; the pool and templates (got {master?.Slots.Count})");
        var id = DragonAreaIds.InstanceId(Guid.NewGuid());
        var layout = DragonAreaGenerator.Build(Store, data, mode, map, "KEEPER", id, new Random(7));
        var bytes = layout.Write();
        var read = DragonAreaLayout.Read(bytes);
        var drakeSlots = master!.Slots.Select((s, i) => (s, i)).Where(x => x.s.Tags.Contains("DRAKE_ISLAND")).Select(x => $"instanceslot_{x.i + 1:00}").ToHashSet();
        Check(bytes[0] == 4 && read.Id == id && read.Name == "DRAGON-AREA-1-TO-1-ORANGE_DRA_DR_NON_T6_KPR_DRL" && read.Mode == mode.Name && read.Map == map.Id && read.Variant == "default"
              && read.MiniMap.Preset == "Dragon" && read.Templates.Count == layout.Templates.Count && layout.Templates.Count == 29
              && read.Templates[0] is { Template: "DRAGON_001", Layers: ["Layer_01"], Rotation: 0 }
              && layout.Templates.Where(t => drakeSlots.Contains(t.Slot)).All(t => t.Template == "M_DR_Drake_01")
              && layout.Templates.Where(t => !drakeSlots.Contains(t.Slot)).All(t => t.Template != "M_DR_Drake_01") && layout.Templates.Skip(1).All(t => t.Layers.Count == 1)
              && ClusterNameInfo.Parse(read.Name) is { Type: 25, Biome: 9, Tier: 6, Continent: 5 },
              $"a88: type 4, the name, tail {{k mode, l map, n 0, m default}}, preset Dragon, DRAGON_001 + 28 slot templates (drake islands on DRAKE_ISLAND), one rolled layer each ({bytes.Length} bytes)");
        var template = Store.FromLayout(layout);
        var exits = template.Critical.Where(m => m.Type == "dragonareareexit").ToList();
        var teleporters = template.Critical.Where(m => m.Type == "teleporternode")
            .GroupBy(m => m.Attr("teleporterconnectionid") ?? "", StringComparer.Ordinal).ToList();
        Check(template.Problems.Count == 0 && exits.Count == 9 && template.MobSpawnPoints.Count > 30
              && teleporters.Count == 60 && teleporters.All(g => g.Key.Length > 0 && g.Count() == 2)
              && template.DragonKeyPedestals.Count == 40,
              $"its cluster: {exits.Count} dragonareareexit members, {teleporters.Sum(g => g.Count())} teleporter nodes on {teleporters.Count} two-ended connections, "
              + $"{template.MobSpawnPoints.Count} mob spawn points, {template.DragonKeyPedestals.Count} key pedestal markers, "
              + $"problems: {string.Join("; ", template.Problems.Take(2))}");
        var runestoneGuards = template.Resources?.MobSpawnPoints
            .Count(p => p.Prefab?.Name.StartsWith("_DRAGON_RUNESTONE", StringComparison.Ordinal) == true);
        Check(template.Resources is { Invalid: null } && template.DragonRunestones.Count == 69
              && template.DragonRunestones.All(r => r.InfoName == CagedObjectData.RunestoneName
                  && r.Prefab?.Name.StartsWith("_DRAGON_RUNESTONE", StringComparison.Ordinal) == true)
              && runestoneGuards == 138,
              $"the layout's ROAMINGMOB placement puts {template.DragonRunestones.Count} Spirit Essence statues on the " +
              $"_DRAGON_RUNESTONE_01..03 prefabs, with {runestoneGuards} authored Keeper guard spawn points");
        var altars = template.Buildings.Where(b => b.Template.Name == "DRAGON_REWARD_SHRINE").ToList();
        Check(altars.Count == 12 && altars.All(b => b.Template.IsShop
                  && b.Template.CraftItems.Contains("QUESTITEM_STANDING_DRAGONS", StringComparer.OrdinalIgnoreCase)
                  && b.Template.CraftItems.Contains("QUESTITEM_STANDING_DRAGONS_STRONG", StringComparer.OrdinalIgnoreCase))
              && Client.Spells!.Template("QUESTITEM_STANDING_DRAGONS_FAME_BUFF") is not null
              && Client.Spells.Template("QUESTITEM_STANDING_DRAGONS_STRONG_FAME_BUFF") is not null,
              $"the map carries {altars.Count} Dragon Altar shops; their Lesser/Greater Offerings grant the two combat-fame blessing spells");
    }

    private static void Enter()
    {
        _ = Store.Get(Cluster); // resolved before the Join: its map gets the cluster at once
        var (world, clock, dir, characters) = MistsTest.NewWorld(new MistsOptions(), 11);
        var hero = MistsTest.Hero(characters, Cluster, Vector2.Zero);
        var (s, peer, _) = MistsTest.Join(world, hero.Id);
        var map = world.Maps.Find(Cluster)!;
        var at = s.Player!.PositionAt(DateTime.UtcNow);
        DragonAreaEntrance entrance;
        lock (world.Sync) entrance = world.DragonAreas.Spawn(map, at + new Vector2(0, 4), 0, "DRAGON_AREA_ORANGE_SMALL").Entrance!;
        List<EventData> Of(FakePeer on, EventCodes code) => [.. on.Events.Where(e => MistsTest.Code(e) == (int)code)];

        lock (world.Sync) s.OnRequest(Request(new UseDragonAreaEntranceRequest { wf = world.GameNow, j5 = entrance.Id }, 2), encrypted: false);
        var used = peer.Responses[^1];
        var channel = Of(peer, EventCodes.UsingDragonAreaEntranceStateUpdate).LastOrDefault();
        MistsTest.Tick(world, clock, 3.1);
        var waiting = Of(peer, EventCodes.UsingDragonAreaEntranceStateUpdate).LastOrDefault();
        var binding = Of(peer, EventCodes.DragonAreaEntranceBindingStateUpdate).LastOrDefault();
        Check(used.ReturnCode == 0 && Convert.ToInt32(channel?.Parameters[2]) == 1 && Convert.ToInt64(channel!.Parameters[3]) == entrance.Id
              && Convert.ToInt32(waiting?.Parameters[2]) == 2 && world.DragonAreas.UsingOf(s.Player) is { State: 2 }
              && Convert.ToBoolean(binding?.Parameters[1]) && binding.Parameters[2] is byte[] { Length: 16 } idBytes && new Guid(idBytes) == hero.Id,
              $"549: RC 0, 699 {{2 Channeling, 3 the entrance}}, after the channel 699 WaitingToEnter and 700 {{bound, [the character]}} "
              + $"(got {used.ReturnCode}; binding {binding?.Parameters.GetValueOrDefault((byte)1)}, {binding?.Parameters.GetValueOrDefault((byte)2)})");

        lock (world.Sync) s.OnRequest(Request(new EnterDragonAreaEntranceRequest { wf = world.GameNow, j2 = entrance.Id }, 3), encrypted: false);
        var entered = peer.Responses[^1];
        world.DragonAreas.Building().Wait(TimeSpan.FromSeconds(120));
        MistsTest.Tick(world, clock, 0.1);
        var push = peer.Responses[^1];
        var instance = world.DragonAreas.Instances.SingleOrDefault();
        Check(entered.ReturnCode == 0 && entered.Parameters.GetValueOrDefault((byte)0) is true
              && entered.Parameters.GetValueOrDefault((byte)1) is byte[] { Length: 16 } enterBinding && new Guid(enterBinding) == hero.Id
              && instance is not null && Convert.ToInt32(push.Parameters[ReservedKeys.OperationCode]) == (int)OperationCodes.ChangeCluster
              && push.Parameters.Keys.Where(k => k < 250).Order().SequenceEqual(new byte[] { 0, 3, 4, 5 }) && push.Parameters[0] is string pid && pid == instance.Id
              && pid.StartsWith(DragonAreaIds.Prefix, StringComparison.Ordinal) && push.Parameters[4] is "DRAGON_AREA_1_TO_1_ORANGE" && Convert.ToInt32(push.Parameters[5]) == 6
              && push.Parameters[3] is byte[] bytes && DragonAreaLayout.Read(bytes).Map == instance.Map.Id && s.Status == SessionStatus.Transferring,
              $"550: RC 0; the push {{0 @DRAGONAREA@<guid>, 3 a88, 4 DRAGON_AREA_1_TO_1_ORANGE, 5 6}} (got {entered.ReturnCode}, keys {string.Join(",", push.Parameters.Keys)})");

        var (s2, peer2, join) = MistsTest.Join(world, hero.Id);
        MistsTest.Tick(world, clock, 3.1);
        var inside = s2.Player!.Map!;
        var exits = Of(peer2, EventCodes.NewDragonAreaExit);
        var mobs = inside.Objects.Values.OfType<Mob>().Count();
        var chests = inside.Objects.Values.OfType<LootChest>().ToList();
        var teleporters = inside.Objects.Values.OfType<DragonAreaTeleporterNode>().ToList();
        var runestones = inside.Objects.Values.OfType<DragonAreaRunestone>().ToList();
        var teleporterEvents = Of(peer2, EventCodes.NewTeleporterNode);
        var joinedInfo = Of(peer2, EventCodes.DragonAreaPlayerJoinedInfo).LastOrDefault();
        var localQuestInfos = Of(peer2, EventCodes.LocalQuestInfos).LastOrDefault();
        var boss = inside.Objects.Values.OfType<Mob>().FirstOrDefault(m => m.Id == instance!.BossId);
        var sameBoss = inside.Objects.Values.OfType<Mob>().Count(m => m.Template.Name == instance!.Mode.BossMob);
        var keyBearer = inside.Objects.Values.OfType<Mob>().FirstOrDefault(m => m.Id == instance!.KeyBearerId);
        var youngDrakes = inside.Objects.Values.OfType<Mob>().Where(m => instance!.YoungDrakes.Contains(m.Id)).ToList();
        var neutralDrakes = inside.Objects.Values.OfType<Mob>()
            .Where(m => m.Template.Name.Contains("NEUTRAL_DRAKE", StringComparison.OrdinalIgnoreCase)).ToList();
        var giants = inside.Objects.Values.OfType<Mob>().Where(m => m.Template.Name.Contains("_GIANT", StringComparison.Ordinal)).ToList();
        var reward = chests.FirstOrDefault(c => instance!.RewardChests.Contains(c.Id));
        var nearestKeyChest = instance!.KeyPedestal is { } pedestal
            ? chests.Where(c => !instance.RewardChests.Contains(c.Id)).MinBy(c => Vector2.Distance(c.Position, pedestal))
            : null;
        var pedestalSites = instance!.Template.LocalQuestRewardSpawns.Select(p => p.Position)
            .Concat(instance.Template.DragonKeyPedestals.Select(p => p.Position)).ToList();
        Vector2? nearestMarker = instance.KeyPedestal is { } keyAt
            ? pedestalSites.MinBy(p => Vector2.Distance(p, keyAt))
            : null;
        var pedestalChestDistance = nearestKeyChest is not null && instance.KeyPedestal is { } p ? Vector2.Distance(nearestKeyChest.Position, p) : float.MaxValue;
        var teleporterState = Of(peer2, EventCodes.TeleporterConnectionsFullStateUpdate).LastOrDefault();
        Check(join.a8i == instance!.Id && exits.Count >= 1 && exits.All(e => e.Parameters[2] is Cluster) && mobs > 10
              && chests.Count >= 40 && boss is null && sameBoss == 0 && youngDrakes.Count == 4
              && youngDrakes.All(m => m.Template.Name.Contains("NEUTRAL_DRAKE", StringComparison.OrdinalIgnoreCase))
              && neutralDrakes.Count == 4
              && youngDrakes.All(drake => neutralDrakes.Count(other =>
                  Vector2.Distance(other.Position, drake.Position) <= 20) == 1)
              && youngDrakes.All(drake => !instance.KeyPedestalByMob.ContainsKey(drake.Id))
              && keyBearer is { } kb && (kb.Template.Name.Contains("KEY", StringComparison.Ordinal)
                  || kb.Template.Name.Contains("BOSS", StringComparison.Ordinal))
              && Vector2.Distance(kb.Position, instance.BossSpawn) > 100
              && instance.KeyPedestalByMob.Count >= 4 && instance.QuestObjectives.Count == 4
              && instance.KeyPedestal is not null && nearestKeyChest is not null && nearestMarker is not null
              && Vector2.Distance(instance.KeyPedestal.Value, nearestMarker.Value) < 0.01 && pedestalChestDistance < 8
              && teleporters.Count == 120 && teleporters.All(n => n.Range == AnnounceRange.Manual),
              $"the Join in the instance: {exits.Count} exit(s), {teleporters.Count} teleporter node(s), {mobs} mobs, {chests.Count} chest(s), "
              + $"{youngDrakes.Count} young drake(s), {neutralDrakes.Count} neutral drake(s), no fire drake yet, "
              + $"key {keyBearer?.Template.Name} on an outer island, "
              + $"{instance.KeyPedestals.Count} key pedestal(s), {instance.KeyPedestalByMob.Count} mapped guardian(s), "
              + $"key pedestal marker {pedestalChestDistance:0.#} m from its chest, {instance.QuestObjectives.Count} local quest objective(s), "
              + $"539 keys {(localQuestInfos is null ? "" : string.Join(",", localQuestInfos.Parameters.Keys))}, locked reward {reward?.Id}");
        Check(reward?.LockState == RandomDungeons.BossLocked && instance.QuestExits.Count > 0
              && instance.QuestExits.All(e => e.State == DragonAreaExitState.Inactive),
              "the reward stays boss-locked and every main-quest exit starts inactive");
        var initialPlayerAt = s2.Player.PositionAt(DateTime.UtcNow);
        var initialGroup = teleporters.MinBy(n => Vector2.Distance(n.KeyInteractionPosition, initialPlayerAt))!.GroupId;
        var initialConnectionIds = teleporters.Where(n => n.GroupId == initialGroup)
            .Select(n => n.ConnectionId).Distinct(StringComparer.Ordinal).OrderBy(id => id, StringComparer.Ordinal).ToArray();
        Check(teleporterState?.Parameters.GetValueOrDefault((byte)0) is string[] initialIds
              && initialIds.SequenceEqual(initialConnectionIds)
              && teleporterState.Parameters.GetValueOrDefault((byte)1) is byte[] initialStates
              && initialStates.Length == initialIds.Length && initialStates.All(s => s == 1),
              $"the initial 679 table contains only {initialGroup}'s {initialConnectionIds.Length} inactive connections");
        Check(runestones.Count == 69 && runestones.All(r => r.State is 0 or 1),
              $"the instance contains {runestones.Count} Spirit Essence statues, Closed or Protected before use");
        var runestoneCreate = runestones[0].BuildCreate(s2.Player).OfType<NewCagedObjectEvent>().Single();
        Check(runestoneCreate.eet == runestones[0].Definition.Name
              && runestoneCreate.eet == "DRAGON_AREA_RUNESTONE",
              $"532 carries the caged-object unique name {runestoneCreate.eet}");
        Check(joinedInfo is { } ji && Convert.ToByte(ji.Parameters.GetValueOrDefault((byte)0)) == (byte)DragonAreaMainQuestState.Started
              && Convert.ToInt32(ji.Parameters.GetValueOrDefault((byte)2)) == 4
              && Convert.ToInt32(ji.Parameters.GetValueOrDefault((byte)3)) == 0,
              "the joined main quest starts at 0/4");
        var playerAt = s2.Player.PositionAt(DateTime.UtcNow);
        var currentTeleporter = teleporters.MinBy(n => Vector2.Distance(n.Position, playerAt))!;
        var currentGroup = teleporters.Where(n => n.GroupId == currentTeleporter.GroupId).Select(n => n.Id).ToHashSet();
        Check(teleporterEvents.Count == currentGroup.Count
              && teleporterEvents.Select(e => Convert.ToInt64(e.Parameters.GetValueOrDefault((byte)0))).ToHashSet().SetEquals(currentGroup)
              && teleporterEvents.All(e => !Convert.ToBoolean(e.Parameters.GetValueOrDefault((byte)4))
                  && !Convert.ToBoolean(e.Parameters.GetValueOrDefault((byte)5)))
              && peer2.Events.FindIndex(e => MistsTest.Code(e) == (int)EventCodes.NewTeleporterNode)
                 < peer2.Events.FindIndex(e => MistsTest.Code(e) == (int)EventCodes.TeleporterConnectionsFullStateUpdate),
              $"677 creates only {currentTeleporter.GroupId}'s {currentGroup.Count} inactive nodes before the full 679 "
              + $"({teleporterEvents.Count} event(s))");
        Check(localQuestInfos?.Parameters.GetValueOrDefault((byte)0) is Array { Length: 4 } ids,
              $"539 lists four young-drake objectives (got {localQuestInfos?.Parameters.GetValueOrDefault((byte)0)?.GetType().Name})");
        Check(localQuestInfos!.Parameters.GetValueOrDefault((byte)1) is int[] { Length: 4 } indexes
              && indexes.All(i => i == instance.QuestObjectives[0].QuestIndex),
              $"539 carries the localquest index for all four young-drake objectives (got {localQuestInfos.Parameters.GetValueOrDefault((byte)1)?.GetType().Name})");
        Check(localQuestInfos.Parameters.GetValueOrDefault((byte)8) is float[] { Length: 8 } positions,
              $"539 carries four objective positions (got {localQuestInfos.Parameters.GetValueOrDefault((byte)8)?.GetType().Name})");
        var giant = giants.FirstOrDefault();
        var giantReference = giant?.Template.AI?.Attribute("reference")?.Value;
        var giantBase = giantReference is { } gn ? (world.Clusters?.Mobs.Find(gn)) : null;
        Check(giant is not null && giant.Template.Hostility == NpcHostility.Hostile && giant.Template.AggroRadius > 0
              && giant.AI.Kind != "NullAI",
              $"dragon Keeper giants are hostile and actively attack ({giant?.Template.Name}: {giant?.Template.Hostility}, "
              + $"aggro {giant?.Template.AggroRadius}, attack {giant?.Template.AttackType}, {giant?.AI.Kind}; AI {giant?.Template.AI}; "
              + $"reference {giantBase?.Name}: attack {giantBase?.AttackType}, AI {giantBase?.AI})");
        if (giant is not null)
        {
            MistsTest.Tick(world, clock, 31);
            world.MobAi = true;
            Mob testGiant = null!;
            lock (world.Sync)
                testGiant = SpawnManager.SpawnAt(inside, giant.Template, s2.Player.PositionAt(DateTime.UtcNow) + new Vector2(0, 3), 0, world, behavior: "GUARD");
            MistsTest.Tick(world, clock, 6.1);
            Check(testGiant.Threat.ContainsKey(s2.Player) || testGiant.TargetId == s2.Player.Id,
                  $"{testGiant.Template.Name} acquires a player standing 3 m away ({testGiant.AI.Describe()})");
            lock (world.Sync) SpawnManager.Despawn(testGiant, world, respawn: false);
            world.MobAi = false;
        }

        lock (world.Sync) world.DragonAreas.Killed(inside, keyBearer!, s2.Player!, [s2.Player!]);
        var keyDrop = inside.Objects.Values.OfType<CarriableDrop>().Single(d => d.Type.Name == DragonAreas.IslandKey);
        var keyUpdate = Of(peer2, EventCodes.DragonAreaTeleporterKeyUpdate).LastOrDefault();
        Vector2? shownKeyAt = keyUpdate?.Parameters.GetValueOrDefault((byte)2) switch
        {
            Vector2 vector => vector,
            float[] { Length: 2 } coords => new Vector2(coords[0], coords[1]),
            _ => null,
        };
        Check(Vector2.Distance(keyDrop.Position, instance.KeyPedestal!.Value) < 0.01 && Vector2.Distance(keyDrop.Position, keyBearer!.Position) > 1,
              $"the island key appears on the reward pedestal at {keyDrop.Position}, not on the Spirit Weaver's corpse at {keyBearer!.Position}");
        Check(shownKeyAt is { } shown && Vector2.Distance(shown, keyDrop.Position) < 0.01
              && Convert.ToInt32(keyUpdate.Parameters.GetValueOrDefault((byte)3)) == 1,
              "the guardian's death sends 698 state 1 at the island key's own pedestal");
        var keysAfterGuardian = inside.Objects.Values.OfType<CarriableDrop>()
            .Count(d => d.Type.Name == DragonAreas.IslandKey);
        lock (world.Sync) world.DragonAreas.Killed(inside, keyBearer!, s2.Player!, [s2.Player!]);
        Check(inside.Objects.Values.OfType<CarriableDrop>().Count(d => d.Type.Name == DragonAreas.IslandKey) == keysAfterGuardian,
              "a key guardian can create only one island key even if its death is processed again");
        MistsTest.Move(world, s2, keyDrop.Position);
        lock (world.Sync) Check(world.Carriables.StartPickup(s2.Player!, keyDrop.Id) is null, "the island key drop is in pickup range");
        MistsTest.Tick(world, clock, Math.Max(0.2, keyDrop.Type.PickupSeconds) + 0.1);
        Check(world.Carriables.Of(s2.Player!)?.Type.Name == DragonAreas.IslandKey && !inside.Objects.ContainsKey(keyDrop.Id),
              "the key-bearing Spirit Weaver releases DRAGON_AREA_ISLAND_KEY onto its pedestal and the player picks it up");
        var keyMarkerCleared = Of(peer2, EventCodes.DragonAreaTeleporterKeyUpdate).LastOrDefault(e =>
            Convert.ToInt64(e.Parameters.GetValueOrDefault((byte)0)) == keyDrop.Id);
        Check(keyMarkerCleared is not null
              && Convert.ToInt32(keyMarkerCleared.Parameters.GetValueOrDefault((byte)3)) == 0,
              "picking the key up sends 698 state 0 so its uncollected-key minimap marker disappears");
        var carrying = Of(peer2, EventCodes.CarriedObjectUpdate).LastOrDefault();
        Check(carrying is not null && Convert.ToInt64(carrying.Parameters.GetValueOrDefault((byte)0)) == s2.Player.Id
              && Convert.ToInt32(carrying.Parameters.GetValueOrDefault((byte)1)) == keyDrop.Type.Index
              && Convert.ToBoolean(carrying.Parameters.GetValueOrDefault((byte)3)),
              "the picked-up island key sends CarriedObjectUpdate (488 active), so the client can place it on a pedestal");

        var runestone = runestones[0];
        var runestoneGuards = inside.Objects.Values.OfType<Mob>()
            .Where(m => !m.Dead && !m.Removed && Vector2.Distance(m.Position, runestone.Position) <= DragonAreas.RunestoneGuardRadius)
            .ToList();
        MistsTest.Move(world, s2, runestone.Position);
        MistsTest.Tick(world, clock, 0.1);
        Check(Of(peer2, EventCodes.NewCagedObject).Any(e =>
                  Convert.ToInt64(e.Parameters.GetValueOrDefault((byte)0)) == runestone.Id
                  && Convert.ToString(e.Parameters.GetValueOrDefault((byte)4)) == "DRAGON_AREA_RUNESTONE"),
              "walking to a generated Spirit Essence statue sends its 532 NewCagedObject to the client");
        var runestoneStartResponse = peer2.Responses.Count;
        var runestoneEvents = Of(peer2, EventCodes.DoSimpleActionStart).Count;
        lock (world.Sync) s2.OnRequest(Request(new DoSimpleActionStartRequest
        {
            wf = world.GameNow, jt = 21, ju = DragonAreas.RunestoneAction, jv = runestone.Id, jw = false,
            jx = runestone.Position,
        }, 21), encrypted: false);
        Check(runestoneGuards.Count > 0 && runestone.State == 0
              && peer2.Responses.ElementAtOrDefault(runestoneStartResponse) is { ReturnCode: not 0 }
              && Of(peer2, EventCodes.DoSimpleActionStart).Count == runestoneEvents,
              $"guarded Spirit Essence stays Protected and cannot start its action ({runestoneGuards.Count} guard(s))");
        lock (world.Sync)
            foreach (var guard in runestoneGuards) SpawnManager.Despawn(guard, world, respawn: false);
        MistsTest.Tick(world, clock, 0.1);
        Check(runestone.State == 1, "clearing the authored Keeper camp changes Spirit Essence from Protected to Closed");
        var runestoneEnergy = instance.Energy.GetValueOrDefault(hero.Id);
        var runestoneFinishMark = Of(peer2, EventCodes.DoSimpleActionFinished).Count;
        runestoneStartResponse = peer2.Responses.Count;
        lock (world.Sync) s2.OnRequest(Request(new DoSimpleActionStartRequest
        {
            wf = world.GameNow, jt = 22, ju = DragonAreas.RunestoneAction, jv = runestone.Id, jw = false,
            jx = runestone.Position,
        }, 22), encrypted: false);
        var runestoneStart = Of(peer2, EventCodes.DoSimpleActionStart).LastOrDefault();
        MistsTest.Tick(world, clock, runestone.Definition.OpenDurationSeconds + 0.1);
        var runestoneFinished = Of(peer2, EventCodes.DoSimpleActionFinished).Skip(runestoneFinishMark).FirstOrDefault();
        Check(peer2.Responses.ElementAtOrDefault(runestoneStartResponse) is { ReturnCode: 0 }
              && runestoneStart is not null
              && Convert.ToInt32(runestoneStart.Parameters.GetValueOrDefault((byte)3)) == DragonAreas.RunestoneAction
              && Convert.ToInt64(runestoneStart.Parameters.GetValueOrDefault((byte)5)) == runestone.Id
              && runestoneFinished is not null
              && Convert.ToInt32(runestoneFinished.Parameters.GetValueOrDefault((byte)1)) == 22
              && Convert.ToInt64(runestoneFinished.Parameters.GetValueOrDefault((byte)3)) == runestone.Id
              && runestone.State == 2
              && instance.Energy.GetValueOrDefault(hero.Id) > runestoneEnergy,
              "an unguarded Spirit Essence channels action 13, finishes after cageopendurationsec, opens, and grants Dragon energy");

        var source = teleporters[0];
        var destination = teleporters.Single(n => n != source && n.ConnectionId == source.ConnectionId);
        var witness = StarterKit.Default.NewCharacter("W" + Guid.NewGuid().ToString("N")[..10]);
        (witness.Cluster, witness.PositionX, witness.PositionY) =
            (instance.Id, source.KeyInteractionPosition.X + 2, source.KeyInteractionPosition.Y);
        Check(characters.Create(witness), "a second player is created to verify the shared teleporter state");
        var (witnessSession, witnessPeer, _) = MistsTest.Join(world, witness.Id);
        MistsTest.Tick(world, clock, 0.11);
        var otherIsland = teleporters.First(n => n.GroupId != source.GroupId);
        var oldIslandIds = teleporters.Where(n => n.GroupId == source.GroupId).Select(n => n.Id).ToHashSet();
        var otherIslandIds = teleporters.Where(n => n.GroupId == otherIsland.GroupId).Select(n => n.Id).ToHashSet();
        MistsTest.Move(world, witnessSession, otherIsland.KeyInteractionPosition);
        MistsTest.Tick(world, clock, 0.11);
        Check(oldIslandIds.All(id => Of(witnessPeer, EventCodes.Leave).Any(e =>
                  Convert.ToInt64(e.Parameters.GetValueOrDefault((byte)0)) == id))
              && otherIslandIds.SetEquals(Of(witnessPeer, EventCodes.NewTeleporterNode)
                  .Select(e => Convert.ToInt64(e.Parameters.GetValueOrDefault((byte)0))).Where(otherIslandIds.Contains)),
              $"crossing from {source.GroupId} to {otherIsland.GroupId} replaces only the island's pedestal labels");
        MistsTest.Move(world, witnessSession, source.KeyInteractionPosition);
        MistsTest.Tick(world, clock, 0.11);
        MistsTest.Move(world, s2, source.KeyInteractionPosition);
        var beforeInactive = s2.Player!.PositionAt(DateTime.UtcNow);
        lock (world.Sync) s2.OnRequest(Request(new DoSimpleActionStartRequest
        {
            wf = world.GameNow, jt = 6, ju = 12, jv = source.Id, jw = true, jx = source.KeyInteractionPosition, jy = source.Direction,
        }, 4), encrypted: false);
        MistsTest.Tick(world, clock, 0.1);
        Check(Vector2.Distance(s2.Player.PositionAt(DateTime.UtcNow), beforeInactive) < 0.1,
              "an inactive island teleporter does not teleport");

        var fullUpdatesBeforePlacement = Of(peer2, EventCodes.TeleporterConnectionsFullStateUpdate).Count;
        var deliveryResponse = peer2.Responses.Count;
        var placeStartsBefore = Of(peer2, EventCodes.DeliverCarriableObjectStart).Count;
        var placeResetsBefore = Of(peer2, EventCodes.DeliverCarriableObjectReset).Count;
        var receiveStartsBefore = Of(peer2, EventCodes.ReceiveCarriableObjectStart).Count;
        var simpleStartsBeforePlacement = Of(peer2, EventCodes.DoSimpleActionStart).Count;
        var sourceCreationsBeforePlacement = Of(peer2, EventCodes.NewTeleporterNode)
            .Count(e => Convert.ToInt64(e.Parameters.GetValueOrDefault((byte)0)) == source.Id);
        lock (world.Sync) s2.OnRequest(Request(new DeliverCarriableObjectStartRequest { jn = source.Id }, 5), encrypted: false);
        var deliveryStart = peer2.Responses.ElementAtOrDefault(deliveryResponse);
        var placeStarts = Of(peer2, EventCodes.DeliverCarriableObjectStart).Skip(placeStartsBefore).ToList();
        var placeStart = placeStarts.SingleOrDefault();
        var receiveStart = Of(peer2, EventCodes.ReceiveCarriableObjectStart).LastOrDefault(e =>
            Convert.ToInt64(e.Parameters.GetValueOrDefault((byte)0)) == source.Id);
        Check(deliveryStart is { ReturnCode: 0 } && placeStart is not null
              && Of(peer2, EventCodes.ReceiveCarriableObjectStart).Count == receiveStartsBefore + 1,
              "the native placement state is established before its success response");
        var duplicateDeliveryResponse = peer2.Responses.Count;
        lock (world.Sync) s2.OnRequest(Request(new DeliverCarriableObjectStartRequest { jn = source.Id }, 5), encrypted: false);
        Check(peer2.Responses.ElementAtOrDefault(duplicateDeliveryResponse) is { ReturnCode: 0 },
              "the duplicate native placement request is accepted idempotently");
        MistsTest.Tick(world, clock, DragonAreas.KeySimpleStartDelay.TotalSeconds + 0.01);
        Check(deliveryStart is { ReturnCode: 0 } && placeStarts.Count == 1 && placeStart is not null
              && Convert.ToInt64(placeStart.Parameters.GetValueOrDefault((byte)3)) == source.Id
              && Convert.ToInt64(placeStart.Parameters.GetValueOrDefault((byte)2))
                 - Convert.ToInt64(placeStart.Parameters.GetValueOrDefault((byte)1))
                 == SpellCasts.Seconds(keyDrop.Type.DeliverSeconds),
              $"placing a key starts exactly one timed DeliverCarriableObjectStart action bar "
              + $"(rc {deliveryStart?.ReturnCode}, node {placeStart?.Parameters.GetValueOrDefault((byte)3)}, "
              + $"span {Convert.ToInt64(placeStart?.Parameters.GetValueOrDefault((byte)2) ?? 0L) - Convert.ToInt64(placeStart?.Parameters.GetValueOrDefault((byte)1) ?? 0L)}, "
              + $"expected {SpellCasts.Seconds(keyDrop.Type.DeliverSeconds)})");
        Check(deliveryStart is not null && placeStart is not null
              && peer2.Sequence.FindIndex(item => ReferenceEquals(item, deliveryStart))
                 > peer2.Sequence.FindIndex(item => ReferenceEquals(item, placeStart)),
              "the placement start event reaches the client before its success response");
        Check(Of(peer2, EventCodes.DeliverCarriableObjectReset).Count == placeResetsBefore
              && receiveStart is not null
              && peer2.Sequence.FindIndex(item => ReferenceEquals(item, placeStart))
                 < peer2.Sequence.FindIndex(item => ReferenceEquals(item, receiveStart)),
              "placement starts the authoritative player channel without a Reset that would clear its predicted state");
        var placementSimple = Of(peer2, EventCodes.DoSimpleActionStart)
            .Skip(simpleStartsBeforePlacement).LastOrDefault();
        Check(Of(peer2, EventCodes.DoSimpleActionStart).Count == simpleStartsBeforePlacement + 1
              && placementSimple is not null
              && Convert.ToInt32(placementSimple.Parameters.GetValueOrDefault((byte)3)) == 12
              && Convert.ToInt64(placementSimple.Parameters.GetValueOrDefault((byte)5)) == source.Id
              && peer2.Sequence.FindIndex(item => ReferenceEquals(item, deliveryStart))
                 < peer2.Sequence.FindIndex(item => ReferenceEquals(item, placementSimple)),
              "placement adds its SimpleAction 12 bar after the native response and ActionState 39");
        var placementFrom = s2.Player.PositionAt(DateTime.UtcNow);
        var movementCancelBefore = Of(peer2, EventCodes.DeliverCarriableObjectCancel).Count;
        MistsTest.Move(world, s2, placementFrom + new Vector2(2, 0));
        MistsTest.Tick(world, clock, 0.11);
        Check(Of(peer2, EventCodes.DeliverCarriableObjectCancel).Count == movementCancelBefore
              && Vector2.Distance(s2.Player.PositionAt(DateTime.UtcNow), placementFrom) < 0.1
              && world.Carriables.Of(s2.Player!)?.Type.Name == DragonAreas.IslandKey,
              "a walking Move during placement is corrected instead of cancelling the visible channel");
        MistsTest.Tick(world, clock, Math.Max(0.1, keyDrop.Type.DeliverSeconds) + 0.1);
        Check(instance.TeleporterConnections[source.ConnectionId] && source.State == DragonAreaTeleporterState.Active
              && destination.State == DragonAreaTeleporterState.Active
              && source.KeyTypeId == keyDrop.Type.Index && destination.KeyTypeId == 0
              && instance.TeleporterKeyNodeIds[source.ConnectionId] == source.Id
              && world.Carriables.Of(s2.Player!) is null
              && Of(peer2, EventCodes.DeliverCarriableObjectFinished).LastOrDefault() is { } placeFinished
              && Convert.ToInt32(placeFinished.Parameters.GetValueOrDefault((byte)1)) == keyDrop.Type.Index,
              "the placement channel completes: the whole route opens but the key stays on the source pedestal");
        var nodeStateChanged = Of(peer2, EventCodes.TeleporterNodeStateChanged)
            .LastOrDefault(e => Convert.ToInt64(e.Parameters.GetValueOrDefault((byte)0)) == source.Id);
        Check(nodeStateChanged is not null && Convert.ToByte(nodeStateChanged.Parameters.GetValueOrDefault((byte)1)) == 0
              && Convert.ToBoolean(nodeStateChanged.Parameters.GetValueOrDefault((byte)2))
              && Convert.ToBoolean(nodeStateChanged.Parameters.GetValueOrDefault((byte)3))
              && Convert.ToInt32(nodeStateChanged.Parameters.GetValueOrDefault((byte)4)) == keyDrop.Type.Index
              && Convert.ToByte(nodeStateChanged.Parameters.GetValueOrDefault((byte)5)) == keyDrop.Rarity,
              "678 updates the existing node so the client invokes OnNodeStateChange and refreshes the pedestal tooltip");
        Check(Of(peer2, EventCodes.NewTeleporterNode).Count(e =>
                  Convert.ToInt64(e.Parameters.GetValueOrDefault((byte)0)) == source.Id) == sourceCreationsBeforePlacement,
              "changing a teleporter connection updates the existing node with 678 instead of re-registering its map label with 677");
        var destinationNodeChanged = Of(peer2, EventCodes.TeleporterNodeStateChanged)
            .LastOrDefault(e => Convert.ToInt64(e.Parameters.GetValueOrDefault((byte)0)) == destination.Id);
        Check(destinationNodeChanged is null && !s2.Player.Visibility.Knows(destination),
              "the paired endpoint on another island is not registered as a map label");
        var witnessNode = Of(witnessPeer, EventCodes.TeleporterNodeStateChanged)
            .LastOrDefault(e => Convert.ToInt64(e.Parameters.GetValueOrDefault((byte)0)) == source.Id);
        var witnessConnection = Of(witnessPeer, EventCodes.TeleporterConnectionStateChanged)
            .LastOrDefault(e => Convert.ToString(e.Parameters.GetValueOrDefault((byte)0)) == source.ConnectionId);
        Check(witnessNode is not null && Convert.ToBoolean(witnessNode.Parameters.GetValueOrDefault((byte)2))
              && witnessConnection is { } shared && Convert.ToInt32(shared.Parameters.GetValueOrDefault((byte)1)) == 0
              && Convert.ToInt64(shared.Parameters.GetValueOrDefault((byte)2)) == instance.TeleporterStateChangedAt[source.ConnectionId],
              "activation and its transition timestamp are shared with every player on the map");
        Check(Of(peer2, EventCodes.TeleporterConnectionsFullStateUpdate).Count == fullUpdatesBeforePlacement + 1,
              "activation reasserts 679 before 680 so a late-loaded scene can create and highlight the route");
        var activationStateAt = peer2.Events.FindLastIndex(e => MistsTest.Code(e) == (int)EventCodes.TeleporterConnectionStateChanged
            && Convert.ToString(e.Parameters.GetValueOrDefault((byte)0)) == source.ConnectionId);
        var deliveryFinishedAt = peer2.Events.FindLastIndex(e => MistsTest.Code(e) == (int)EventCodes.DeliverCarriableObjectFinished);
        Check(activationStateAt >= 0 && deliveryFinishedAt > activationStateAt,
              "the active connection state reaches the client before the delivery action is completed");
        Check(Of(peer2, EventCodes.CarriedObjectUpdate).LastOrDefault() is { } released
              && Convert.ToInt32(released.Parameters.GetValueOrDefault((byte)1)) == -1
              && Convert.ToByte(released.Parameters.GetValueOrDefault((byte)2)) == 0
              && !Convert.ToBoolean(released.Parameters.GetValueOrDefault((byte)3)),
              "placing the key sends CarriedObjectUpdate -1/0 inactive and removes it from the client's hands");

        var lockedResponse = peer2.Responses.Count;
        lock (world.Sync) s2.OnRequest(Request(new RetrieveCarriableObjectStartRequest { aa8 = source.Id }, 6), encrypted: false);
        Check(peer2.Responses.ElementAtOrDefault(lockedResponse) is { ReturnCode: Smugglers.Refused }
              && instance.TeleporterConnections[source.ConnectionId],
              "a retrieval request left over from the insertion input is refused while the teleporter stays active");
        MistsTest.Tick(world, clock, DragonAreas.KeyRetrievalInputLockSeconds + 0.1);

        MistsTest.Move(world, s2, destination.KeyInteractionPosition);
        var remoteRetrieval = peer2.Responses.Count;
        var remoteRetrievalCancels = Of(peer2, EventCodes.RetrieveCarriableObjectCancel).Count;
        lock (world.Sync) s2.OnRequest(Request(new RetrieveCarriableObjectStartRequest { aa8 = destination.Id }, 7), encrypted: false);
        Check(peer2.Responses.ElementAtOrDefault(remoteRetrieval) is { ReturnCode: Smugglers.Refused }
              && instance.TeleporterConnections[source.ConnectionId]
              && source.KeyTypeId == keyDrop.Type.Index && destination.KeyTypeId == 0,
              "the far endpoint cannot remotely retrieve the key left on the source island");
        Check(Of(peer2, EventCodes.RetrieveCarriableObjectCancel).Count == remoteRetrievalCancels + 1,
              "a refused far-endpoint interaction sends 682 so the client clears its predicted pedestal action");

        var returnTeleport = peer2.Responses.Count;
        lock (world.Sync) s2.OnRequest(Request(new DoSimpleActionStartRequest
        {
            wf = world.GameNow, jt = 7, ju = 12, jv = destination.Id, jw = true,
            jx = destination.KeyInteractionPosition, jy = destination.Direction,
        }, 8), encrypted: false);
        MistsTest.Tick(world, clock, Store.DragonAreas.TeleporterUsageSeconds + 0.1);
        Check(peer2.Responses.ElementAtOrDefault(returnTeleport) is { ReturnCode: 0 }
              && Vector2.Distance(s2.Player.PositionAt(DateTime.UtcNow), source.SpawnPosition) < 2,
              "the paired endpoint still carries the open route back to the key's island");

        var retrievalResponse = peer2.Responses.Count;
        var retrieveStartsBefore = Of(peer2, EventCodes.RetrieveCarriableObjectStart).Count;
        var retrieveResetBefore = Of(peer2, EventCodes.RetrieveCarriableObjectReset).Count;
        var fullUpdatesBeforeRetrieval = Of(peer2, EventCodes.TeleporterConnectionsFullStateUpdate).Count;
        var simpleStartsBeforeRetrieval = Of(peer2, EventCodes.DoSimpleActionStart).Count;
        lock (world.Sync) s2.OnRequest(Request(new RetrieveCarriableObjectStartRequest { aa8 = source.Id }, 9), encrypted: false);
        var retrievalStart = peer2.Responses.ElementAtOrDefault(retrievalResponse);
        var retrieveStarts = Of(peer2, EventCodes.RetrieveCarriableObjectStart).Skip(retrieveStartsBefore).ToList();
        var retrieving = retrieveStarts.SingleOrDefault();
        Check(retrievalStart is { ReturnCode: 0 } && retrieving is not null,
              "the native retrieval state is established before its success response");
        var duplicateRetrievalResponse = peer2.Responses.Count;
        lock (world.Sync) s2.OnRequest(Request(new RetrieveCarriableObjectStartRequest { aa8 = source.Id }, 9), encrypted: false);
        Check(peer2.Responses.ElementAtOrDefault(duplicateRetrievalResponse) is { ReturnCode: 0 },
              "the duplicate native retrieval request is accepted idempotently");
        MistsTest.Tick(world, clock, DragonAreas.KeySimpleStartDelay.TotalSeconds + 0.01);
        Check(retrievalStart is { ReturnCode: 0 } && retrieveStarts.Count == 1 && retrieving is not null
              && Convert.ToInt64(retrieving.Parameters.GetValueOrDefault((byte)3)) == source.Id
              && Convert.ToInt32(retrieving.Parameters.GetValueOrDefault((byte)4)) == keyDrop.Type.Index
              && Convert.ToByte(retrieving.Parameters.GetValueOrDefault((byte)5)) == keyDrop.Rarity
              && Convert.ToInt64(retrieving.Parameters.GetValueOrDefault((byte)2))
                 > Convert.ToInt64(retrieving.Parameters.GetValueOrDefault((byte)1)),
              "retrieving from the source pedestal starts exactly one timed RetrieveCarriableObjectStart action bar");
        Check(retrievalStart is not null && retrieving is not null
              && peer2.Sequence.FindIndex(item => ReferenceEquals(item, retrievalStart))
                 > peer2.Sequence.FindIndex(item => ReferenceEquals(item, retrieving)),
              "the retrieval start event reaches the client before its success response");
        Check(Of(peer2, EventCodes.RetrieveCarriableObjectReset).Count == retrieveResetBefore,
              "retrieval starts without a Reset that would clear its predicted action state");
        var retrievalSimple = Of(peer2, EventCodes.DoSimpleActionStart)
            .Skip(simpleStartsBeforeRetrieval).LastOrDefault();
        Check(Of(peer2, EventCodes.DoSimpleActionStart).Count == simpleStartsBeforeRetrieval + 1
              && retrievalSimple is not null
              && Convert.ToInt32(retrievalSimple.Parameters.GetValueOrDefault((byte)3)) == 12
              && Convert.ToInt64(retrievalSimple.Parameters.GetValueOrDefault((byte)5)) == source.Id
              && peer2.Sequence.FindIndex(item => ReferenceEquals(item, retrievalStart))
                 < peer2.Sequence.FindIndex(item => ReferenceEquals(item, retrievalSimple)),
              "retrieval adds its SimpleAction 12 bar after the native response and ActionState 44");
        Check(Of(peer2, EventCodes.LosingCarriableObjectStart).LastOrDefault(e =>
                  Convert.ToInt64(e.Parameters.GetValueOrDefault((byte)0)) == source.Id) is { } losing
              && Convert.ToInt32(losing.Parameters.GetValueOrDefault((byte)2)) == keyDrop.Type.Index
              && Convert.ToByte(losing.Parameters.GetValueOrDefault((byte)1)) == keyDrop.Rarity,
              "the pedestal also enters the losing-carriable animation for its inserted key");
        var retrievalFrom = s2.Player.PositionAt(DateTime.UtcNow);
        var retrievalCancelBefore = Of(peer2, EventCodes.RetrieveCarriableObjectCancel).Count;
        MistsTest.Move(world, s2, retrievalFrom + new Vector2(2, 0));
        MistsTest.Tick(world, clock, 0.11);
        Check(Of(peer2, EventCodes.RetrieveCarriableObjectCancel).Count == retrievalCancelBefore
              && Vector2.Distance(s2.Player.PositionAt(DateTime.UtcNow), retrievalFrom) < 0.1
              && instance.TeleporterConnections[source.ConnectionId] && source.KeyTypeId == keyDrop.Type.Index
              && world.Carriables.Of(s2.Player!) is null,
              "a walking Move during retrieval is corrected instead of cancelling the visible channel");
        var cancelsBefore = Of(peer2, EventCodes.DoSimpleActionCancel).Count;
        lock (world.Sync) s2.OnRequest(Request(new RetrieveCarriableObjectCancelRequest(), 11), encrypted: false);
        Check(instance.TeleporterConnections[source.ConnectionId] && source.KeyTypeId == keyDrop.Type.Index
              && world.Carriables.Of(s2.Player!) is null
              && Of(peer2, EventCodes.RetrieveCarriableObjectCancel).Any(e =>
                  Convert.ToInt64(e.Parameters.GetValueOrDefault((byte)0)) == s2.Player.Id)
              && Of(peer2, EventCodes.DoSimpleActionCancel).Count == cancelsBefore + 1,
              "cancelling retrieval closes its progress bar and leaves the key inserted");
        var simpleFinishesBeforeRetrieval = Of(peer2, EventCodes.DoSimpleActionFinished).Count;
        lock (world.Sync) s2.OnRequest(Request(new RetrieveCarriableObjectStartRequest { aa8 = source.Id }, 12), encrypted: false);
        MistsTest.Tick(world, clock, Math.Max(0.1, keyDrop.Type.DeliverSeconds) + 0.1);
        Check(!instance.TeleporterConnections[source.ConnectionId]
              && source.State == DragonAreaTeleporterState.Inactive && source.KeyTypeId == 0
              && teleporters.Where(n => n.ConnectionId == source.ConnectionId).All(n => n.KeyTypeId == 0)
              && !instance.TeleporterKeyNodeIds.ContainsKey(source.ConnectionId)
              && world.Carriables.Of(s2.Player!)?.Type.Name == DragonAreas.IslandKey
              && Of(peer2, EventCodes.RetrieveCarriableObjectFinished).LastOrDefault() is { } retrieved
              && Convert.ToInt32(retrieved.Parameters.GetValueOrDefault((byte)1)) == keyDrop.Type.Index
              && Of(peer2, EventCodes.DoSimpleActionFinished).Count == simpleFinishesBeforeRetrieval + 1,
              "retrieving the key puts it back into the player's hands and closes both endpoints of the connection");
        Check(Of(peer2, EventCodes.CarriedObjectUpdate).LastOrDefault() is { } carriedAgain
              && Convert.ToInt32(carriedAgain.Parameters.GetValueOrDefault((byte)1)) == keyDrop.Type.Index
              && Convert.ToByte(carriedAgain.Parameters.GetValueOrDefault((byte)2)) == keyDrop.Rarity
              && Convert.ToBoolean(carriedAgain.Parameters.GetValueOrDefault((byte)3)),
              "retrieving the key sends CarriedObjectUpdate active so it can be carried elsewhere");
        Check(Of(peer2, EventCodes.LosingCarriableObjectFinished).LastOrDefault(e =>
                  Convert.ToInt64(e.Parameters.GetValueOrDefault((byte)0)) == source.Id) is { } lost
              && Convert.ToBoolean(lost.Parameters.GetValueOrDefault((byte)1))
              && Convert.ToInt32(lost.Parameters.GetValueOrDefault((byte)3)) == keyDrop.Type.Index
              && Convert.ToByte(lost.Parameters.GetValueOrDefault((byte)2)) == keyDrop.Rarity,
              "the node's losing-carriable animation completes after its key data is cleared");
        var clearedNodes = Of(peer2, EventCodes.TeleporterNodeStateChanged)
            .Where(e => Convert.ToInt64(e.Parameters.GetValueOrDefault((byte)0)) is var id && (id == source.Id || id == destination.Id))
            .GroupBy(e => Convert.ToInt64(e.Parameters.GetValueOrDefault((byte)0)))
            .ToDictionary(g => g.Key, g => g.Last());
        Check(clearedNodes.Count == 1 && clearedNodes.ContainsKey(source.Id)
              && clearedNodes.Values.All(e => Convert.ToByte(e.Parameters.GetValueOrDefault((byte)1)) == 1
                  && !Convert.ToBoolean(e.Parameters.GetValueOrDefault((byte)2))
                  && !Convert.ToBoolean(e.Parameters.GetValueOrDefault((byte)3))
                  && Convert.ToInt32(e.Parameters.GetValueOrDefault((byte)4)) == 0
                  && Convert.ToByte(e.Parameters.GetValueOrDefault((byte)5)) == 0)
              && !s2.Player.Visibility.Knows(destination),
              "retrieving the key clears the visible pedestal while the route table carries both endpoints ("
              + string.Join(", ", Of(peer2, EventCodes.TeleporterNodeStateChanged)
                  .Where(e => Convert.ToInt64(e.Parameters.GetValueOrDefault((byte)0)) is var id && (id == source.Id || id == destination.Id))
                  .TakeLast(6)
                  .Select(e => $"#{e.Parameters.GetValueOrDefault((byte)0)}:{e.Parameters.GetValueOrDefault((byte)1)}/"
                               + $"{e.Parameters.GetValueOrDefault((byte)2)}/{e.Parameters.GetValueOrDefault((byte)4)}"))
              + ")");
        Check(Of(peer2, EventCodes.TeleporterNodeStateChanged).LastOrDefault(e =>
                  Convert.ToInt64(e.Parameters.GetValueOrDefault((byte)0)) == source.Id) is { } retrievedNodeState
              && Convert.ToByte(retrievedNodeState.Parameters.GetValueOrDefault((byte)1)) == 1
              && !Convert.ToBoolean(retrievedNodeState.Parameters.GetValueOrDefault((byte)2))
              && !Convert.ToBoolean(retrievedNodeState.Parameters.GetValueOrDefault((byte)3))
              && Convert.ToInt32(retrievedNodeState.Parameters.GetValueOrDefault((byte)4)) == 0
              && Convert.ToByte(retrievedNodeState.Parameters.GetValueOrDefault((byte)5)) == 0,
              "678 clears the key-present state so the pedestal tooltip changes after retrieval");
        Check(Of(peer2, EventCodes.TeleporterConnectionStateChanged).LastOrDefault(e =>
                  Convert.ToString(e.Parameters.GetValueOrDefault((byte)0)) == source.ConnectionId) is { } closed
              && Convert.ToInt32(closed.Parameters.GetValueOrDefault((byte)1)) == 1
              && Of(witnessPeer, EventCodes.TeleporterConnectionStateChanged).LastOrDefault(e =>
                  Convert.ToString(e.Parameters.GetValueOrDefault((byte)0)) == source.ConnectionId) is { } witnessClosed
              && Convert.ToInt32(witnessClosed.Parameters.GetValueOrDefault((byte)1)) == 1,
              "the closed connection is broadcast to every player with its inactive state and transition timestamp");
        var retrievalRouteTableAt = peer2.Events.FindLastIndex(e =>
            MistsTest.Code(e) == (int)EventCodes.TeleporterConnectionsFullStateUpdate);
        Check(Of(peer2, EventCodes.TeleporterConnectionsFullStateUpdate).Count > fullUpdatesBeforeRetrieval
              && retrievalRouteTableAt >= 0
              && retrievalRouteTableAt < peer2.Events.FindLastIndex(e =>
                  MistsTest.Code(e) == (int)EventCodes.TeleporterConnectionStateChanged
                  && Convert.ToString(e.Parameters.GetValueOrDefault((byte)0)) == source.ConnectionId
                  && Convert.ToInt32(e.Parameters.GetValueOrDefault((byte)1)) == 1),
              "retrieval reasserts the scene-local 679 table before closing the route with 680");
        var retrieveStateAt = peer2.Events.FindLastIndex(e => MistsTest.Code(e) == (int)EventCodes.TeleporterConnectionStateChanged
            && Convert.ToString(e.Parameters.GetValueOrDefault((byte)0)) == source.ConnectionId
            && Convert.ToInt32(e.Parameters.GetValueOrDefault((byte)1)) == 1);
        var retrieveFinishedAt = peer2.Events.FindLastIndex(e => MistsTest.Code(e) == (int)EventCodes.RetrieveCarriableObjectFinished);
        Check(retrieveStateAt >= 0 && retrieveFinishedAt > retrieveStateAt,
              "the inactive connection state reaches the client before the retrieval action is completed");

        var responsesBeforeDrop = peer2.Responses.Count;
        lock (world.Sync) s2.OnRequest(Request(new CastStartRequest
        {
            wf = world.GameNow, dx = 22, d0 = world.Spells!.IdOf("DROP_POWER_CRYSTAL"), d2 = s2.Player.PositionAt(DateTime.UtcNow), d4 = 12,
        }, 10), encrypted: false);
        var aDrop = inside.Objects.Values.OfType<CarriableDrop>().LastOrDefault(d => d.Type.Name == DragonAreas.IslandKey && d.TakenBy is null);
        Check(peer2.Responses.Count == responsesBeforeDrop && world.Carriables.Of(s2.Player!) is null && aDrop is not null,
              "A's DROP_POWER_CRYSTAL cast releases the carried island key instead of being refused NotInSlot");
        MistsTest.Move(world, s2, aDrop!.Position);
        lock (world.Sync) Check(world.Carriables.StartPickup(s2.Player!, aDrop.Id) is null, "the A-dropped key can be picked up again");
        MistsTest.Tick(world, clock, Math.Max(0.2, aDrop.Type.PickupSeconds) + 0.1);
        Check(world.Carriables.Of(s2.Player!)?.Type.Name == DragonAreas.IslandKey, "the A-dropped key is carried again for the redirect test");

        var redirectSource = teleporters.First(n => n.ConnectionId != source.ConnectionId);
        var redirectDestination = teleporters.Single(n => n != redirectSource && n.ConnectionId == redirectSource.ConnectionId);
        MistsTest.Move(world, s2, redirectSource.KeyInteractionPosition);
        lock (world.Sync) s2.OnRequest(Request(new DeliverCarriableObjectStartRequest { jn = redirectSource.Id }, 11), encrypted: false);
        MistsTest.Tick(world, clock, 0.22);
        MistsTest.Tick(world, clock, 0.11);
        MistsTest.Tick(world, clock, Math.Max(0.1, keyDrop.Type.DeliverSeconds) + 0.1);
        Check(instance.TeleporterConnections[redirectSource.ConnectionId]
              && !instance.TeleporterConnections[source.ConnectionId] && world.Carriables.Of(s2.Player!) is null,
              "the retrieved key redirects the route by activating a different teleporter connection");
        lock (world.Sync) witnessSession.OnDisconnected("shared teleporter check done");

        var asked = peer2.Responses.Count;
        lock (world.Sync) s2.OnRequest(Request(new DoSimpleActionStartRequest
        {
            wf = world.GameNow, jt = 7, ju = 12, jv = redirectSource.Id, jw = true,
            jx = redirectSource.KeyInteractionPosition, jy = redirectSource.Direction,
        }, 12), encrypted: false);
        var start = peer2.Responses.ElementAtOrDefault(asked);
        MistsTest.Tick(world, clock, 0.1);
        var actionStart = Of(peer2, EventCodes.DoSimpleActionStart).LastOrDefault(e =>
            Convert.ToInt64(e.Parameters.GetValueOrDefault((byte)5)) == redirectSource.Id);
        Check(actionStart is not null
              && Convert.ToInt64(actionStart.Parameters.GetValueOrDefault((byte)2))
                 - Convert.ToInt64(actionStart.Parameters.GetValueOrDefault((byte)1))
                 == SpellCasts.Seconds(Store.DragonAreas.TeleporterUsageSeconds)
              && Vector2.Distance(s2.Player.PositionAt(DateTime.UtcNow), redirectSource.KeyInteractionPosition) < 2,
              "the teleporter starts a 1.25 s simple-action channel before moving the player");
        MistsTest.Tick(world, clock, Store.DragonAreas.TeleporterUsageSeconds + 0.1);
        var arrived = s2.Player!.PositionAt(DateTime.UtcNow);
        Check(start is { ReturnCode: 0 } && start.Parameters.GetValueOrDefault((byte)0) is (byte)7
              && start.Parameters.GetValueOrDefault((byte)1) is (byte)12
              && Of(peer2, EventCodes.DoSimpleActionStart).Any(e => Convert.ToInt64(e.Parameters[5]) == redirectSource.Id)
              && Of(peer2, EventCodes.DoSimpleActionFinished).Any(e => Convert.ToInt64(e.Parameters[3]) == redirectSource.Id)
              && Vector2.Distance(arrived, redirectDestination.SpawnPosition) < 2,
              $"UseTeleporterNode action 12: {redirectSource.GroupId} -> {redirectDestination.GroupId}, "
              + $"arrival {arrived} (expected {redirectDestination.SpawnPosition})");

        for (var i = 0; i < youngDrakes.Count; i++)
        {
            var questEvents = Of(peer2, EventCodes.DragonAreaMainQuestStateUpdate).Count;
            var localQuestEvents = Of(peer2, EventCodes.LocalQuestProgressUpdate).Count;
            lock (world.Sync) world.DragonAreas.Killed(inside, youngDrakes[i], s2.Player!, [s2.Player!]);
            var quest = Of(peer2, EventCodes.DragonAreaMainQuestStateUpdate).LastOrDefault();
            Check(Of(peer2, EventCodes.DragonAreaMainQuestStateUpdate).Count == questEvents + 1 && quest is not null
                  && Convert.ToByte(quest.Parameters.GetValueOrDefault((byte)0)) ==
                  (i == youngDrakes.Count - 1 ? (byte)DragonAreaMainQuestState.BossSpawned : (byte)DragonAreaMainQuestState.Started)
                  && Convert.ToInt32(quest.Parameters.GetValueOrDefault((byte)2)) == youngDrakes.Count
                  && Convert.ToInt32(quest.Parameters.GetValueOrDefault((byte)3)) == i + 1,
                  $"young drake {i + 1}/{youngDrakes.Count} sends 691 with its main-quest progress and the boss state at the fourth");
            Check(Of(peer2, EventCodes.LocalQuestProgressUpdate).Count == localQuestEvents + 1
                  && Of(peer2, EventCodes.LocalQuestProgressUpdate).Last().Parameters.GetValueOrDefault((byte)2) is bool[] { Length: 1 } done && done[0],
                  $"young drake {i + 1}/{youngDrakes.Count} finishes its own local-quest minimap objective (543)");
            if (i < youngDrakes.Count - 1)
                Check(!instance.BossSpawned && !inside.Objects.Values.OfType<Mob>().Any(m => m.Template.Name == instance.Mode.BossMob),
                    $"{i + 1} young drake(s) dead: the fire drake is still absent");
        }
        boss = inside.Objects.Values.OfType<Mob>().FirstOrDefault(m => m.Id == instance.BossId);
        Check(instance.BossSpawned && boss?.Template.Name == instance.Mode.BossMob,
              "the fourth young drake summons the fire drake");

        var questExit = instance.QuestExits.Single();
        MistsTest.Move(world, s2, questExit.Position + new Vector2(3, 3));
        var exitEvents = Of(peer2, EventCodes.DragonAreaExitStatusUpdate).Count;
        var bossQuestEvents = Of(peer2, EventCodes.DragonAreaMainQuestStateUpdate).Count;
        lock (world.Sync) world.DragonAreas.Killed(inside, boss!, s2.Player!, [s2.Player!]);
        var bossQuest = Of(peer2, EventCodes.DragonAreaMainQuestStateUpdate).LastOrDefault();
        Check(instance.BossDefeated && instance.Energy.GetValueOrDefault(hero.Id) > 0
              && Of(peer2, EventCodes.DragonAreaMainQuestStateUpdate).Count == bossQuestEvents + 1
              && bossQuest is not null && Convert.ToByte(bossQuest.Parameters.GetValueOrDefault((byte)0)) == (byte)DragonAreaMainQuestState.BossCleared
              && instance.QuestExits.All(e => e.State == DragonAreaExitState.Active)
              && Of(peer2, EventCodes.DragonAreaExitStatusUpdate).Skip(exitEvents).Any(e => Convert.ToInt64(e.Parameters[0]) == questExit.Id
                  && Convert.ToInt32(e.Parameters.GetValueOrDefault((byte)1)) == 0)
              && inside.Objects.Values.OfType<LootChest>().Where(c => instance.RewardChests.Contains(c.Id)).All(c => c.LockState == 6),
              $"boss {boss!.Template.Name} killed: energy {instance.Energy.GetValueOrDefault(hero.Id)}, 696 activates the main portal, the reward unlocks");

        lock (world.Sync) s2.Player!.Teleport(reward!.Position, reward.Direction, DateTime.UtcNow);
        var opened = world.Dungeons.UseChest(s2.Player!, reward);
        Check(opened is null && reward.Rolled && reward.LockState is 7 or 8,
              $"the boss reward chest opens and rolls: {opened ?? "RC 0"}, state {reward.LockState}, {reward.Items.Count} item(s)");

        var exit = inside.Objects.Values.OfType<DragonAreaExit>().Where(x => x.State == DragonAreaExitState.Active).MinBy(x => Vector2.Distance(x.Position, s2.Player.PositionAt(DateTime.UtcNow)))!;
        MistsTest.Move(world, s2, exit.Position);
        lock (world.Sync) s2.OnRequest(Request(new ExitEnterStartRequest { wf = world.GameNow, kq = exit.Id }, 4), encrypted: false);
        var started = !Of(peer2, EventCodes.ExitEnterCancel).Any(); // accepted: no answer, no 254 (237 goes to the observers; the client runs its own bar)
        MistsTest.Tick(world, clock, 2.1);
        var outward = peer2.Responses[^1];
        var (s3, _, home) = MistsTest.Join(world, hero.Id);
        Check(started && outward.Parameters.GetValueOrDefault((byte)0) is Cluster && home.a8i == Cluster && Vector2.Distance(home.a8j, entrance.Position) < 6 && s3.Player!.Character.DungeonReturn is null,
              $"237 at an exit: the channel, then the push {{0 {Cluster}}}, the Join in front of the entrance (got {outward.Parameters.GetValueOrDefault((byte)0)} {home.a8j}, started {started}, entrance {entrance.Position}, status {s3.Status} return {s3.Player?.Character.DungeonReturn})");

        Check(world.DragonAreas.Find(instance.Id) is not null, "the instance stays while empty");
        MistsTest.Tick(world, clock, 301);
        Check(world.DragonAreas.Find(instance.Id) is null && world.Maps.Find(instance.Id) is null, "empty for 300 s: closed, its map gone");
        world.Dispose();
        characters.Dispose();
        try { Directory.Delete(dir, true); } catch (IOException) { }
    }

    private static void Natural()
    {
        var info = Store.World;
        var yellow = info.Clusters.Where(c => c.Type == "OPENPVP_YELLOW" && ClusterNameInfo.Parse(c.File) is { Type: 0, Continent: 1, Tier: 5 or 6 })
            .Select(c => Store.Get(c.Id)).FirstOrDefault(t => t.Resources?.Placements.Any(p => p.Name == ClusterTemplate.TrackingPrefab) == true);
        var treasures = Store.Treasures;
        _ = Store.DragonAreas;
        Check(yellow is not null && treasures.DragonEntranceEventsFor("Royal", "OPENPVP_YELLOW", yellow.Name.Tier ?? 5).Count == 3,
              $"a royal yellow T5/T6 map with tracking spots ({yellow?.Id}), 3 DRAGONAREA_ENTRANCE events there");
        var (world, _, dir, characters) = MistsTest.NewWorld(new MistsOptions(), 5);
        DragonAreaEntrance? drawn = null;
        for (var i = 0; i < 40 && drawn is null; i++)
            drawn = world.DragonAreas.Populate(new Map(yellow!.Id), yellow).OfType<DragonAreaEntrance>().FirstOrDefault();
        var spots = yellow!.Resources!.Placements.Where(p => p.Name == ClusterTemplate.TrackingPrefab).Select(p => p.Position).ToList();
        Check(drawn is not null && drawn.Type.Name.StartsWith("DRAGON_AREA_ORANGE_", StringComparison.Ordinal) && spots.Contains(drawn.Position) && drawn.Origin is not null
              && drawn.Event().edy == DragonAreas.EntranceTile(yellow.Name, drawn.Type),
              $"an orange entrance drawn on one of the {spots.Count} tracking spots with the biome/sub-biome portal tile (got {drawn?.Type.Name}, {drawn?.Event().edy})");
        var off = new World(new ServerConfig { JoinByCharacterId = true, DragonAreaNaturalSpawn = false }, characters, Client.Items) { Sync = new object(), Clusters = Store };
        Check(Enumerable.Range(0, 20).All(_ => !off.DragonAreas.Populate(new Map(yellow.Id), yellow).Any()), "DragonAreas:NaturalSpawn false: none");
        off.Dispose();
        world.Dispose();
        characters.Dispose();
        try { Directory.Delete(dir, true); } catch (IOException) { }
    }

    private static void Check(bool cond, string what) => AlbionTests.Check(cond, what);
}
