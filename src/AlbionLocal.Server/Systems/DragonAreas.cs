using System.Globalization;
using System.Numerics;
using AlbionLocal.Photon;
using AlbionLocal.Server.Data;
using AlbionLocal.Server.Entities;
using AlbionLocal.Server.Game;
using AlbionLocal.Server.Protocol;

namespace AlbionLocal.Server.Systems;

/// <summary>A built dragon area instance, not yet registered (off the world thread): its Guid, mode, map, faction, the a88 layout with its bytes and the cluster from it.</summary>
public sealed record DragonAreaBuild(Guid Guid, DragonAreaMode Mode, DragonAreaMap Map, string Faction, DragonAreaLayout Layout, byte[] Bytes, ClusterTemplate Template)
{
    public string Id => DragonAreaIds.InstanceId(Guid);
}

/// <summary>DragonAreaMainQuestState in the client data.</summary>
public enum DragonAreaMainQuestState : byte
{
    NotStarted = 0,
    Started = 1,
    AllPrimaryQuestsClearedWaitingForBossSpawn = 2,
    BossSpawned = 3,
    BossCleared = 4,
}

/// <summary>One of the four young-drake objectives shown by the client's local quest map labels.</summary>
public sealed class DragonQuestObjective(long id, int questIndex, Vector2 position, long mobId)
{
    public long Id { get; } = id;
    public int QuestIndex { get; } = questIndex;
    public Vector2 Position { get; } = position;
    public long MobId { get; } = mobId;
    public bool Finished { get; set; }
}

/// <summary>
/// One dragon area instance ("@DRAGONAREA@&lt;guid&gt;"): its build, the way back (in front of the entrance it was entered by), its times from the
/// map (clusterclosetime: no newcomer after it; clustershutdowntime: everyone out), who was sent in, and the arrival its team shares.
/// </summary>
public sealed class DragonAreaInstance(DragonAreaBuild build)
{
    public DragonAreaBuild Build { get; } = build;
    public string Id => Build.Id;
    public DragonAreaMode Mode => Build.Mode;
    public DragonAreaMap Map => Build.Map;
    public int Tier => Build.Map.Tier;
    public ClusterTemplate Template => Build.Template;
    public byte[] Bytes => Build.Bytes;

    /// <summary>Where the exits lead and a death or the shutdown sends the players: the entrance's cluster, in front of it.</summary>
    public required Arrival Back { get; init; }

    public required TimeSpan Created { get; init; }
    public required TimeSpan CloseAt { get; init; }
    public required TimeSpan ShutdownAt { get; init; }

    /// <summary>The team's arrival (an exit of the instance, chosen at the first send).</summary>
    public Arrival? Arrival { get; set; }

    public HashSet<Guid> Entered { get; } = [];
    public Dictionary<Guid, TimeSpan> Arriving { get; } = [];
    public Dictionary<Guid, long> Energy { get; } = [];
    public HashSet<long> RewardChests { get; } = [];
    public HashSet<long> YoungDrakes { get; } = [];
    public List<DragonAreaExit> QuestExits { get; } = [];
    public List<DragonAreaTeleporterNode> Teleporters { get; } = [];
    public Dictionary<string, bool> TeleporterConnections { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, long> TeleporterStateChangedAt { get; } = new(StringComparer.Ordinal);
    /// <summary>The endpoint that physically holds the inserted key; the paired endpoint only shares the open route.</summary>
    public Dictionary<string, long> TeleporterKeyNodeIds { get; } = new(StringComparer.Ordinal);
    public HashSet<long> KeyDroppedGuardians { get; } = [];
    public long BossId { get; set; }
    public long KeyBearerId { get; set; }
    public List<DragonQuestObjective> QuestObjectives { get; } = [];
    public List<Vector2> KeyPedestals { get; } = [];
    public Dictionary<long, Vector2> KeyPedestalByMob { get; } = [];

    /// <summary>The client's 690/691 main quest state and its young-drake progress.</summary>
    public DragonAreaMainQuestState MainQuestState { get; set; } = DragonAreaMainQuestState.Started;
    public int PrimaryQuestProgress { get; set; }
    public int PrimaryQuestTarget { get; set; } = 4;
    public long MainQuestStateAt { get; set; }

    /// <summary>The chest-side key pedestal marker nearest the key bearer: the generated key's fixed spawn point.</summary>
    public Vector2? KeyPedestal { get; set; }
    public Vector2 BossSpawn { get; set; }
    public bool BossSpawned { get; set; }
    public bool BossDefeated { get; set; }
    public TimeSpan? EmptySince { get; set; }
    public bool Closed { get; set; }
    public bool WarnedAlert { get; set; }

    public override string ToString() => $"dragon area {Mode.Name} {Map.Id} {Id}";
}

/// <summary>
/// Dragon areas, the Ancient Lands (analysis/work/stageR/dragon-areas/SPEC.md, "SPEC" here). Part one: the open-world entrance (694) with its life
/// cycle. Part two: the entrances drawn by treasuredistribution.xml on the tracking spots (<see cref="Populate"/>), the use (549: the
/// UsingDragonAreaEntranceStateUpdate 699 Channeling, then WaitingToEnter, which opens the client's matchmaking window), the entry (550: the team
/// of the party waiting at the entrance, the mode of its size, the a88 instance built off the world thread, the ChangeCluster push
/// {0 id, 3 a88, 4 the mode's clustertype, 5 the tier}), the instance's exits (695, ExitEnterStart 237 → out in front of the entrance), the
/// shutdown, a relog and a dead instance. Dragon energy, Spirit Essence statues, teleporter keys and the boss are run too.
/// Under <see cref="World.Sync"/>, except the builds.
/// </summary>
public sealed class DragonAreas(World world)
{
    /// <summary>The channel of the use before the player waits to enter [assume: no data names it; the client takes the server's stamps].</summary>
    public const double UseChannelSeconds = 3;

    /// <summary>An instance empty this long (and past its arrivals' grace) closes [assume].</summary>
    public const double EmptySeconds = 300;

    /// <summary>The carriable dropped by the island's key-bearing Spirit Weaver and consumed at a teleporter pedestal.</summary>
    public const string IslandKey = "DRAGON_AREA_ISLAND_KEY";

    /// <summary>Ignores a retrieval request still arriving from the input that completed the key insertion.</summary>
    public const double KeyRetrievalInputLockSeconds = 1.25;

    /// <summary>A placement or retrieval channel ends as soon as its actor moves farther than this from where it started.</summary>
    public const float KeyActionMoveTolerance = 1;

    /// <summary>r0.SimpleAction.UseDragonAreaRunestone.</summary>
    public const byte RunestoneAction = 13;

    /// <summary>The client's interaction distance for a runestone.</summary>
    public const float RunestoneReach = 6;

    /// <summary>The authored Keeper camp around a Spirit Essence statue keeps the statue protected until cleared.</summary>
    public const float RunestoneGuardRadius = 15;

    /// <summary>Let the native carriable response establish ActionState 39/44 before the HUD compatibility channel.</summary>
    public static readonly TimeSpan KeySimpleStartDelay = TimeSpan.FromMilliseconds(150);

    /// <summary>The way back stands this far in front (south) of the entrance [assume].</summary>
    public const float BackOffset = 4;

    /// <summary>UsingDragonAreaEntranceState (Invalid, Channeling, WaitingToEnter, Locked) and am6.UpdateType (Active, Canceled, Succeeded, Reconnect).</summary>
    public const byte StateInvalid = 0, StateChanneling = 1, StateWaiting = 2, UpdateActive = 0, UpdateCanceled = 1, UpdateSucceeded = 2;

    private readonly List<DragonAreaEntrance> _entrances = [];
    private readonly Dictionary<string, DragonAreaInstance> _instances = new(StringComparer.Ordinal);
    private readonly List<Task> _builds = [];
    private readonly Dictionary<Player, Queue<TimeSpan>> _teleporterSync = [];
    private readonly Dictionary<Player, KeyPedestalAction> _keyPedestalActions = [];
    private readonly Dictionary<Player, byte> _keySimpleCounters = [];
    private readonly Dictionary<Player, RunestoneActionState> _runestoneActions = [];
    private readonly Dictionary<Player, TeleporterUse> _teleporterUses = [];
    private readonly Dictionary<long, (Map Map, Vector2 Position)> _keyMapMarkers = [];
    private readonly Dictionary<Player, (int X, int Z)> _teleporterCells = [];
    private readonly Dictionary<Player, string> _teleporterGroups = [];

    /// <summary>
    /// One placement or retrieval from request acceptance to completion. The native carriable state starts before the
    /// operation response; the HUD SimpleAction channel follows one tick later so ActionState 39/44 cannot overwrite it.
    /// </summary>
    private sealed class KeyPedestalAction(Map map, DragonAreaTeleporterNode node, bool delivery, int typeId, byte rarity,
        Vector2 from, long start, long end, TimeSpan duration, TimeSpan simpleStartAt, byte simpleCounter)
    {
        public Map Map { get; } = map;
        public DragonAreaTeleporterNode Node { get; } = node;
        public bool Delivery { get; } = delivery;
        public int TypeId { get; } = typeId;
        public byte Rarity { get; } = rarity;
        public Vector2 From { get; } = from;
        public long Start { get; } = start;
        public long End { get; } = end;
        public TimeSpan Duration { get; } = duration;
        public TimeSpan SimpleStartAt { get; } = simpleStartAt;
        public byte SimpleCounter { get; } = simpleCounter;
        public TimeSpan Due { get; set; }
        public bool Started { get; set; }
        public bool SimpleStarted { get; set; }
    }
    private sealed record RunestoneActionState(Map Map, DragonAreaRunestone Runestone, byte Counter, bool Flag, TimeSpan Due);
    private sealed record TeleporterUse(Map Map, DragonAreaTeleporterNode Node, DragonAreaTeleporterNode Destination,
        byte Counter, byte Action, bool Flag, Vector2 From, TimeSpan Due);

    /// <summary>A visible pedestal channel owns the player's movement until it completes or is cancelled.</summary>
    public bool KeyPedestalChannelActive(Player p) =>
        _keyPedestalActions.TryGetValue(p, out var action) && action.Started;

    /// <summary>A player using an entrance: its state and stamps, and the clock time its channel ends.</summary>
    public sealed class Using(DragonAreaEntrance entrance)
    {
        public DragonAreaEntrance Entrance { get; } = entrance;
        public byte State { get; set; } = StateChanneling;
        public long Start { get; set; }
        public long End { get; set; }
        public TimeSpan Due { get; set; }
    }

    private readonly Dictionary<Player, Using> _using = [];

    /// <summary>A build under way for a team at an entrance.</summary>
    private sealed record PendingEntry(Task<DragonAreaBuild> Build, List<Player> Team, DragonAreaEntrance Entrance, Arrival Back, TimeSpan Since);

    private readonly List<PendingEntry> _pending = [];

    /// <summary>An exit channel: the exit, its due time, where it began.</summary>
    private readonly Dictionary<Player, (DragonAreaExit Exit, TimeSpan Due, Vector2 From)> _exiting = [];

    private Random Rng => _rng ??= world.MapSeed is { } seed ? new Random(seed) : new Random();
    private Random? _rng;

    /// <summary>The live entrances.</summary>
    public IReadOnlyList<DragonAreaEntrance> Entrances => _entrances;

    /// <summary>The live instances.</summary>
    public IReadOnlyCollection<DragonAreaInstance> Instances => _instances.Values;

    /// <summary>The live instance of id <paramref name="cluster"/>; null for any other cluster or a closed one.</summary>
    public DragonAreaInstance? Find(string? cluster) => cluster is not null && _instances.TryGetValue(cluster, out var i) && !i.Closed ? i : null;

    public bool IsLive(string cluster) => _instances.ContainsKey(cluster);

    /// <summary>A carried test key for the island teleporters (the GM command and the self-test).</summary>
    public CarriableDrop? SpawnIslandKey(Map map, Vector2 at)
    {
        if (world.Smugglers.Data?.Carriable(IslandKey) is not { Rarities.Count: > 0 } keyType) return null;
        var rarity = keyType.Rarities.Keys.Order().First();
        return world.Carriables.Drop(map, keyType, rarity, at);
    }

    /// <summary>
    /// A guardian-dropped key is no longer on the ground: clear its dedicated 698 minimap marker. Other drops use
    /// their normal NewCarriableObject label and are not tracked here.
    /// </summary>
    public void KeyRemoved(CarriableDrop drop)
    {
        if (!_keyMapMarkers.Remove(drop.Id, out var marker) || marker.Map.Unloaded) return;
        var update = new DragonAreaTeleporterKeyUpdateEvent
        {
            edq = drop.Id,
            edr = world.GameNow,
            eds = marker.Position,
            edt = 0,
        };
        foreach (var viewer in marker.Map.Players.Values) viewer.Session.Send(update);
    }

    /// <summary>The use state of <paramref name="p"/>, or null.</summary>
    public Using? UsingOf(Player p) => _using.GetValueOrDefault(p);

    /// <summary>The builds under way (the self-test waits for them).</summary>
    public Task Building()
    {
        _builds.RemoveAll(t => t.IsCompleted);
        return Task.WhenAll(_builds);
    }

    // ---- the entrances ----

    /// <summary>
    /// A new entrance of <paramref name="typeName"/> on <paramref name="map"/> at <paramref name="at"/>: Open for the type's lifetime, then Closed for
    /// its despawntime [infer: the entrance type's times], then gone. <paramref name="add"/> false: not put on the map (a map's fill adds it).
    /// Null with the reason when the data or the type is missing or the map has no template.
    /// </summary>
    public (DragonAreaEntrance? Entrance, string? Why) Spawn(Map map, Vector2 at, float direction, string typeName, bool add = true)
    {
        if (world.Clusters is not { } store) return (null, "no client data");
        DragonAreaData data;
        try { data = store.DragonAreas; }
        catch (Exception e) when (e is InvalidDataException or IOException) { return (null, $"dragonarea.xml not read: {e.Message}"); }
        if (data.Entrance(typeName) is not var (type, index)) return (null, $"no entrance type {typeName} ({string.Join(", ", data.EntranceTypes.Select(t => t.Name))})");
        if (add && map.Grid is null) return (null, $"{map.Cluster} is not loaded");
        var clusterName = map.Template?.Name
            ?? (world.Clusters?.WorldIfLoaded?.Find(map.Cluster) is { } info ? ClusterName.Parse(info.File) : null);
        if (clusterName is null || EntranceTile(clusterName, type) is not { } tile)
            return (null, $"{map.Cluster}: no dragon area entrance portal tile for this cluster biome");
        var spawn = new DragonAreaEntranceSpawn
        {
            Key = new SpawnKey(map.Cluster, "dragonentrance", map.CustomSpawns++), Tile = tile, Position = at, Direction = direction,
            Component = new System.Xml.Linq.XElement("dragonareaentrance"),
        };
        var now = world.Clock.Now;
        var entrance = new DragonAreaEntrance(world.ObjectIds.Next(), spawn, type, index)
        {
            State = DragonAreaEntranceState.Open,
            StateEnd = world.GameNow + TimeSpan.FromSeconds(type.LifeSeconds).Ticks,
            CloseAt = now + TimeSpan.FromSeconds(type.LifeSeconds),
            RemoveAt = now + TimeSpan.FromSeconds(type.LifeSeconds + type.DespawnSeconds),
        };
        if (add) map.AddObject(entrance);
        _entrances.Add(entrance);
        Log.Info("world", $"{entrance} on {map.Cluster} at ({at.X:0.#}, {at.Y:0.#}): open for {type.LifeSeconds:0} s");
        return (entrance, null);
    }

    /// <summary>
    /// The concrete client tile for an entrance type: DRAGON_AREA_ENTRANCE_SMALL/LARGE in dragonarea.xml is only a size
    /// marker. The placement uses the cluster biome and sub-biome, for example FOREST_RED_DRAGON_AREA_ENTRANCE_PORTAL.
    /// </summary>
    public static string? EntranceTile(Map map, DragonEntranceType type) =>
        map.Template is { } template ? EntranceTile(template.Name, type) : null;

    public static string? EntranceTile(ClusterName name, DragonEntranceType type)
    {
        var large = type.Tile.EndsWith("_LARGE", StringComparison.OrdinalIgnoreCase) ? "_LARGE" : "";
        if (string.Equals(name.Biome, "Roads", StringComparison.OrdinalIgnoreCase))
            return $"ROADS_DRAGON_AREA_ENTRANCE_PORTAL{large}";
        if (name.Biome is null or "Dragon" or "Hell" or "Crystal" || name.TemplateFolder == "NONE") return null;
        return $"{name.Biome.ToUpperInvariant()}_{name.TemplateFolder}_DRAGON_AREA_ENTRANCE_PORTAL{large}";
    }

    /// <summary>
    /// At the fill of a map (MapSpawner): a live instance's exits (695) and its mob level (randomdungeons.xml group of the mode, level of the map);
    /// an open-world map's entrances by DragonAreas:NaturalSpawn (<see cref="Natural"/>).
    /// </summary>
    public IEnumerable<WorldObject> Populate(Map map, ClusterTemplate template)
    {
        if (Find(map.Cluster) is { } instance)
        {
            var objects = new List<WorldObject>();
            if (instance.Mode.DifficultyGroup is { } g && world.Clusters?.DungeonsIfLoaded?.DifficultyGroups.GetValueOrDefault(g) is { } group)
                map.Difficulty = group.GetValueOrDefault(instance.Map.Level);
            foreach (var m in template.Critical.Where(m => m.Type == "dragonareareexit"))
            {
                var exit = new DragonAreaExit(world.ObjectIds.Next(), m, instance.Back.Cluster);
                objects.Add(exit);
                if (m.Attr("type") == "MainQuestLocked") instance.QuestExits.Add(exit);
            }
            objects.AddRange(SpawnTeleporters(instance, template));
            objects.AddRange(SpawnChests(instance, map, template));
            objects.AddRange(SpawnRunestones(map, template));
            Log.Info("world", $"{instance}: {objects.OfType<DragonAreaExit>().Count()} exit(s), "
                + $"{objects.OfType<DragonAreaTeleporterNode>().Count()} teleporter node(s) on {instance.TeleporterConnections.Count} connection(s), "
                + $"{objects.OfType<DragonAreaRunestone>().Count()} Spirit Essence statue(s), "
                + $"{objects.OfType<LootChest>().Count()} chest(s), {template.MobSpawnPoints.Count} mob spawn point(s)");
            return objects;
        }
        return DragonAreaIds.IsInstance(map.Cluster) ? [] : Natural(map, template);
    }

    /// <summary>
    /// The island-to-island teleporters of the generated layout. Every connection starts inactive; the key bearer's key
    /// opens one route at a time and can redirect it later.
    /// </summary>
    private IEnumerable<DragonAreaTeleporterNode> SpawnTeleporters(DragonAreaInstance instance, ClusterTemplate template)
    {
        foreach (var member in template.Critical.Where(m => m.Type == "teleporternode"))
        {
            var node = new DragonAreaTeleporterNode(world.ObjectIds.Next(), member);
            if (node.ConnectionId.Length == 0)
            {
                Log.Warn("world", $"{instance}: teleporter {member.Path} has no teleporterconnectionid, left out");
                continue;
            }
            instance.Teleporters.Add(node);
            if (instance.TeleporterConnections.TryAdd(node.ConnectionId, false))
                instance.TeleporterStateChangedAt[node.ConnectionId] = world.GameNow;
            yield return node;
        }
    }

    private IEnumerable<LootChest> SpawnChests(DragonAreaInstance instance, Map map, ClusterTemplate template)
    {
        if (!world.DungeonSettings.Chests || world.Clusters?.LootChestsIfLoaded is not { } data) yield break;
        foreach (var point in template.LootChests.Where(p => p.Behaviour is not null))
        {
            var bossReward = point.SpawnBehaviour.Contains("FIRE_DRAKE", StringComparison.OrdinalIgnoreCase);
            if (world.Dungeons.MakeChest(map, point, data, bossReward ? RandomDungeons.BossLocked : (byte)6,
                    lootTier: instance.Tier, lootFactor: map.Difficulty?.Loot ?? 1) is not { } chest) continue;
            if (bossReward) instance.RewardChests.Add(chest.Id);
            yield return chest;
        }
    }

    /// <summary>Places the Spirit Essence statues from the template and resource layout.</summary>
    private IEnumerable<DragonAreaRunestone> SpawnRunestones(Map map, ClusterTemplate template)
    {
        if (world.Clusters is not { } store) yield break;
        CagedObjectData.Definition? definition;
        try { definition = store.CagedObjects.FindDragonRunestone(); }
        catch (Exception e) when (e is InvalidDataException or IOException)
        {
            Combat.LogOnce("dragon-runestone:data", $"cagedobjects.bin cannot be read: no Dragon Area runestones ({e.Message})");
            yield break;
        }
        if (definition is null)
        {
            Combat.LogOnce("dragon-runestone:data", $"cagedobjects.bin has no {CagedObjectData.RunestoneName}");
            yield break;
        }
        foreach (var spawn in template.DragonRunestones)
            yield return new DragonAreaRunestone(world.ObjectIds.Next(), spawn, definition, 1);
    }

    /// <summary>
    /// Adds the encounter's prerequisites after the map's ordinary spawn points: four young drakes on the DRAKE_ISLAND slots and a
    /// key-bearing island NPC away from the central fire-drake island. The fire drake itself is spawned only after all four young
    /// drakes die. Called by <see cref="MapSpawner"/> before the map takes its objects.
    /// </summary>
    public void EnsureBoss(Map map, ClusterTemplate template, List<WorldObject> objects)
    {
        if (Find(map.Cluster) is not { BossDefeated: false } instance) return;
        var point = template.LootChests.FirstOrDefault(p => p.SpawnBehaviour.Contains("FIRE_DRAKE", StringComparison.OrdinalIgnoreCase));
        instance.BossSpawn = point is null ? Transfers.DefaultSpawn(template) : point.Position + new Vector2(0, 8);

        // The ordinary RANDOM pools may contain a fire drake. Keep the authored encounter gate authoritative.
        foreach (var stray in objects.OfType<Mob>().Where(m => m.Template.Name == instance.Mode.BossMob).ToList())
        {
            objects.Remove(stray);
            SpawnManager.Despawn(stray, world, respawn: false);
        }

        var islands = instance.Build.Layout.Templates.Where(t => t.Template == "M_DR_Drake_01").Take(4).ToList();
        var drakeType = world.Clusters?.Mobs.Find($"T{instance.Tier}_MOB_DA_KEEPER_NEUTRAL_DRAKE_VETERAN_MINIBOSS")
            ?? world.Clusters?.Mobs.Find($"T{instance.Tier}_MOB_DA_KEEPER_NEUTRAL_DRAKE_MINIBOSS")
            ?? world.Clusters?.Mobs.Find($"T{instance.Tier}_MOB_DA_KEEPER_NEUTRAL_DRAKE_ELITE_MINIBOSS");
        var drakeMissions = template.LocalQuestMissions.Where(m => m.QuestId == "DRAGON_AREA_PRIMARY_QUEST_ISLAND").ToList();
        var usedMissions = new HashSet<LocalQuestMissionSpawn>();
        var neutralDrakes = objects.OfType<Mob>()
            .Where(m => m.Template.Name.Contains("NEUTRAL_DRAKE", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var usedDrakes = new HashSet<long>();
        foreach (var island in islands)
        {
            // M_DR_Drake_01 already authors the island's young drake. Adopt that mob instead of adding a second one.
            var drake = neutralDrakes
                .Where(m => !usedDrakes.Contains(m.Id))
                .MinBy(m => Vector2.Distance(m.Position, island.Position));
            if (drake is null || Vector2.Distance(drake.Position, island.Position) > 30)
            {
                if (drakeType is null) continue;
                drake = MobAt(map, template, drakeType, island.Position, "dragon-young");
                objects.Add(drake);
            }
            usedDrakes.Add(drake.Id);
            SpawnManager.LevelBuff(map, drake, world);
            instance.YoungDrakes.Add(drake.Id);
            var mission = drakeMissions.Where(m => !usedMissions.Contains(m)).MinBy(m => Vector2.Distance(m.Position, island.Position));
            if (mission is not null && Vector2.Distance(mission.Position, island.Position) <= 10 && mission.Quest is { } quest)
            {
                usedMissions.Add(mission);
                instance.QuestObjectives.Add(new DragonQuestObjective(world.ObjectIds.Next(), quest.Index, mission.Position, drake.Id));
            }
            Log.Info("world", $"{instance}: young drake {drake.Template.Name} at ({drake.Position.X:0.##}, {drake.Position.Y:0.##})");
        }
        foreach (var extra in neutralDrakes.Where(m => !usedDrakes.Contains(m.Id)))
            objects.Remove(extra);
        if (instance.YoungDrakes.Count == 0)
            Log.Warn("world", $"{instance}: no young drake template/island found; the fire drake would otherwise be unreachable");

        // The client layout pairs each outer-island chest with a local-quest reward spawn location. That location is the key
        // pedestal. The island's key-bearing Keeper, or its camp boss when the generated camp omitted one, owns the key.
        var keyChests = objects.OfType<LootChest>().Where(c => !instance.RewardChests.Contains(c.Id)).ToList();
        var pedestalPositions = new List<Vector2>();
        foreach (var at in template.LocalQuestRewardSpawns.Select(p => p.Position).Concat(template.DragonKeyPedestals.Select(p => p.Position)))
            if (Vector2.Distance(at, instance.BossSpawn) > 100 && pedestalPositions.All(p => Vector2.Distance(p, at) > 1)) pedestalPositions.Add(at);
        var pedestalChests = pedestalPositions
            .Select(p => (Position: p, Chest: keyChests.MinBy(c => Vector2.Distance(c.Position, p))))
            .Where(x => x.Chest is not null && Vector2.Distance(x.Position, x.Chest.Position) <= 15)
            .ToList();
        foreach (var pair in pedestalChests) instance.KeyPedestals.Add(pair.Position);

        var guardians = objects.OfType<Mob>()
            .Where(m => Vector2.Distance(m.Position, instance.BossSpawn) > 100)
            .Where(m => !m.Template.Name.Contains("NEUTRAL_DRAKE", StringComparison.OrdinalIgnoreCase))
            .Where(m => m.Template.Name.Contains("KEY", StringComparison.OrdinalIgnoreCase)
                || m.Template.Name.Contains("BOSS", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var assigned = new HashSet<long>();
        foreach (var pair in pedestalChests)
        {
            var guardian = guardians.Where(m => !assigned.Contains(m.Id)).MinBy(m => Vector2.Distance(m.Position, pair.Position));
            if (guardian is not null && Vector2.Distance(guardian.Position, pair.Position) <= 40)
            {
                assigned.Add(guardian.Id);
                instance.KeyPedestalByMob[guardian.Id] = pair.Position;
            }
        }

        if (instance.KeyPedestals.Count == 0)
        {
            var fallbackChest = keyChests.Where(c => Vector2.Distance(c.Position, instance.BossSpawn) > 100).MinBy(c => Vector2.Distance(c.Position, islands.LastOrDefault()?.Position ?? Transfers.DefaultSpawn(template)));
            if (fallbackChest is not null)
            {
                var (px, pz) = TileMath.Rotate(2, 0, fallbackChest.Direction);
                instance.KeyPedestals.Add(fallbackChest.Position + new Vector2((float)px, (float)pz));
            }
        }

        if (world.Clusters?.Mobs.Find($"T{instance.Tier}_MOB_RD_KEEPER_FANATIC_DRAGON_SHAMAN_KEY_VETERAN_CHAMPION") is { } keyTemplate)
        {
            foreach (var at in instance.KeyPedestals.Where(p => instance.KeyPedestalByMob.Values.All(x => Vector2.Distance(x, p) > 1)))
            {
                var chest = keyChests.MinBy(c => Vector2.Distance(c.Position, at));
                var away = chest is null || Vector2.Distance(chest.Position, at) < 0.1f ? new Vector2(10, 0) : Vector2.Normalize(at - chest.Position) * 10;
                var guardian = MobAt(map, template, keyTemplate, at + away, "dragon-key");
                SpawnManager.LevelBuff(map, guardian, world);
                objects.Add(guardian);
                instance.KeyPedestalByMob[guardian.Id] = at;
                Log.Info("world", $"{instance}: key guardian {keyTemplate.Name} at ({guardian.Position.X:0.##}, {guardian.Position.Y:0.##}) for pedestal ({at.X:0.##}, {at.Y:0.##})");
            }
        }

        if (instance.KeyPedestalByMob.Count > 0)
        {
            instance.KeyBearerId = instance.KeyPedestalByMob.Keys.First();
            instance.KeyPedestal = instance.KeyPedestalByMob.Values.First();
        }
    }

    private Mob? SpawnBoss(Map map, DragonAreaInstance instance)
    {
        if (instance.BossSpawned || world.Clusters?.Mobs.Find(instance.Mode.BossMob) is not { } boss) return null;
        var mob = SpawnManager.SpawnAt(map, boss, instance.BossSpawn, 180, world, behavior: "GUARD");
        SpawnManager.LevelBuff(map, mob, world);
        instance.BossId = mob.Id;
        instance.BossSpawned = true;
        Log.Info("world", $"{instance}: all young drakes are dead; fire drake {boss.Name} spawned at "
            + $"({instance.BossSpawn.X:0.##}, {instance.BossSpawn.Y:0.##})");
        return mob;
    }

    private Mob MobAt(Map map, ClusterTemplate template, MobTemplate type, Vector2 at, string slot)
    {
        var spawn = new MobSpawnPoint
        {
            Key = new SpawnKey(map.Cluster, slot, map.CustomSpawns++), Tile = "", Position = at, Direction = 180,
            Component = new System.Xml.Linq.XElement("mobspawnpoint", new System.Xml.Linq.XAttribute("mobname", type.Name)),
            Mob = type.Name, Template = type,
        };
        return new Mob(world.ObjectIds.Next(), spawn, type, Mob.FlaggingOf(type, "", template.Name), world.GameNow, world.Now) { World = world };
    }

    /// <summary>
    /// DragonAreas:NaturalSpawn: on an open-world map (Royal, Outlands) the DRAGONAREA_ENTRANCE events of treasuredistribution.xml for its continent,
    /// type and tier: each draws once at the fill (its activationchance, then an entrance type or &lt;None&gt; by weight) and puts the entrance on a free
    /// tracking spot (TreasureSpawnpointTracking prefab) at least minimumspawndistance (120 m) from the other entrances [infer: bzm.abw +0x98]; with
    /// DragonAreas:RedrawMinutes n the event draws again n minutes after its entrance is gone or it drew nothing.
    /// </summary>
    private List<WorldObject> Natural(Map map, ClusterTemplate template)
    {
        var made = new List<WorldObject>();
        if (!world.Config.DragonAreaNaturalSpawn || world.Clusters is not { } store || store.TreasuresIfLoaded is not { } treasures || store.DragonAreasIfLoaded is null) return made;
        if (ClusterNameInfo.Parse(template.Info.File) is not { Type: 0 } cni || cni.Continent is not (1 or 2)
            || !ClusterNameInfo.ContinentNames.TryGetValue(cni.Continent, out var continent)) return made;
        var spots = template.Resources?.Placements.Where(p => p.Name == ClusterTemplate.TrackingPrefab).Select(p => (p.Position, p.NodeDirection)).ToList() ?? [];
        if (spots.Count == 0) return made;
        var events = treasures.DragonEntranceEventsFor(continent, template.Info.Type, template.Name.Tier ?? cni.Tier);
        foreach (var ev in events)
            for (var i = 0; i < Math.Max(1, ev.Slots); i++)
                if (Draw(map, ev, spots, add: false) is { } e) made.Add(e);
        if (events.Count > 0)
            Log.Info("world", $"map {map.Cluster}: {spots.Count} tracking spot(s), {events.Count} dragon area entrance event(s); {made.Count} entrance(s) now");
        return made;
    }

    private DragonAreaEntrance? Draw(Map map, DragonEntranceEvent ev, IReadOnlyList<(Vector2 Position, float Direction)> spots, bool add)
    {
        var rng = Rng; // the system's own: the map's draws (mobs, treasures) stay as without dragon areas
        DragonAreaEntrance? placed = null;
        if (rng.NextDouble() < ev.Chance)
        {
            var options = ev.Entries.Select(e => ((string?)e.Type, e.Weight)).ToList();
            if (ev.NoneWeight > 0) options.Add((null, ev.NoneWeight));
            var min = 120f;
            if (options.Count > 0 && DungeonGenerator.Pick(rng, options) is { } type
                && spots.Where(s => _entrances.Where(x => x.Map == map || x.Map is null).All(x => Vector2.Distance(x.Position, s.Position) >= min)).ToList() is { Count: > 0 } free)
            {
                var spot = free[rng.Next(free.Count)];
                placed = Spawn(map, spot.Position, spot.Direction, type, add).Entrance;
                if (placed is not null) placed.Origin = (ev, spots);
            }
        }
        if (placed is null) Redraw(map, ev, spots);
        return placed;
    }

    /// <summary>DragonAreas:RedrawMinutes n: the event draws again n minutes later (0: never, neverreschedule).</summary>
    private void Redraw(Map map, DragonEntranceEvent ev, IReadOnlyList<(Vector2, float)> spots)
    {
        if (world.Config.DragonAreaRedrawMinutes <= 0) return;
        map.Timers.At(world.Now + TimeSpan.FromMinutes(world.Config.DragonAreaRedrawMinutes), () =>
        {
            if (!map.Unloaded && map.Grid is not null) Draw(map, ev, spots, add: true);
        });
    }

    // ---- the use and the entry (SPEC §3) ----

    /// <summary>
    /// UseDragonAreaEntrance 549 with key 2 false, its checks passed: the player channels (699 {Active, Channeling, the entrance, now, the end}),
    /// then waits to enter (<see cref="Update"/>: 699 WaitingToEnter, which opens the client's DragonAreaMatchmakingGui: cvo.f5(am6) 0x1809D0490).
    /// </summary>
    public void Use(Player p, DragonAreaEntrance entrance)
    {
        var now = world.GameNow;
        var u = new Using(entrance) { Start = now, End = now + TimeSpan.FromSeconds(UseChannelSeconds).Ticks, Due = world.Now + TimeSpan.FromSeconds(UseChannelSeconds) };
        _using[p] = u;
        Tell699(p, u, UpdateActive);
        Log.Info("world", $"'{p.Character.Name}' uses {entrance}: channelling {UseChannelSeconds:0.#} s");
    }

    /// <summary>549 with key 2 true (the window's Abort, cvo.ah6 0), a move away, the entrance gone: 699 {Canceled, Invalid}. False when none ran.</summary>
    public bool Cancel(Player p, string why)
    {
        if (!_using.Remove(p, out var u)) return false;
        u.State = StateInvalid;
        Tell699(p, u, UpdateCanceled);
        TellBinding700(p, u.Entrance, false, []);
        Log.Info("world", $"'{p.Character.Name}' stops using {u.Entrance} ({why})");
        return true;
    }

    private static void Tell699(Player p, Using u, byte update) => p.SendAround(new UsingDragonAreaEntranceStateUpdateEvent
    {
        ddn = p.Id, b3t = update, b3u = u.State, b3v = u.Entrance.Id, b3w = u.Start, b3x = u.End,
    });

    /// <summary>
    /// 700 for the matchmaking window: the bound team (the character itself when solo). Without it the client's
    /// DragonAreaEntranceJoinModule has no binding and shows the minimum-team-size cross even for a one-player mode.
    /// </summary>
    private static void TellBinding700(Player p, DragonAreaEntrance entrance, bool bound, IReadOnlyList<Guid> members) =>
        p.Session.Send(new DragonAreaEntranceBindingStateUpdateEvent { ddn = entrance.Id, edf = bound, edg = [.. members] });

    /// <summary>The mode of entrance type <paramref name="type"/> for a team of <paramref name="size"/> (minteamsize ≤ size ≤ maxteamsize) [infer: 549 names no mode].</summary>
    public static DragonAreaMode? ModeFor(DragonAreaData data, DragonEntranceType type, int size) =>
        type.Modes.Select(m => data.Modes.GetValueOrDefault(m)).OfType<DragonAreaMode>().FirstOrDefault(m => m.MinTeam <= size && size <= m.MaxTeam);

    /// <summary>
    /// EnterDragonAreaEntrance 550 by <paramref name="p"/>, waiting at <paramref name="entrance"/>: the team (the player and the members of its party
    /// waiting at the same entrance, up to the largest mode), the mode of its size, then the build; the push follows in <see cref="Update"/>.
    /// Returns why not, or null.
    /// </summary>
    public string? Enter(Player p, DragonAreaEntrance entrance)
    {
        if (!world.Config.DragonAreasEnabled) return "dragon areas are disabled here (DragonAreas:Enabled)";
        if (world.Clusters is not { } store || store.DragonAreasIfLoaded is not { } data) return "dragonarea.xml is not read";
        if (_using.GetValueOrDefault(p) is not { State: StateWaiting } u || u.Entrance != entrance) return "not waiting at this entrance";
        if (_pending.Any(x => x.Team.Contains(p))) return "already entering";
        var party = world.Parties.Of(p.Character.Id);
        var team = new List<Player> { p };
        if (party is not null)
            team.AddRange(_using.Where(kv => kv.Key != p && kv.Value.Entrance == entrance && kv.Value.State == StateWaiting && kv.Key.Map == p.Map
                && world.Parties.Of(kv.Key.Character.Id) == party && !_pending.Any(x => x.Team.Contains(kv.Key))).Select(kv => kv.Key));
        if (ModeFor(data, entrance.Type, team.Count) is not { } mode)
            return $"no mode of {entrance.Type.Name} for a team of {team.Count} ({string.Join(", ", entrance.Type.Modes)})";
        if (DragonAreaGenerator.PickMap(data, mode, Rng) is not { } map) return $"mode {mode.Name}: map set {mode.MapSet} has no map";
        var faction = DragonAreaGenerator.PickFaction(data, Rng);
        var seed = Rng.Next();
        var guid = Guid.NewGuid();
        var task = Task.Run(() =>
        {
            var layout = DragonAreaGenerator.Build(store, data, mode, map, faction, DragonAreaIds.InstanceId(guid), new Random(seed));
            var template = store.FromLayout(layout);
            if (template.Problems.Count > 0) Log.Warn("data", $"dragon area {layout.Id}: {template.Problems[0]}");
            return new DragonAreaBuild(guid, mode, map, faction, layout, layout.Write(), template);
        });
        _builds.Add(task);
        var cluster = entrance.Map?.Cluster ?? p.Map!.Cluster;
        var back = new Arrival(cluster, entrance.Position + new Vector2(0, -BackOffset), 0);
        _pending.Add(new PendingEntry(task, team, entrance, back, world.Now));
        Log.Info("world", $"'{p.Character.Name}' enters {entrance} with {team.Count} player(s): {mode.Name}, map {map.Id}; building");
        return null;
    }

    /// <summary>The build is in: registered, the team sent in (699 Succeeded, the way back kept, the push).</summary>
    private void Finish(PendingEntry entry)
    {
        var build = entry.Build.Result;
        var now = world.Clock.Now;
        var instance = new DragonAreaInstance(build)
        {
            Back = entry.Back, Created = now,
            CloseAt = now + TimeSpan.FromSeconds(build.Map.CloseSeconds), ShutdownAt = now + TimeSpan.FromSeconds(Math.Max(60, build.Map.ShutdownSeconds)),
            MainQuestStateAt = world.GameNow,
        };
        _instances[instance.Id] = instance;
        Log.Info("world", string.Create(CultureInfo.InvariantCulture,
            $"{instance}: {build.Layout.Templates.Count} templates, {build.Bytes.Length} layout bytes, T{instance.Tier} {build.Faction}; shuts down in {(instance.ShutdownAt - now).TotalMinutes:0} min; {build.Template.Summary()}"));
        foreach (var p in entry.Team)
        {
            if (p.Session.Player != p || p.Map is null || p.Session.Status != Network.SessionStatus.InWorld) continue;
            if (_using.Remove(p, out var u))
            {
                u.State = StateWaiting;
                Tell699(p, u, UpdateSucceeded);
                TellBinding700(p, u.Entrance, false, []);
            }
            p.Character.DungeonReturn = new DungeonReturn(instance.Back.Cluster, instance.Back.Position.X, instance.Back.Position.Y, instance.Back.Direction);
            Send(p, instance);
        }
    }

    /// <summary>
    /// Where the team arrives (no DragonAreaPlayerSpawnpoint marker stands in DRAGON_001): at one of its exits, the same for the whole team [infer: each
    /// exit has a spawnpos]; without exits the template's default spawn.
    /// </summary>
    public Arrival ArrivalFor(DragonAreaInstance instance)
    {
        if (instance.Arrival is { } a) return a;
        var exits = instance.Template.Critical.Where(m => m.Type == "dragonareareexit" && m.Attr("type") != "MainQuestLocked").ToList();
        var at = exits.Count == 0 ? new Arrival(instance.Id, Transfers.DefaultSpawn(instance.Template), 0) : MistsBorderExit.ArrivalOf(exits[Rng.Next(exits.Count)], instance.Id);
        instance.Arrival = at;
        return at;
    }

    /// <summary><paramref name="p"/> goes into <paramref name="instance"/>: counted inside until its Join, the map made and filled, the push {0 id, 3 a88, 4 the clustertype, 5 the tier}.</summary>
    public void Send(Player p, DragonAreaInstance instance)
    {
        var at = ArrivalFor(instance);
        instance.Arriving[p.Character.Id] = world.Clock.Now + TimeSpan.FromSeconds(world.DungeonSettings.ArrivalGraceSeconds);
        instance.Entered.Add(p.Character.Id);
        instance.EmptySince = null;
        world.LoadTemplate(world.Maps.Get(instance.Id));
        Log.Info("world", string.Create(CultureInfo.InvariantCulture, $"'{p.Character.Name}' goes into {instance} at ({at.Position.X:0.##}, {at.Position.Y:0.##}); way back {instance.Back.Cluster}"));
        p.Session.Teleport(at, $"dragonarea:{instance.Id}", type: instance.Mode.ClusterType, layout: instance.Bytes, tier: instance.Tier);
    }

    // ---- the exits ----

    /// <summary>ExitEnterStart 237 on a dragon area exit: Active, in its square, up; the channel of Dungeons:ExitChannelSeconds [infer: the client's own bar]. Why not, or null.</summary>
    public string? StartExit(Player p, DragonAreaExit exit)
    {
        if (exit.State != DragonAreaExitState.Active) return "the exit is inactive";
        if (p.Combat.Down is { } down) return $"knocked down ({down.Kind})";
        var at = p.PositionAt(DateTime.UtcNow);
        if (!Transfers.InSquare(exit.Position, Vector2.Max(exit.Size, new Vector2(world.DungeonSettings.MinSquare)), at, world.Config.Transfer.PositionTolerance)) return "not at the exit";
        var now = world.GameNow;
        var length = TimeSpan.FromSeconds(world.DungeonSettings.ExitChannelSeconds);
        _exiting[p] = (exit, world.Now + length, at);
        p.SendToObservers(new ExitEnterStartEvent { ddn = p.Id, b5w = now, b5x = now + length.Ticks, b5y = exit.Id });
        return null;
    }

    /// <summary>ExitEnterCancel 238, a move, a knockdown: 254. False when none ran.</summary>
    public bool CancelExit(Player p, string why)
    {
        if (!_exiting.Remove(p)) return false;
        p.SendAround(new ExitEnterCancelEvent { ddn = p.Id });
        Log.Info("world", $"'{p.Character.Name}' dragon area exit cancelled ({why})");
        return true;
    }

    /// <summary>The way back of <paramref name="p"/> (its <see cref="Character.DungeonReturn"/>, else the instance's), cleared.</summary>
    public Arrival Out(Player p, DragonAreaInstance? instance)
    {
        var back = p.Character.DungeonReturn is { Cluster.Length: > 0 } b && !DragonAreaIds.IsInstance(b.Cluster) ? new Arrival(b.Cluster, new Vector2(b.X, b.Y), b.Direction)
            : instance?.Back ?? new Arrival(world.Config.Mists.FallbackCluster, Vector2.Zero, 0);
        p.Character.DungeonReturn = null;
        return back;
    }

    /// <summary>
    /// A character whose saved cluster is an instance that is gone (closed, or a restart): its way back, saved. False when its cluster is no dragon
    /// area instance that is gone.
    /// </summary>
    public bool ReturnIfClosed(Character c)
    {
        if (!DragonAreaIds.IsInstance(c.Cluster) || Find(c.Cluster) is not null) return false;
        var to = c.DungeonReturn is { Cluster.Length: > 0 } b && !DragonAreaIds.IsInstance(b.Cluster) ? b : new DungeonReturn(world.Config.Mists.FallbackCluster, -40, -4, 0);
        (c.Cluster, c.PositionX, c.PositionY, c.Direction) = (to.Cluster, to.X, to.Y, to.Direction);
        c.PendingTransfer = null;
        c.DungeonReturn = null;
        world.Saves.SaveNow(c);
        Log.Info("world", $"'{c.Name}' was in a dragon area that is gone: back in {to.Cluster}");
        return true;
    }

    /// <summary>The instance closes (its shutdown, empty, a GM): everyone inside out to the way back (a dead one respawns); the map goes.</summary>
    public void Close(DragonAreaInstance instance, string why)
    {
        if (instance.Closed) return;
        instance.Closed = true;
        if (world.Maps.Find(instance.Id) is { } map)
        {
            foreach (var id in _keyMapMarkers.Where(kv => kv.Value.Map == map).Select(kv => kv.Key).ToList())
                _keyMapMarkers.Remove(id);
            foreach (var p in map.Players.Values.ToList())
            {
                _teleporterSync.Remove(p);
                _keyPedestalActions.Remove(p);
                _keySimpleCounters.Remove(p);
                _teleporterGroups.Remove(p);
                _runestoneActions.Remove(p);
                _teleporterUses.Remove(p);
                _teleporterCells.Remove(p);
                if (p.Session.Status != Network.SessionStatus.InWorld || p.Session.Player != p)
                {
                    world.Maps.Remove(p, world.Clock.Now);
                    continue;
                }
                _exiting.Remove(p);
                if (p.Combat.Down is { Kind: not KnockdownKind.Dead }) Death.Abandoned(p);
                if (p.Combat.Down is { Kind: KnockdownKind.Dead } && Death.Respawn(p, "dragon area closed")) continue;
                var to = Out(p, instance);
                Expeditions.Tell(p, $"The Ancient Lands close; you are back in {to.Cluster}.");
                p.Session.Teleport(to, $"dragonarea:{instance.Id}:closed");
            }
            world.Maps.Unload(map, force: true);
        }
        _instances.Remove(instance.Id);
        Log.Info("world", $"{instance} closed ({why})");
    }

    // ---- the timers ----

    /// <summary>
    /// Every tick: the entrances' life cycle (an Open one past its lifetime closes, 694 again [infer]; a closed one past its despawntime goes, its users
    /// cancelled, its event redrawn by DragonAreas:RedrawMinutes), the use channels (→ WaitingToEnter; a user gone, away or knocked down cancelled), the
    /// finished builds (the team sent in), the exit channels, then each instance's alert, shutdown and empty close.
    /// </summary>
    public void Update()
    {
        var now = world.Clock.Now;
        UpdateKeyPedestalActions(now);
        UpdateRunestones(now);
        SyncTeleporterGroups();
        foreach (var (p, use) in _teleporterUses.ToList())
        {
            if (p.Session.Player != p || p.Map != use.Map || Find(use.Map.Cluster) is not { } instance
                || !instance.TeleporterConnections.GetValueOrDefault(use.Node.ConnectionId))
            {
                _teleporterUses.Remove(p);
                RemoveTeleporterUsageBuff(p);
                continue;
            }
            if (p.Combat.Down is not null || Vector2.Distance(p.PositionAt(DateTime.UtcNow), use.From) > 2)
            {
                CancelTeleporterUse(p, use.Counter);
                continue;
            }
            if (now >= use.Due) FinishTeleporterUse(p, use);
        }
        foreach (var (p, due) in _teleporterSync.ToList())
        {
            if (p.Session.Player != p || p.Map is not { } map || Find(map.Cluster) is not { } instance)
            {
                _teleporterSync.Remove(p);
                continue;
            }
            if (now < due.Peek()) continue;
            TellTeleporterConnections(p, instance);
            due.Dequeue();
            if (due.Count == 0) _teleporterSync.Remove(p);
        }
        foreach (var e in _entrances.ToList())
        {
            if (e.Map is not { } map || map.Unloaded) { _entrances.Remove(e); continue; }
            if (now >= e.RemoveAt)
            {
                map.RemoveObject(e);
                _entrances.Remove(e);
                if (e.Origin is var (ev, spots)) Redraw(map, ev, spots);
                continue;
            }
            if (e.State == DragonAreaEntranceState.Open && now >= e.CloseAt)
            {
                e.State = DragonAreaEntranceState.Closed;
                e.StateEnd = world.GameNow + (e.RemoveAt - now).Ticks;
                map.SendToObservers(e, e.Event());
            }
        }
        foreach (var (p, u) in _using.ToList())
        {
            if (p.Session.Player != p || p.Map is null || p.Map != u.Entrance.Map) { _using.Remove(p); continue; }
            if (!_entrances.Contains(u.Entrance) || u.Entrance.State != DragonAreaEntranceState.Open) Cancel(p, "the entrance closed");
            else if (p.Combat.Down is not null) Cancel(p, "knocked down");
            else if (u.State == StateChanneling && now >= u.Due)
            {
                u.State = StateWaiting;
                u.Start = world.GameNow;
                u.End = u.Entrance.StateEnd;
                Tell699(p, u, UpdateActive);
                TellBinding700(p, u.Entrance, true, [p.Character.Id]);
            }
        }
        foreach (var entry in _pending.Where(x => x.Build.IsCompleted).ToList())
        {
            _pending.Remove(entry);
            if (entry.Build.IsCompletedSuccessfully) Finish(entry);
            else
            {
                Log.Warn("world", $"dragon area not built: {entry.Build.Exception?.InnerException?.Message}");
                foreach (var p in entry.Team)
                {
                    Cancel(p, "the instance could not be built");
                    Expeditions.Tell(p, "The Ancient Lands could not be built; try again.");
                }
            }
        }
        _builds.RemoveAll(t => t.IsCompleted);
        foreach (var (p, (exit, due, from)) in _exiting.ToList())
        {
            if (p.Map is null || p.Map != exit.Map || p.Session.Player != p) _exiting.Remove(p);
            else if (p.Combat.Down is not null) CancelExit(p, "knocked down");
            else if (Vector2.Distance(p.PositionAt(DateTime.UtcNow), from) > world.DungeonSettings.ExitCancelDistance) CancelExit(p, "moved");
            else if (world.Now >= due)
            {
                _exiting.Remove(p);
                p.SendAround(new ExitEnterFinishedEvent { ddn = p.Id, b5v = exit.Id });
                var instance = Find(exit.Map?.Cluster);
                var to = Out(p, instance);
                Log.Info("world", $"'{p.Character.Name}' leaves {instance?.ToString() ?? exit.Map?.Cluster} by {exit} to {to.Cluster}");
                p.Session.Teleport(to, $"dragonarea:exit:{exit.Id}");
            }
        }
        var alert = TimeSpan.FromSeconds(world.Clusters?.DragonAreasIfLoaded?.ShutdownAlertSeconds ?? 60);
        foreach (var instance in _instances.Values.ToList())
        {
            var map = world.Maps.Find(instance.Id);
            if (now >= instance.ShutdownAt)
            {
                Close(instance, "shutdown");
                continue;
            }
            if (!instance.WarnedAlert && now >= instance.ShutdownAt - alert)
            {
                instance.WarnedAlert = true;
                foreach (var p in map?.Players.Values ?? Enumerable.Empty<Player>())
                    Expeditions.Tell(p, string.Create(CultureInfo.InvariantCulture, $"The Ancient Lands close in {(instance.ShutdownAt - now).TotalSeconds:0} seconds."));
            }
            foreach (var late in instance.Arriving.Where(a => now >= a.Value).Select(a => a.Key).ToList()) instance.Arriving.Remove(late);
            if ((map?.Players.Count ?? 0) > 0 || instance.Arriving.Count > 0) instance.EmptySince = null;
            else instance.EmptySince ??= now;
            if (instance.EmptySince is { } since && now - since >= TimeSpan.FromSeconds(EmptySeconds)) Close(instance, $"empty for {EmptySeconds:0} s");
        }
    }

    /// <summary>After JoinFinished in an instance: counted inside.</summary>
    public void Joined(Player p)
    {
        StandingAwards.Joined(p);
        if (p.Map is not { } map || Find(map.Cluster) is not { } instance) return;
        instance.Arriving.Remove(p.Character.Id);
        instance.Entered.Add(p.Character.Id);
        instance.EmptySince = null;
        var energyRules = world.Clusters?.DragonAreasIfLoaded?.Energy ?? DragonEnergyRules.None;
        RefreshEnergyStack(p, instance.Energy.GetValueOrDefault(p.Character.Id), energyRules);
        var objective = instance.BossDefeated
            ? "The fire drake is dead; its chest and the main exits are open."
            : instance.YoungDrakes.Count > 0
                ? $"Defeat the island's {instance.YoungDrakes.Count} young drakes to summon the fire drake."
                : $"The fire drake {instance.Mode.BossMob} guards the central reward.";
        var carrierAlive = instance.KeyPedestalByMob.Keys.Any(id =>
            map.Objects.TryGetValue(id, out var o) && o is Mob { Dead: false, Removed: false });
        var key = world.Carriables.Of(p)?.Type.Name == IslandKey
            ? "island key carried"
            : carrierAlive
                ? "island key guardians are alive on the outer islands"
                : "no island key carried";
        Expeditions.Tell(p, string.Create(CultureInfo.InvariantCulture,
            $"Ancient Lands ({instance.Mode.Name}, T{instance.Tier}): closes in {Math.Max(0d, (instance.ShutdownAt - world.Clock.Now).TotalMinutes):0} minutes. Dragon energy {instance.Energy.GetValueOrDefault(p.Character.Id) / 10000.0:0.##}, {key}. {objective}"));
        p.Session.Send(new DragonAreaPlayerJoinedInfoEvent
        {
            edj = (byte)instance.MainQuestState,
            edk = instance.MainQuestStateAt,
            edl = instance.PrimaryQuestTarget,
            edm = instance.PrimaryQuestProgress,
            edn = world.GameNow,
            edo = world.GameNow + (instance.ShutdownAt - world.Clock.Now).Ticks,
            edp = instance.Energy.GetValueOrDefault(p.Character.Id),
        });
        TellLocalQuests(p, instance);
        // The scene's connection objects can arrive after Join. Repeat the table as they become available; the client
        // updates existing entries in place, so this does not rebuild the visible island labels.
        _teleporterSync[p] = new Queue<TimeSpan>(new[]
        {
            world.Now + TimeSpan.FromSeconds(3),
            world.Now + TimeSpan.FromSeconds(12),
            world.Now + TimeSpan.FromSeconds(30),
        });
    }

    private void SetMainQuest(DragonAreaInstance instance, DragonAreaMainQuestState state, int progress)
    {
        instance.MainQuestState = state;
        instance.PrimaryQuestProgress = progress;
        instance.MainQuestStateAt = world.GameNow;
    }

    private void TellMainQuest(Map map, DragonAreaInstance instance)
    {
        var update = new DragonAreaMainQuestStateUpdateEvent
        {
            edj = (byte)instance.MainQuestState,
            edk = instance.MainQuestStateAt,
            edl = instance.PrimaryQuestTarget,
            edm = instance.PrimaryQuestProgress,
        };
        foreach (var p in map.Players.Values) p.Session.Send(update);
    }

    private void TellLocalQuests(Player p, DragonAreaInstance instance)
    {
        var objectives = instance.QuestObjectives;
        if (objectives.Count == 0) return;
        p.Session.Send(new LocalQuestInfosEvent
        {
            d8p = [.. objectives.Select(o => o.Id)],
            d8q = [.. objectives.Select(o => o.QuestIndex)],
            d8r = [.. objectives.Select(_ => "")],
            d8s = [.. objectives.Select(o => new[] { o.Finished })],
            d8t = [.. objectives.Select(o => o.Finished ? (byte)3 : (byte)1)],
            d8u = [.. objectives.Select(o => o.Finished ? 1f : 0f)],
            d8v = [.. objectives.Select(_ => "{\"RelevantMobCountForKillPercentageInArea\":1}")],
            d8w = [.. objectives.Select(_ => false)],
            d8x = [.. objectives.Select(o => o.Position)],
            d8y = [.. objectives.Select(_ => (byte)0)],
            d8z = [.. objectives.Select(_ => 5f)],
            d80 = [.. objectives.Select(_ => "")],
        });
    }

    /// <summary>
    /// The 679 table for the routes incident to the island the player is on. The client resolves every id against a scene
    /// TeleporterNodeConnection object; sending the whole instance table creates errors for unloaded islands and exposes
    /// every route marker while a key is carried.
    /// </summary>
    private void TellTeleporterConnections(Player p, DragonAreaInstance instance)
    {
        if (p.Map is not { } map) return;
        var group = CurrentTeleporterGroup(p, map, instance);
        if (group is null) return;
        var ids = instance.Teleporters
            .Where(n => n.Map == map && n.GroupId == group)
            .Select(n => n.ConnectionId)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToArray();
        if (ids.Length == 0) return;
        p.Session.Send(new TeleporterConnectionsFullStateUpdateEvent
        {
            eed = ids,
            eee = [.. ids.Select(id => (byte)(instance.TeleporterConnections[id] ? 0 : 1))],
            eef = [.. ids.Select(id => instance.TeleporterStateChangedAt.GetValueOrDefault(id, world.GameNow))],
        });
    }

    /// <summary>
    /// UseFunction 68/69/70 inside an Ancient Lands instance. The request names no object, so the nearest node's
    /// keyinteractionpos decides the endpoint. 68 travels to the other endpoint of the same connection; 69 activates an
    /// inactive connection with one carried teleporter key; 70 deactivates it.
    /// </summary>
    public bool FunctionUsed(Player p, int function)
    {
        if (function is not (68 or 69 or 70) || p.Map is not { } map || Find(map.Cluster) is not { } instance) return false;
        var node = instance.Teleporters
            .Where(n => n.Map == map)
            .MinBy(n => Vector2.Distance(n.KeyInteractionPosition, p.PositionAt(DateTime.UtcNow)));
        if (node is null || Vector2.Distance(node.KeyInteractionPosition, p.PositionAt(DateTime.UtcNow)) > 12)
        {
            Expeditions.Tell(p, "Move closer to the dragon teleporter.");
            return true;
        }
        if (!instance.TeleporterConnections.TryGetValue(node.ConnectionId, out var active))
        {
            Expeditions.Tell(p, "This dragon teleporter has no valid connection.");
            return true;
        }
        if (function == 68)
        {
            if (!active)
            {
                Expeditions.Tell(p, "This dragon teleporter is inactive.");
                return true;
            }
            var destination = instance.Teleporters
                .Where(n => n != node && n.ConnectionId == node.ConnectionId)
                .MinBy(n => Vector2.Distance(n.SpawnPosition, node.SpawnPosition));
            if (destination is null)
            {
                Expeditions.Tell(p, "This dragon teleporter has no paired destination.");
                return true;
            }
            p.Session.Relocate(destination.SpawnPosition, destination.Direction);
            Expeditions.Tell(p, $"Dragon teleporter: {node.GroupId} -> {destination.GroupId}.");
            Log.Info("world", $"'{p.Character.Name}' uses dragon teleporter {node.ConnectionId}: {node.GroupId} -> {destination.GroupId}");
            return true;
        }
        if (function == 69)
        {
            if (active)
            {
                Expeditions.Tell(p, "This dragon teleporter connection is already active.");
                return true;
            }
            var carried = world.Carriables.Of(p);
            if (carried?.Type.Name != IslandKey)
            {
                Expeditions.Tell(p, "You need the island key carried from the Spirit Weaver to activate this dragon teleporter.");
                return true;
            }
            world.Carriables.Release(p);
            SetTeleporterConnection(p, instance, node.ConnectionId, true, node.Id, carried.Type, carried.Rarity);
            Expeditions.Tell(p, "Dragon teleporter activated with the island key.");
            Log.Info("world", $"'{p.Character.Name}' activates dragon teleporter {node.ConnectionId} with {IslandKey}");
            return true;
        }

        SetTeleporterConnection(p, instance, node.ConnectionId, false);
        Expeditions.Tell(p, "Dragon teleporter connection deactivated.");
        Log.Info("world", $"'{p.Character.Name}' deactivates dragon teleporter {node.ConnectionId}");
        return true;
    }

    /// <summary>
    /// DeliverCarriableObjectStart for a teleporter node's key pedestal. False means the id is not a node of the current
    /// Ancient Lands instance; true means it is and the delivery either started (<paramref name="why"/> null) or was refused.
    /// </summary>
    public bool TryStartKeyDelivery(Player p, long nodeId, out string? why)
    {
        why = null;
        if (p.Map is not { } map || Find(map.Cluster) is not { } instance
            || instance.Teleporters.FirstOrDefault(n => n.Id == nodeId) is not { } node)
            return false;
        if (p.Combat.Down is { } down) { why = $"knocked down ({down.Kind})"; return true; }
        if (world.Carriables.Of(p) is not { } carried) { why = "carries nothing"; return true; }
        if (carried.Type.Name != IslandKey)
        {
            why = $"the dragon pedestal takes no {carried.Type.Name}";
            return true;
        }
        if (_keyPedestalActions.TryGetValue(p, out var running))
        {
            // The native interaction can send the same start operation twice while its predicted action state settles.
            // A second success response must not restart or cancel the channel already running.
            if (running.Delivery && running.Node.Id == node.Id) return true;
            why = "another pickup or delivery is under way";
            return true;
        }
        if (world.Smugglers.Busy(p) || world.Abyss.Busy(p) || world.Carriables.PickingUp(p))
        {
            why = "another pickup or delivery is under way";
            return true;
        }
        if (!instance.TeleporterConnections.TryGetValue(node.ConnectionId, out var active))
        {
            why = "this dragon teleporter has no valid connection";
            return true;
        }
        if (active)
        {
            why = "this dragon teleporter connection is already active";
            return true;
        }
        var at = p.PositionAt(DateTime.UtcNow);
        var distance = Vector2.Distance(at, node.KeyInteractionPosition);
        if (distance > 12)
        {
            why = string.Create(CultureInfo.InvariantCulture, $"{distance:0.#} m from the key pedestal");
            return true;
        }
        Mounts.BeforeAction(p, "places a dragon island key");
        var seconds = Math.Max(0.1, carried.Type.DeliverSeconds);
        var duration = TimeSpan.FromSeconds(seconds);
        var start = world.GameNow;
        var action = new KeyPedestalAction(map, node, true, carried.Type.Index, carried.Rarity,
            p.PositionAt(DateTime.UtcNow), start, start + SpellCasts.Seconds(seconds), duration,
            world.Now + KeySimpleStartDelay, NextKeySimpleCounter(p))
        {
            Started = true, Due = world.Now + duration,
        };
        _keyPedestalActions[p] = action;
        SendKeyPedestalStart(p, action);
        return true;
    }

    private void UpdateKeyPedestalActions(TimeSpan now)
    {
        foreach (var (p, action) in _keyPedestalActions.ToList())
        {
            if (p.Session.Player != p || p.Map != action.Map || action.Node.Map != action.Map
                || !action.Map.Objects.ContainsKey(action.Node.Id) || p.Combat.Down is not null
                || Vector2.Distance(p.PositionAt(DateTime.UtcNow), action.From) > KeyActionMoveTolerance)
            {
                CancelKeyPedestalAction(p, action,
                    p.Map != action.Map ? "left the map"
                    : Vector2.Distance(p.PositionAt(DateTime.UtcNow), action.From) > KeyActionMoveTolerance ? "moved"
                    : "knocked down or the pedestal went away");
                continue;
            }
            if (!action.SimpleStarted && now >= action.SimpleStartAt)
            {
                action.SimpleStarted = true;
                SendKeySimpleStart(p, action);
            }
            if (now >= action.Due)
            {
                if (action.Delivery) FinishKeyDelivery(p, action);
                else FinishKeyRetrieval(p, action);
            }
        }
    }

    private void SendKeyPedestalStart(Player p, KeyPedestalAction action)
    {
        if (action.Delivery)
        {
            p.SendAround(new DeliverCarriableObjectStartEvent
            {
                ddn = p.Id, b2v = action.Start, b2w = action.End, b2x = action.Node.Id,
                b2y = action.TypeId, b2z = action.Rarity, Extra = new() { [4] = action.TypeId },
            });
            action.Map.SendToObservers(action.Node,
                new ReceiveCarriableObjectStartEvent { ddn = action.Node.Id, dsx = action.Rarity, dsy = action.TypeId });
            Log.Info("world", $"'{p.Character.Name}' starts dragon key placement on {action.Node.GroupId} "
                + $"({action.Duration.TotalSeconds:0.##} s)");
        }
        else
        {
            p.SendAround(new RetrieveCarriableObjectStartEvent
            {
                ddn = p.Id, dwj = action.Start, dwk = action.End, dwl = action.Node.Id,
                dwm = action.TypeId, dwn = action.Rarity,
            });
            action.Map.SendToObservers(action.Node, new LosingCarriableObjectStartEvent
            {
                ddn = action.Node.Id,
                cod = action.Rarity,
                coe = action.TypeId,
            });
            Log.Info("world", $"'{p.Character.Name}' starts dragon key retrieval from {action.Node.GroupId} "
                + $"({action.Duration.TotalSeconds:0.##} s)");
        }
    }

    private void SendKeySimpleStart(Player p, KeyPedestalAction action)
    {
        p.SendAround(new DoSimpleActionStartEvent
        {
            ddn = p.Id, b3o = action.Start, b3p = action.End, b3q = 12, b3r = action.SimpleCounter, b3s = action.Node.Id,
            Extra = new() { [4] = action.SimpleCounter },
        });
    }

    private void CancelKeyPedestalAction(Player p, KeyPedestalAction action, string why)
    {
        if (!_keyPedestalActions.Remove(p)) return;
        if (action.Delivery)
        {
            p.SendAround(new DeliverCarriableObjectCancelEvent
            {
                ddn = p.Id,
                b2q = world.Carriables.Of(p)?.Type.Index ?? 0,
            });
        }
        else
        {
            action.Map.SendToObservers(action.Node, new LosingCarriableObjectFinishedEvent
            {
                ddn = action.Node.Id,
                cn9 = false,
                coa = action.Rarity,
                cob = action.TypeId,
                coc = false,
            });
            action.Map.SendToObservers(action.Node,
                new RetrieveCarriableObjectCancelEvent { ddn = p.Id, dwe = action.TypeId });
        }
        if (action.SimpleStarted)
            p.SendAround(new DoSimpleActionCancelEvent
            {
                ddn = p.Id, b3j = action.SimpleCounter, Extra = new() { [1] = action.SimpleCounter },
            });
        Log.Info("world", $"'{p.Character.Name}' dragon key {(action.Delivery ? "delivery" : "retrieval")} cancelled: {why}");
    }

    /// <summary>DoSimpleActionCancel for the progress bar mirrored beside the native key pedestal channel.</summary>
    public bool CancelKeySimpleAction(Player p, byte counter)
    {
        if (!_keyPedestalActions.TryGetValue(p, out var action) || action.SimpleCounter != counter) return false;
        CancelKeyPedestalAction(p, action, "cancelled by the client");
        return true;
    }

    private byte NextKeySimpleCounter(Player p)
    {
        var next = (byte)(_keySimpleCounters.GetValueOrDefault(p) + 1);
        if (next == 0) next = 1;
        _keySimpleCounters[p] = next;
        return next;
    }

    /// <summary>DeliverCarriableObjectCancel (305) for a dragon pedestal, else false.</summary>
    public bool CancelKeyDelivery(Player p, string why)
    {
        if (!_keyPedestalActions.TryGetValue(p, out var action) || !action.Delivery) return false;
        CancelKeyPedestalAction(p, action, why);
        return true;
    }

    /// <summary>Clear the client's locally predicted placement gesture after the server refuses it.</summary>
    public void RefuseKeyDelivery(Player p)
    {
        p.SendAround(new DeliverCarriableObjectCancelEvent
        {
            ddn = p.Id,
            b2q = world.Carriables.Of(p)?.Type.Index ?? 0,
        });
    }

    /// <summary>
    /// RetrieveCarriableObjectStart (543) from an active teleporter pedestal. False means the id is not a node of the
    /// current instance; true means it is and the retrieval either started (<paramref name="why"/> null) or was refused.
    /// </summary>
    public bool TryStartKeyRetrieval(Player p, long nodeId, out string? why)
    {
        why = null;
        if (p.Map is not { } map || Find(map.Cluster) is not { } instance
            || instance.Teleporters.FirstOrDefault(n => n.Id == nodeId) is not { } node)
            return false;
        if (p.Combat.Down is { } down) { why = $"knocked down ({down.Kind})"; return true; }
        if (world.Carriables.Of(p) is { } carried) { why = $"carries {carried.Type.Name} already"; return true; }
        if (_keyPedestalActions.TryGetValue(p, out var running))
        {
            if (!running.Delivery && running.Node.Id == node.Id) return true;
            why = "another pickup or delivery is under way";
            return true;
        }
        if (world.Smugglers.Busy(p) || world.Abyss.Busy(p) || world.Carriables.PickingUp(p))
        {
            why = "another pickup or delivery is under way";
            return true;
        }
        if (!instance.TeleporterConnections.TryGetValue(node.ConnectionId, out var active) || !active)
        {
            why = "this dragon teleporter connection is inactive";
            return true;
        }
        if (world.GameNow - instance.TeleporterStateChangedAt.GetValueOrDefault(node.ConnectionId, 0)
            < TimeSpan.FromSeconds(KeyRetrievalInputLockSeconds).Ticks)
        {
            why = "the key was just inserted";
            return true;
        }
        if (node.KeyTypeId <= 0 || KeyType(node.KeyTypeId) is not { } key)
        {
            why = "the island key is held by the other pedestal of this connection";
            return true;
        }
        var at = p.PositionAt(DateTime.UtcNow);
        var distance = Vector2.Distance(at, node.KeyInteractionPosition);
        if (distance > 12)
        {
            why = string.Create(CultureInfo.InvariantCulture, $"{distance:0.#} m from the key pedestal");
            return true;
        }
        Mounts.BeforeAction(p, "retrieves a dragon island key");
        var seconds = Math.Max(0.1, key.DeliverSeconds);
        var duration = TimeSpan.FromSeconds(seconds);
        var start = world.GameNow;
        var action = new KeyPedestalAction(map, node, false, node.KeyTypeId, node.KeyRarity,
            p.PositionAt(DateTime.UtcNow), start, start + SpellCasts.Seconds(seconds), duration,
            world.Now + KeySimpleStartDelay, NextKeySimpleCounter(p))
        {
            Started = true, Due = world.Now + duration,
        };
        _keyPedestalActions[p] = action;
        SendKeyPedestalStart(p, action);
        return true;
    }

    /// <summary>RetrieveCarriableObjectCancel (544) for a dragon pedestal, else false.</summary>
    public bool CancelKeyRetrieval(Player p, string why)
    {
        if (!_keyPedestalActions.TryGetValue(p, out var action) || action.Delivery) return false;
        CancelKeyPedestalAction(p, action, why);
        return true;
    }

    /// <summary>Clear the client's locally predicted retrieval gesture after the server refuses it.</summary>
    public void RefuseKeyRetrieval(Player p) =>
        p.SendAround(new RetrieveCarriableObjectCancelEvent { ddn = p.Id, dwe = 0 });

    private void FinishKeyRetrieval(Player p, KeyPedestalAction retrieval)
    {
        _keyPedestalActions.Remove(p);
        if (p.Map != retrieval.Map || retrieval.Node.Map != retrieval.Map || !retrieval.Map.Objects.ContainsKey(retrieval.Node.Id)
            || world.Carriables.Of(p) is not null
            || Find(retrieval.Map.Cluster) is not { } instance
            || !instance.TeleporterConnections.GetValueOrDefault(retrieval.Node.ConnectionId)
            || retrieval.Node.KeyTypeId != retrieval.TypeId
            || KeyType(retrieval.TypeId) is not { } key
            || Vector2.Distance(p.PositionAt(DateTime.UtcNow), retrieval.From) > KeyActionMoveTolerance)
        {
            retrieval.Map.SendToObservers(retrieval.Node,
                new RetrieveCarriableObjectCancelEvent { ddn = p.Id, dwe = retrieval.TypeId });
            Log.Info("world", $"'{p.Character.Name}' dragon key retrieval dropped: its key, node or instance moved");
            return;
        }
        if (!world.Carriables.Take(p, key, retrieval.Rarity))
        {
            retrieval.Map.SendToObservers(retrieval.Node,
                new RetrieveCarriableObjectCancelEvent { ddn = p.Id, dwe = retrieval.TypeId });
            return;
        }
        SetTeleporterConnection(p, instance, retrieval.Node.ConnectionId, false);
        retrieval.Map.SendToObservers(retrieval.Node, new LosingCarriableObjectFinishedEvent
        {
            ddn = retrieval.Node.Id,
            cn9 = true,
            coa = retrieval.Rarity,
            cob = retrieval.TypeId,
            coc = false,
        });
        retrieval.Map.SendToObservers(retrieval.Node,
            new RetrieveCarriableObjectFinishedEvent { ddn = p.Id, dwf = key.Index, dwg = retrieval.Rarity });
        p.SendAround(new DoSimpleActionFinishedEvent
        {
            ddn = p.Id, b3k = retrieval.SimpleCounter, b3l = 12, b3m = retrieval.Node.Id, b3n = false,
            Extra = new() { [1] = retrieval.SimpleCounter },
        });
        Expeditions.Tell(p, "Dragon teleporter deactivated; the island key is back in your hands.");
        Log.Info("world", $"'{p.Character.Name}' retrieves {IslandKey} from dragon teleporter "
            + $"{retrieval.Node.GroupId} ({retrieval.Node.ConnectionId})");
    }

    private CarriableType? KeyType(int typeId) => world.Smugglers.Data?.Carriables.FirstOrDefault(t => t.Index == typeId);

    private void FinishKeyDelivery(Player p, KeyPedestalAction delivery)
    {
        _keyPedestalActions.Remove(p);
        if (p.Map != delivery.Map || delivery.Node.Map != delivery.Map || !delivery.Map.Objects.ContainsKey(delivery.Node.Id)
            || world.Carriables.Of(p)?.Type.Name != IslandKey
            || Find(delivery.Map.Cluster) is not { } instance
            || Vector2.Distance(p.PositionAt(DateTime.UtcNow), delivery.From) > KeyActionMoveTolerance)
        {
            p.SendAround(new DeliverCarriableObjectCancelEvent { ddn = p.Id, b2q = world.Carriables.Of(p)?.Type.Index ?? 0 });
            Log.Info("world", $"'{p.Character.Name}' dragon key delivery dropped: its key, node or instance moved");
            return;
        }
        if (world.Carriables.Release(p) is not { } carried)
        {
            p.SendAround(new DeliverCarriableObjectCancelEvent { ddn = p.Id });
            return;
        }
        SetTeleporterConnection(p, instance, delivery.Node.ConnectionId, true, delivery.Node.Id, carried.Type, carried.Rarity);
        p.SendAround(new DeliverCarriableObjectFinishedEvent
        {
            ddn = p.Id, b2r = carried.Type.Index, b2s = carried.Rarity, Extra = new() { [1] = carried.Type.Index },
        });
        p.SendAround(new DoSimpleActionFinishedEvent
        {
            ddn = p.Id, b3k = delivery.SimpleCounter, b3l = 12, b3m = delivery.Node.Id, b3n = false,
            Extra = new() { [1] = delivery.SimpleCounter },
        });
        delivery.Map.SendToObservers(delivery.Node,
            new ReceiveCarriableObjectFinishedEvent { ddn = delivery.Node.Id, dst = true, dsu = carried.Rarity, dsv = carried.Type.Index });
        Expeditions.Tell(p, "Dragon teleporter activated with the island key.");
        Log.Info("world", $"'{p.Character.Name}' places {IslandKey} on dragon teleporter {delivery.Node.GroupId} ({delivery.Node.ConnectionId})");
    }

    /// <summary>
    /// DoSimpleActionStart action 13 on a Spirit Essence statue: a closed statue in reach starts the data's
    /// cage-open channel. Guards are presented as the authored nearby camp, not as a hard protected-state lock.
    /// </summary>
    public DoSimpleActionStartResponse StartRunestone(Player p, DoSimpleActionStartRequest req)
    {
        var answer = new DoSimpleActionStartResponse { aq0 = req.jt, aq1 = req.ju, Extra = { [0] = req.jt } };
        if (p.Map is not { } map || !map.Objects.TryGetValue(req.jv, out var o) || o is not DragonAreaRunestone runestone)
        {
            answer.ReturnCode = 1;
            Expeditions.Tell(p, "This Spirit Essence statue is no longer here.");
            return answer;
        }
        if (runestone.State == 2)
        {
            answer.ReturnCode = 1;
            Expeditions.Tell(p, "This Spirit Essence statue is already depleted.");
            return answer;
        }
        if (runestone.Map is { } runestoneMap && RunestoneGuards(runestoneMap, runestone.Position).Count > 0)
        {
            SetRunestoneState(runestoneMap, runestone, 0);
            answer.ReturnCode = 1;
            Expeditions.Tell(p, "The Spirit Essence statue is protected by its Keeper guards.");
            return answer;
        }
        if (p.Combat.Down is not null || Vector2.Distance(p.PositionAt(DateTime.UtcNow), runestone.Position) > RunestoneReach)
        {
            answer.ReturnCode = 1;
            Expeditions.Tell(p, "Move closer to the Spirit Essence statue.");
            return answer;
        }
        if (_runestoneActions.TryGetValue(p, out var existing) && existing.Runestone == runestone)
        {
            answer.aq2 = world.GameNow + SpellCasts.Seconds((existing.Due - world.Now).TotalSeconds);
            return answer;
        }
        if (_runestoneActions.ContainsKey(p) || _runestoneActions.Values.Any(a => a.Runestone == runestone)
            || _keyPedestalActions.ContainsKey(p))
        {
            answer.ReturnCode = 1;
            Expeditions.Tell(p, "Another interaction is under way.");
            return answer;
        }

        var now = world.GameNow;
        var span = TimeSpan.FromSeconds(Math.Max(0.1, runestone.Definition.OpenDurationSeconds));
        var end = now + SpellCasts.Seconds(span.TotalSeconds);
        _runestoneActions[p] = new RunestoneActionState(map, runestone, req.jt, req.jw, world.Now + span);
        answer.aq2 = end;
        p.SendAround(new DoSimpleActionStartEvent
        {
            ddn = p.Id, b3o = now, b3p = end, b3q = RunestoneAction, b3r = req.jt, b3s = runestone.Id,
            Extra = new() { [4] = req.jt },
        });
        Log.Info("world", $"'{p.Character.Name}' absorbs Spirit Essence from {runestone} ({span.TotalSeconds:0.#} s)");
        return answer;
    }

    public bool CancelRunestone(Player p, byte counter)
    {
        if (!_runestoneActions.TryGetValue(p, out var action) || action.Counter != counter) return false;
        _runestoneActions.Remove(p);
        p.SendAround(new DoSimpleActionCancelEvent { ddn = p.Id, b3j = counter, Extra = new() { [1] = counter } });
        return true;
    }

    private void UpdateRunestones(TimeSpan now)
    {
        foreach (var (p, action) in _runestoneActions.ToList())
        {
            if (p.Session.Player != p || p.Map != action.Map || action.Runestone.Map != action.Map
                || !action.Map.Objects.ContainsKey(action.Runestone.Id))
            {
                _runestoneActions.Remove(p);
                continue;
            }
            if (p.Combat.Down is not null
                || Vector2.Distance(p.PositionAt(DateTime.UtcNow), action.Runestone.Position) > RunestoneReach + 2)
            {
                CancelRunestone(p, action.Counter);
                continue;
            }
            if (RunestoneGuards(action.Map, action.Runestone.Position).Count > 0)
            {
                SetRunestoneState(action.Map, action.Runestone, 0);
                CancelRunestone(p, action.Counter);
                continue;
            }
            if (now < action.Due) continue;
            _runestoneActions.Remove(p);
            SetRunestoneState(action.Map, action.Runestone, 2);
            p.SendAround(new DoSimpleActionFinishedEvent
            {
                ddn = p.Id, b3k = action.Counter, b3l = RunestoneAction, b3m = action.Runestone.Id, b3n = action.Flag,
                Extra = new() { [1] = action.Counter },
            });
            GainRunestone(p, action.Map, action.Runestone.Definition);
            Log.Info("world", $"'{p.Character.Name}' depleted {action.Runestone}");
        }
    }

    private static List<Mob> RunestoneGuards(Map map, Vector2 at) =>
        [.. map.Objects.Values.OfType<Mob>().Where(m => !m.Dead && !m.Removed
            && Vector2.Distance(m.Position, at) <= RunestoneGuardRadius)];

    private static void SetRunestoneState(Map map, DragonAreaRunestone runestone, byte state)
    {
        if (runestone.State == state) return;
        runestone.State = state;
        map.SendToObservers(runestone, runestone.BuildState());
    }

    private static void RefreshRunestoneGuards(Map map, Vector2 death)
    {
        foreach (var runestone in map.Objects.Values.OfType<DragonAreaRunestone>()
                     .Where(r => r.State != 2 && Vector2.Distance(r.Position, death) <= RunestoneGuardRadius * 2))
        {
            var guarded = RunestoneGuards(map, runestone.Position).Count > 0;
            SetRunestoneState(map, runestone, guarded ? (byte)0 : (byte)1);
        }
    }

    /// <summary>A Keeper or other nearby mob left the map; update only the Spirit Essence statues it guarded.</summary>
    public void MobRemoved(Map map, Mob mob)
    {
        if (Find(map.Cluster) is not null) RefreshRunestoneGuards(map, mob.Position);
    }

    /// <summary>DoSimpleActionStart action 12 (UseTeleporterNode): starts the teleporter's interaction channel and moves on its tick.</summary>
    public DoSimpleActionStartResponse SimpleActionStart(Player p, DoSimpleActionStartRequest req)
    {
        var answer = new DoSimpleActionStartResponse
        {
            aq0 = req.jt,
            aq1 = req.ju,
            Extra = { [0] = req.jt },
        };
        if (p.Map is not { } map || Find(map.Cluster) is not { } instance
            || instance.Teleporters.FirstOrDefault(n => n.Id == req.jv) is not { } node)
        {
            answer.ReturnCode = 1;
            Expeditions.Tell(p, "This dragon teleporter no longer exists.");
            return answer;
        }
        if (!instance.TeleporterConnections.GetValueOrDefault(node.ConnectionId))
        {
            answer.ReturnCode = 1;
            Expeditions.Tell(p, "This dragon teleporter is inactive.");
            return answer;
        }
        if (_teleporterUses.ContainsKey(p) || p.Combat.Down is not null)
        {
            answer.ReturnCode = 1;
            Expeditions.Tell(p, "Another action is under way.");
            return answer;
        }
        var from = p.PositionAt(DateTime.UtcNow);
        if (Vector2.Distance(from, node.KeyInteractionPosition) > 12)
        {
            answer.ReturnCode = 1;
            Expeditions.Tell(p, "Move closer to the dragon teleporter.");
            return answer;
        }
        var destination = instance.Teleporters
            .Where(n => n != node && n.ConnectionId == node.ConnectionId)
            .MinBy(n => Vector2.Distance(n.SpawnPosition, node.SpawnPosition));
        if (destination is null)
        {
            answer.ReturnCode = 1;
            Expeditions.Tell(p, "This dragon teleporter has no paired destination.");
            return answer;
        }

        var now = world.GameNow;
        var span = TimeSpan.FromSeconds(world.Clusters?.DragonAreasIfLoaded?.TeleporterUsageSeconds ?? 1.25);
        var end = now + SpellCasts.Seconds(span.TotalSeconds);
        _teleporterUses[p] = new TeleporterUse(map, node, destination, req.jt, req.ju, req.jw, from, world.Now + span);
        ApplyTeleporterUsageBuff(p, now);
        answer.aq2 = end;
        p.SendAround(new DoSimpleActionStartEvent
        {
            ddn = p.Id,
            b3o = now,
            b3p = end,
            b3q = req.ju,
            b3r = req.jt,
            b3s = node.Id,
            Extra = new() { [4] = req.jt },
        });
        Log.Info("world", $"'{p.Character.Name}' channels dragon teleporter {node.ConnectionId}: {node.GroupId} -> {destination.GroupId} "
            + $"({span.TotalSeconds:0.##} s)");
        return answer;
    }

    /// <summary>DoSimpleActionCancel for the teleporter channel, else false.</summary>
    public bool CancelTeleporterUse(Player p, byte counter)
    {
        if (!_teleporterUses.Remove(p, out var use) || use.Counter != counter) return false;
        RemoveTeleporterUsageBuff(p);
        p.SendAround(new DoSimpleActionCancelEvent { ddn = p.Id, b3j = counter, Extra = new() { [1] = counter } });
        Log.Info("world", $"'{p.Character.Name}' dragon teleporter channel cancelled");
        return true;
    }

    private void FinishTeleporterUse(Player p, TeleporterUse use)
    {
        _teleporterUses.Remove(p);
        RemoveTeleporterUsageBuff(p);
        p.Session.Relocate(use.Destination.SpawnPosition, use.Destination.Direction);
        p.SendAround(new DoSimpleActionFinishedEvent
        {
            ddn = p.Id,
            b3k = use.Counter,
            b3l = use.Action,
            b3m = use.Node.Id,
            b3n = use.Flag,
        });
        Expeditions.Tell(p, $"Dragon teleporter: {use.Node.GroupId} -> {use.Destination.GroupId}.");
        Log.Info("world", $"'{p.Character.Name}' uses dragon teleporter {use.Node.ConnectionId}: "
            + $"{use.Node.GroupId} -> {use.Destination.GroupId}");
    }

    private void ApplyTeleporterUsageBuff(Player p, long now)
    {
        if (world.Clusters?.DragonAreasIfLoaded?.TeleporterUsageBuff is not { Length: > 0 } name
            || world.Spells?.Template(name) is not { } spell) return;
        var planned = spell.Effects.Select((node, i) => (SubEffect?)new SubEffect(node, i) { Active = true }).ToArray();
        SpellEffects.Apply(world, p, spell, p.Id, 100, 100, now, planned);
        SpellEffects.Send(world, p);
        SpellEffects.Refresh(world, p);
    }

    private void RemoveTeleporterUsageBuff(Player p)
    {
        if (world.Clusters?.DragonAreasIfLoaded?.TeleporterUsageBuff is not { Length: > 0 } name
            || !SpellEffects.Remove(world, p, s => s.Spell.Name == name) || p.Map is null) return;
        SpellEffects.Send(world, p);
        SpellEffects.Refresh(world, p);
    }

    private void SetTeleporterConnection(Player p, DragonAreaInstance instance, string connection, bool active,
        long keyNodeId = 0, CarriableType? key = null, byte rarity = 0)
    {
        if (!instance.TeleporterConnections.ContainsKey(connection)) return;
        instance.TeleporterConnections[connection] = active;
        if (active && keyNodeId != 0 && key is not null) instance.TeleporterKeyNodeIds[connection] = keyNodeId;
        else instance.TeleporterKeyNodeIds.Remove(connection);
        var at = world.GameNow;
        instance.TeleporterStateChangedAt[connection] = at;
        var map = p.Map;
        foreach (var node in instance.Teleporters.Where(n => n.ConnectionId == connection))
        {
            node.State = active ? DragonAreaTeleporterState.Active : DragonAreaTeleporterState.Inactive;
            if (!active || key is null || node.Id != keyNodeId)
            {
                node.KeyTypeId = 0;
                node.KeyRarity = 0;
            }
            else
            {
                node.KeyTypeId = key.Index;
                node.KeyRarity = rarity;
            }
            if (map is not null)
                foreach (var viewer in map.Players.Values)
                    if (viewer.Visibility.Knows(node))
                        viewer.Session.Send(node.Changed());
        }
        var changed = new TeleporterConnectionStateChangedEvent
        {
            eeg = connection,
            eeh = active ? (byte)0 : (byte)1,
            eei = at,
        };
        if (map is not null)
            foreach (var viewer in map.Players.Values)
            {
                var viewerGroup = CurrentTeleporterGroup(viewer, map, instance);
                if (!instance.Teleporters.Any(n => n.Map == map
                                                   && n.GroupId == viewerGroup
                                                   && n.ConnectionId == connection)) continue;
                // Reassert only the scene-local route before the 680, so a late-loaded scene can create its marker.
                TellTeleporterConnections(viewer, instance);
                viewer.Session.Send(changed);
            }
        // 680 then updates the existing marker and raises the per-route change signal used by the line overlay.
    }

    /// <summary>
    /// Registers only the generated nodes of the island the player is on. Their labels already encode active/inactive
    /// state; route lines remain in the client's separate 679/680 connection dictionary.
    /// </summary>
    private void SyncTeleporterGroups()
    {
        foreach (var instance in _instances.Values.Where(i => !i.Closed).ToList())
        {
            if (world.Maps.Find(instance.Id) is not { Grid: { } grid } map) continue;
            foreach (var p in map.Players.Values.ToList())
            {
                var position = p.PositionAt(DateTime.UtcNow);
                var cell = grid.CellOf(position);
                if (_teleporterCells.TryGetValue(p, out var last) && last == cell) continue;
                _teleporterCells[p] = cell;

                var current = instance.Teleporters.Where(n => n.Map == map)
                    .MinBy(n => Vector2.Distance(n.KeyInteractionPosition, position))?.GroupId;
                var shown = current is null
                    ? Enumerable.Empty<DragonAreaTeleporterNode>()
                    : instance.Teleporters.Where(n => n.Map == map && n.GroupId == current);
                var shownSet = shown.ToHashSet();
                foreach (var node in instance.Teleporters.Where(n => n.Map == map && !shownSet.Contains(n)
                             && p.Visibility.Knows(n)).ToList())
                {
                    p.Session.Send(new LeaveEvent { ObjectId = node.Id });
                    p.Visibility.Forget(node);
                }
                foreach (var node in shown)
                    if (!p.Visibility.Knows(node))
                        p.Visibility.Show(node);
                if (current is not null && _teleporterGroups.GetValueOrDefault(p) != current)
                {
                    _teleporterGroups[p] = current;
                    TellTeleporterConnections(p, instance);
                }
            }
        }

        foreach (var p in _teleporterCells.Keys.ToList())
            if (p.Session.Player != p || p.Map is not { } map || Find(map.Cluster) is null)
            {
                _teleporterGroups.Remove(p);
                _teleporterCells.Remove(p);
            }
    }

    private static string? CurrentTeleporterGroup(Player player, Map map, DragonAreaInstance instance) =>
        instance.Teleporters.Where(n => n.Map == map)
            .MinBy(n => Vector2.Distance(n.KeyInteractionPosition, player.PositionAt(DateTime.UtcNow)))?.GroupId;

    /// <summary>
    /// A dragon mob died: count energy, advance the encounter gate, drop the island key from the Spirit Weaver, and open the
    /// reward chest plus main exits when the fire drake dies.
    /// </summary>
    private void AwardKillEnergy(DragonAreaInstance instance, Map map, Mob mob, IReadOnlyList<Player> players)
    {
        if (players.Count == 0) return;
        var rules = world.Clusters?.DragonAreasIfLoaded?.Energy ?? DragonEnergyRules.None;
        var payout = rules.Payout(mob.Template);
        if (payout is not null && (payout.Chance <= 0 || map.Random.NextDouble() > payout.Chance)) return;
        var amount = payout?.Amount ?? Math.Max(1, mob.Template.Tier);
        if (payout?.SplitWithParty == true) amount /= players.Count;
        var raw = Math.Max(0, (long)Math.Round(amount * Pricing.A7m, MidpointRounding.AwayFromZero));
        if (raw <= 0) return;
        foreach (var p in players) GainEnergy(p, instance, raw);
    }

    /// <summary>Adds a7m-raw Dragon energy, sends 697 and updates the Spirit Essence stack spell.</summary>
    public void GainEnergy(Player p, DragonAreaInstance instance, long raw)
    {
        if (raw <= 0 || p.Map is null || Find(p.Map.Cluster) != instance) return;
        var rules = world.Clusters?.DragonAreasIfLoaded?.Energy ?? DragonEnergyRules.None;
        var before = instance.Energy.GetValueOrDefault(p.Character.Id);
        var total = Math.Min((long)rules.MaxCharges * Pricing.A7m, checked(before + raw));
        var gained = total - before;
        if (gained <= 0) return;
        instance.Energy[p.Character.Id] = total;
        p.Session.Send(new UpdateDragonEnergyEvent { ddn = p.Id, d26 = gained, d27 = total });
        RefreshEnergyStack(p, total, rules);
    }

    private void RefreshEnergyStack(Player p, long total, DragonEnergyRules rules)
    {
        if (world.Spells?.Template(rules.StackSpell) is not { } spell) return;
        var charges = (byte)Math.Clamp(total / Pricing.A7m, 0, rules.MaxCharges);
        if (charges <= 0)
        {
            if (SpellEffects.Remove(world, p, active => active.Spell.Name == rules.StackSpell))
            {
                SpellEffects.Send(world, p);
                SpellEffects.Refresh(world, p);
            }
            return;
        }
        Pvp.ApplySpell(p, rules.StackSpell, world.GameNow, send: false);
        if (p.Effects.Find(spell.Id, p.Id) is { } active)
        {
            active.Stacks = charges;
            SpellEffects.Send(world, p);
            SpellEffects.Refresh(world, p);
        }
    }

    private void GainRunestone(Player p, Map map, CagedObjectData.Definition definition)
    {
        if (Find(map.Cluster) is { } instance && definition.RewardDragonEnergy > 0)
            GainEnergy(p, instance,
                Math.Max(0, (long)Math.Round(definition.RewardDragonEnergy * Pricing.A7m, MidpointRounding.AwayFromZero)));
        CagedObjectData.ChallengeObjective? objective;
        try { objective = world.Clusters?.CagedObjects.ObjectiveFor(definition, map.Template?.DangerType); }
        catch (Exception e) when (e is InvalidDataException or IOException)
        {
            Combat.LogOnce("dragon-runestone:objective", $"pvpchallenge.bin cannot be read: no runestone reward ({e.Message})");
            return;
        }
        if (objective is null) return;
        var fame = Rates.ScaleFame(Combat.Fame(objective.PveKillFame, 1, objective.MinDivisor).Gain,
            world.Rates.Fame * world.Rates.CombatFame);
        if (fame > 0) Destiny.Award(p, fame, Destiny.Kill(p, objective.PveKillFameTier));
        Conqueror.OnObjective(p, objective.Name);
        Log.Info("world", string.Create(CultureInfo.InvariantCulture,
            $"'{p.Character.Name}': {definition.Name} reward {objective.Name}, fame {fame / 10000.0:0.####}"));
    }

    public void Killed(Map map, Mob mob, Player killer, IReadOnlyList<Player> credited)
    {
        if (Find(map.Cluster) is not { } instance) return;
        RefreshRunestoneGuards(map, mob.Position);
        var players = credited.Where(p => p.Map == map && !p.IsBot).Distinct().ToList();
        if (players.Count == 0 && killer.Map == map) players.Add(killer);
        AwardKillEnergy(instance, map, mob, players);

        Vector2? keyAt = instance.KeyPedestalByMob.TryGetValue(mob.Id, out var mappedKeyAt) ? mappedKeyAt : null;
        if (keyAt is not null && instance.KeyDroppedGuardians.Add(mob.Id))
        {
            if (SpawnIslandKey(map, keyAt.Value) is { } keyDrop)
            {
                var keyUpdate = new DragonAreaTeleporterKeyUpdateEvent
                {
                    edq = keyDrop.Id,
                    edr = world.GameNow,
                    eds = keyAt.Value,
                    edt = 1,
                };
                foreach (var viewer in map.Players.Values) viewer.Session.Send(keyUpdate);
                _keyMapMarkers[keyDrop.Id] = (map, keyAt.Value);
                foreach (var p in map.Players.Values)
                    Expeditions.Tell(p, "The Spirit Weaver left a Dragon Area Island Key on the pedestal beside the chest.");
                Log.Info("world", $"{instance}: the island key appeared on the chest pedestal at ({keyAt.Value.X:0.##}, {keyAt.Value.Y:0.##})");
            }
            else Log.Warn("world", $"{instance}: carriable {IslandKey} is missing; the teleporters cannot be activated");
        }
        else if (keyAt is not null)
            Log.Info("world", $"{instance}: {mob.Template.Name} #{mob.Id} already produced its island key");

        if (instance.YoungDrakes.Remove(mob.Id))
        {
            var left = instance.YoungDrakes.Count;
            if (instance.QuestObjectives.FirstOrDefault(q => q.MobId == mob.Id) is { } objective)
            {
                objective.Finished = true;
                var progress = new LocalQuestProgressUpdateEvent { d81 = objective.Id, d83 = [true], d84 = 1 };
                foreach (var p in map.Players.Values) p.Session.Send(progress);
            }
            SetMainQuest(instance, left == 0 ? DragonAreaMainQuestState.BossSpawned : DragonAreaMainQuestState.Started,
                instance.PrimaryQuestTarget - left);
            if (left == 0) SpawnBoss(map, instance);
            TellMainQuest(map, instance);
            foreach (var p in map.Players.Values)
                Expeditions.Tell(p, left > 0 ? $"Young drake defeated; {left} remain." : "All young drakes are dead. The fire drake appears.");
            return;
        }

        if (mob.Id != instance.BossId) return;
        if (instance.BossDefeated) return;
        instance.BossDefeated = true;
        SetMainQuest(instance, DragonAreaMainQuestState.BossCleared, instance.PrimaryQuestTarget);
        TellMainQuest(map, instance);
        foreach (var chest in map.Objects.Values.OfType<LootChest>().Where(c => instance.RewardChests.Contains(c.Id)))
        {
            chest.SetState(6, world.GameNow);
            foreach (var viewer in map.ObserversOf(chest)) viewer.Session.Send(chest.Update(viewer));
        }
        foreach (var exit in instance.QuestExits.Where(e => e.Map == map))
        {
            exit.State = DragonAreaExitState.Active;
            map.SendToObservers(exit, new DragonAreaExitStatusUpdateEvent { edh = exit.Id, edi = (byte)exit.State });
        }
        foreach (var p in map.Players.Values)
            Expeditions.Tell(p, "The fire drake is dead: its reward chest and the main exits are open.");
        Log.Info("world", $"{instance}: boss {mob.Template.Name} killed; reward chests and main exits opened");
    }

    /// <summary>.dragon list: the live instances.</summary>
    public IEnumerable<string> Describe()
    {
        var now = world.Clock.Now;
        foreach (var i in _instances.Values)
            yield return string.Create(CultureInfo.InvariantCulture,
                $"  {i.Id} {i.Mode.Name} {i.Map.Id} T{i.Tier}: {world.Maps.Find(i.Id)?.Players.Count ?? 0} inside, {i.Entered.Count} entered, "
                + $"{(i.BossDefeated ? "boss dead" : i.BossSpawned ? "boss alive" : $"{i.YoungDrakes.Count} young drake(s)")}, "
                + $"key bearer {i.KeyBearerId}, energy {i.Energy.Values.DefaultIfEmpty().Sum() / 10000.0:0.##}, "
                + $"shuts down in {Math.Max(0, (i.ShutdownAt - now).TotalMinutes):0} min, back to {i.Back.Cluster}");
    }
}
