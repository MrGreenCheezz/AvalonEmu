using System.Globalization;
using System.Numerics;
using System.Xml.Linq;
using AlbionLocal.Photon;
using AlbionLocal.Server.Data;
using AlbionLocal.Server.Entities;
using AlbionLocal.Server.Protocol;

namespace AlbionLocal.Server.Systems;

/// <summary>
/// Day 7: the playable Abyssal Depths loop. Mobs whose mobs.xml category has a soul-drop chance leave a
/// HELL_DUNGEON_SOUL, cleared rooms expose a three-slot soul shrine, completed shrines create their reward chests,
/// the final floor schedules key carriables and a key vault, and a soul offered at the soul exit opens the escape.
/// </summary>
public sealed partial class AbyssalDepths
{
    private sealed class Day7Map(AbyssInstance instance)
    {
        public AbyssInstance Instance { get; } = instance;
        public List<AbyssSoulShrine> Shrines { get; } = [];
        public HashSet<LootChest> KeyChests { get; } = [];
        public HashSet<AbyssChestExit> ChestExits { get; } = [];
        public HashSet<SpawnKey> ReservedTreasureSpots { get; } = [];
    }

    private sealed record Day7Delivery(Map Map, WorldObject Target, TimeSpan Due);

    private readonly Dictionary<AbyssInstance, Day7Map> _day7 = [];
    private readonly Dictionary<Player, Day7Delivery> _day7Deliveries = [];

    /// <summary>Whether an Abyss soul/key delivery is under way.</summary>
    public bool Busy(Player p) => _day7Deliveries.ContainsKey(p);

    /// <summary>A Hell Dungeon soul on <paramref name="map"/> (GM and self-test).</summary>
    public CarriableDrop? SpawnSoul(Map map, Vector2 at)
    {
        if (world.Clusters?.HellDungeonsIfLoaded is not { } data || world.Smugglers.Data?.Carriable(data.SoulCarriable) is not { } soul) return null;
        return world.Carriables.Drop(map, soul, data.SoulCarriableRarity, at);
    }

    /// <summary>A Hell Dungeon key on <paramref name="map"/> (GM and self-test).</summary>
    public CarriableDrop? SpawnKey(Map map, Vector2 at) =>
        world.Smugglers.Data?.Carriable(SmugglerData.Key) is { } key ? world.Carriables.Drop(map, key, 0, at) : null;

    /// <summary>
    /// The Day 7 objects of a floor, after the exits and shrines: the mob-layer chests (boss chests locked, key vaults
    /// interactable) and the soul-shrine objects. Timers for treasures and final-floor keys start here.
    /// </summary>
    private List<WorldObject> Day7Objects(Map map, AbyssInstance instance, ClusterTemplate template)
    {
        var made = new List<WorldObject>();
        var state = new Day7Map(instance);
        _day7[instance] = state;
        LootChestData? chests;
        try { chests = world.Clusters?.LootChests; }
        catch (Exception e) when (e is InvalidDataException or IOException)
        {
            Combat.LogOnce("abyss-chests:data", $"lootchests.xml cannot be read ({e.Message}); no key, boss or soul chests");
            chests = null;
        }
        if (chests is not null)
        {
            foreach (var point in template.LootChests)
            {
                if (point.Behaviour is not { } behaviour) continue;
                var names = behaviour.Chests.Select(x => x.Chest).Where(chests.Chests.ContainsKey).ToList();
                var keyChest = names.Any(n => chests.Chests[n].RequiredCarriable == SmugglerData.Key);
                var bossChest = RandomDungeons.IsBossChest(point.SpawnBehaviour);
                var chest = world.Dungeons.MakeChest(map, point, chests, bossChest ? RandomDungeons.BossLocked : null);
                if (chest is null) continue;
                made.Add(chest);
                if (keyChest) state.KeyChests.Add(chest);
            }
        }
        var shrineSpots = template.MistsSpots.Where(s => s.Kind == "helldungeonsoulshrine").ToList();
        if (shrineSpots.Count == 0 && template.MistsSpots.FirstOrDefault(s => s.Kind.StartsWith("treasure:", StringComparison.Ordinal)) is { } source)
        {
            var component = new XElement("helldungeonsoulshrine",
                new XAttribute("type", "HELL_DUNGEON_SHRINE"),
                new XAttribute("rewardspawnpositions", "4.932526 -0.2493901;3.528599 -3.754239;3.91544 2.887619"),
                new XAttribute("rewardspawnrotations", "269.9141;314.6685;230.2624"));
            shrineSpots.Add(new MistsSpot
            {
                Key = source.Key, Tile = source.Tile, Position = source.Position, Height = source.Height, Direction = source.Direction,
                Component = component, Kind = "helldungeonsoulshrine",
            });
            state.ReservedTreasureSpots.Add(source.Key);
        }
        foreach (var spot in shrineSpots)
        {
            var shrine = new AbyssSoulShrine(world.ObjectIds.Next(), spot);
            state.Shrines.Add(shrine);
            made.Add(shrine);
        }
        ScheduleTreasures(map, instance, template);
        ScheduleKeys(map, instance, template);
        Log.Info("world", $"{instance}: Day 7 {state.Shrines.Count} soul shrine(s), {state.KeyChests.Count} key vault(s), "
            + $"{template.LootChests.Count} chest point(s)");
        return made;
    }

    private void ScheduleTreasures(Map map, AbyssInstance instance, ClusterTemplate template)
    {
        if (world.Clusters?.Treasures is not { } data) return;
        var matched = 0;
        foreach (var rule in instance.Mode.Treasures.Where(r => instance.Level >= r.MinDifficulty))
        {
            var draw = data.HellDungeonDrawFor(rule.Subtype, instance.Mode.ClusterType, instance.Tier);
            if (draw is null || draw.Entries.Count == 0) continue;
            var state = _day7.GetValueOrDefault(instance);
            var spots = template.MistsSpots.Where(s => s.Kind == "treasure:" + rule.Subtype
                && state?.ReservedTreasureSpots.Contains(s.Key) != true).ToList();
            foreach (var spot in spots.OrderBy(_ => map.Random.Next()).Take(Math.Min(rule.Rolls, draw.Slots)))
            {
                if (map.Random.NextDouble() >= rule.Chance) continue;
                var name = DungeonGenerator.Pick(map.Random, [.. draw.Entries.Select(e => (e.Name, e.Weight))]);
                if (data.Lootchests.GetValueOrDefault(name) is not { } definition) continue;
                var delay = rule.InitialBlockSeconds + Math.Max(0, rule.FinalBlockSeconds - rule.InitialBlockSeconds) * map.Random.NextDouble();
                var due = world.Now + TimeSpan.FromSeconds(delay / Math.Max(0.01, world.Rates.ChestRespawn));
                map.Timers.At(due, () =>
                {
                    if (map.Unloaded || Find(instance.Id) is null) return;
                    try
                    {
                        var chest = world.Dungeons.SpawnChest(map, definition.Spawnpoint, spot.Position, spot.Direction);
                        Log.Info("world", $"{instance}: {rule.Subtype} treasure {definition.Name} appeared at ({spot.Position.X:0.#}, {spot.Position.Y:0.#})");
                    }
                    catch (Exception e)
                    {
                        Combat.LogOnce("abyss-treasure:" + definition.Spawnpoint, $"abyss treasure {definition.Spawnpoint} cannot spawn: {e.Message}");
                    }
                });
                matched++;
            }
        }
        if (matched > 0) Log.Info("world", $"{instance}: {matched} treasure(s) scheduled");
    }

    private void ScheduleKeys(Map map, AbyssInstance instance, ClusterTemplate template)
    {
        if (instance.Level != 2 || world.Smugglers.Data?.Carriable(SmugglerData.Key) is not { } key) return;
        var anchors = template.MobSpawnPoints.Select(s => s.Position).Distinct().ToList();
        if (anchors.Count == 0) return;
        foreach (var entry in instance.Mode.KeySpawns.Where(k => k.Level == instance.Level))
        {
            map.Timers.At(world.Now + TimeSpan.FromSeconds(entry.DelaySeconds), () =>
            {
                if (map.Unloaded || Find(instance.Id) is null) return;
                for (var i = 0; i < entry.Amount; i++)
                {
                    var chosen = anchors.Where(a => map.Players.Values.All(p => Vector2.Distance(a, p.PositionAt(DateTime.UtcNow)) >= entry.MinimumDistance)).ToList();
                    if (chosen.Count == 0) chosen = anchors;
                    var at = chosen[map.Random.Next(chosen.Count)];
                    world.Carriables.Drop(map, key, 0, at);
                }
                Log.Info("world", $"{instance}: {entry.Amount} key(s) appeared after {entry.DelaySeconds:0} s");
            });
        }
    }

    /// <summary>
    /// DeliverCarriableObjectStart for the Day 7 targets. False means the id is not an Abyss target; true means it is
    /// and either started a channel (<paramref name="why"/> null) or was refused.
    /// </summary>
    public bool TryStartDelivery(Player p, long targetId, out string? why)
    {
        why = null;
        if (p.Map is not { } map || !map.Objects.TryGetValue(targetId, out var target)) return false;
        var carried = world.Carriables.Of(p);
        if (target is AbyssSoulShrine or AbyssExit { ExitKind: "helldungeosoulexit" } or AbyssResurrectionShrine or LootChest { Template.RequiredCarriable: not null })
        {
            if (p.Combat.Down is { } down) { why = $"knocked down ({down.Kind})"; return true; }
            if (carried is null) { why = "carries nothing"; return true; }
            if (_day7Deliveries.ContainsKey(p) || world.Smugglers.Busy(p) || world.Carriables.PickingUp(p))
            {
                why = "another pickup or delivery is under way";
                return true;
            }
            var valid = target switch
            {
                AbyssSoulShrine shrine => IsSoul(carried) && shrine.State == AbyssSoulShrineState.WaitingForSoul
                    && shrine.Used + _day7Deliveries.Values.Count(d => d.Target == shrine) < shrine.MaxSlots,
                AbyssExit exit => IsSoul(carried) && exit.State == 1,
                AbyssResurrectionShrine => IsSoul(carried) && DownedAlly(map, p) is not null,
                LootChest chest => IsKey(carried) && RequiresKey(chest)
                    && chest.DeliveredCarriables + _day7Deliveries.Values.Count(d => d.Target == chest) < chest.Template.RequiredCarriableAmount,
                _ => false,
            };
            if (!valid)
            {
                why = target switch
                {
                    AbyssSoulShrine s => s.State != AbyssSoulShrineState.WaitingForSoul ? $"the shrine is {s.State}" : "the shrine has no free soul slot",
                    AbyssExit => "the soul exit takes a Hell Dungeon soul",
                    AbyssResurrectionShrine => "the resurrection shrine needs a Hell Dungeon soul and a downed party member",
                    LootChest c => RequiresKey(c) ? "the key vault takes HELL_DUNGEON_KEY" : "not a key vault",
                    _ => "not a valid target",
                };
                return true;
            }
            var at = p.PositionAt(DateTime.UtcNow);
            var reach = 5 + SpellCasts.RangeTolerance + 1;
            if (Vector2.Distance(at, target.Position) > reach)
            {
                why = string.Create(CultureInfo.InvariantCulture, $"{Vector2.Distance(at, target.Position):0.#} m from the target");
                return true;
            }
            Mounts.BeforeAction(p, "delivers a Hell Dungeon carriable");
            var seconds = Math.Max(0.1, carried.Type.DeliverSeconds);
            var now = world.GameNow;
            _day7Deliveries[p] = new Day7Delivery(map, target, world.Now + TimeSpan.FromSeconds(seconds));
            p.SendAround(new DeliverCarriableObjectStartEvent
            {
                ddn = p.Id, b2v = now, b2w = now + SpellCasts.Seconds(seconds), b2x = targetId, b2y = carried.Type.Index, b2z = carried.Rarity,
                Extra = new() { [4] = carried.Type.Index },
            });
            map.SendToObservers(target, new ReceiveCarriableObjectStartEvent { ddn = target.Id, dsx = carried.Rarity, dsy = carried.Type.Index });
            return true;
        }
        return false;
    }

    public bool CancelDelivery(Player p, string why)
    {
        if (!_day7Deliveries.Remove(p, out var delivery)) return false;
        p.SendAround(new DeliverCarriableObjectCancelEvent { ddn = p.Id, b2q = world.Carriables.Of(p)?.Type.Index ?? 0 });
        Log.Info("world", $"'{p.Character.Name}' Hell Dungeon delivery cancelled: {why}");
        return true;
    }

    private void UpdateDay7(TimeSpan now)
    {
        foreach (var (p, delivery) in _day7Deliveries.ToList())
        {
            if (p.Map != delivery.Map || p.Combat.Down is not null)
            {
                CancelDelivery(p, p.Map != delivery.Map ? "left the map" : "knocked down");
                continue;
            }
            if (!delivery.Map.Objects.ContainsKey(delivery.Target.Id))
            {
                CancelDelivery(p, "the target is gone");
                continue;
            }
            if (now >= delivery.Due) FinishDelivery(p, delivery);
        }
        foreach (var state in _day7.Values)
        {
            if (world.Maps.Find(state.Instance.Id) is not { } map) continue;
            foreach (var shrine in state.Shrines.Where(s => s.State == AbyssSoulShrineState.Protected))
            {
                var guarded = map.Objects.Values.OfType<Mob>()
                    .Any(m => !m.Dead && !m.Removed && m.Template.Faction == "DEMON" && Vector2.Distance(m.Position, shrine.Position) <= 20);
                if (guarded) continue;
                shrine.State = AbyssSoulShrineState.WaitingForSoul;
                map.SendToObservers(shrine, shrine.BuildUpdate());
                Log.Info("world", $"{state.Instance}: {shrine} is ready for souls");
            }
        }
    }

    private void FinishDelivery(Player p, Day7Delivery delivery)
    {
        _day7Deliveries.Remove(p);
        if (world.Carriables.Of(p) is null || Vector2.Distance(p.PositionAt(DateTime.UtcNow), delivery.Target.Position) > 5 + SpellCasts.RangeTolerance + 2)
        {
            p.SendAround(new DeliverCarriableObjectCancelEvent { ddn = p.Id });
            return;
        }
        if (world.Carriables.Release(p) is not { } carried)
        {
            p.SendAround(new DeliverCarriableObjectCancelEvent { ddn = p.Id });
            return;
        }
        p.SendAround(new DeliverCarriableObjectFinishedEvent
        {
            ddn = p.Id, b2r = carried.Type.Index, b2s = carried.Rarity, Extra = new() { [1] = carried.Type.Index },
        });
        delivery.Map.SendToObservers(delivery.Target,
            new ReceiveCarriableObjectFinishedEvent { ddn = delivery.Target.Id, dst = true, dsu = carried.Rarity, dsv = carried.Type.Index });
        switch (delivery.Target)
        {
            case AbyssSoulShrine shrine:
                FinishShrine(p, delivery.Map, shrine);
                break;
            case AbyssExit exit:
                OpenSoulExit(delivery.Map, exit);
                break;
            case AbyssResurrectionShrine:
                if (DownedAlly(delivery.Map, p) is { } ally)
                {
                    Knockdown.GetUp(ally, 0.3);
                    Expeditions.Tell(ally, $"'{p.Character.Name}' offered a soul; you are revived at 30% health.");
                    Expeditions.Tell(p, $"You revived '{ally.Character.Name}' with the Hell Dungeon soul.");
                }
                break;
            case LootChest chest:
                FinishKeyDelivery(p, delivery.Map, chest);
                break;
        }
    }

    private void FinishShrine(Player p, Map map, AbyssSoulShrine shrine)
    {
        if (shrine.Offer(p.Character.Id, world.GameNow) < 0) return;
        map.SendToObservers(shrine, shrine.BuildUpdate());
        Expeditions.Tell(p, $"Soul offered ({shrine.Used}/{shrine.MaxSlots}).");
        if (shrine.State != AbyssSoulShrineState.AllSlotsOccupied) return;
        var state = _day7.Values.FirstOrDefault(s => s.Shrines.Contains(shrine));
        if (state is null) return;
        for (var i = 0; i < shrine.RewardPositions.Count; i++)
        {
            try
            {
                world.Dungeons.SpawnChest(map, "HD_DEMON_SOUL_REWARD", shrine.RewardPositions[i], shrine.RewardDirections[i]);
            }
            catch (Exception e)
            {
                Combat.LogOnce("abyss-soul-reward", $"soul shrine reward cannot spawn: {e.Message}");
            }
        }
        shrine.Depleted();
        map.SendToObservers(shrine, shrine.BuildUpdate());
        Expeditions.Tell(p, "The soul shrine opens three reward chests.");
        Log.Info("world", $"{state.Instance}: {shrine} completed");
    }

    private void OpenSoulExit(Map map, AbyssExit exit)
    {
        var instance = Find(map.Cluster);
        if (instance is null) return;
        exit.State = 0;
        exit.Stamp = world.GameNow;
        map.SendToObservers(exit, exit.SoulState());
        var close = world.Now + TimeSpan.FromSeconds(instance.Mode.SoulExitOpenSeconds);
        map.Timers.At(close, () =>
        {
            if (exit.Map != map || exit.State != 0) return;
            exit.State = 1;
            map.SendToObservers(exit, exit.SoulState());
        });
        Log.Info("world", $"{instance}: soul exit opened for {instance.Mode.SoulExitOpenSeconds:0} s");
    }

    private void FinishKeyDelivery(Player p, Map map, LootChest chest)
    {
        chest.DeliveredCarriables++;
        var required = chest.Template.RequiredCarriableAmount;
        if (chest.DeliveredCarriables >= required)
        {
            chest.SetState(6, world.GameNow);
            Expeditions.Tell(p, $"The key vault is unlocked ({required}/{required}).");
        }
        else Expeditions.Tell(p, $"Key accepted ({chest.DeliveredCarriables}/{required}).");
        foreach (var observer in map.ObserversOf(chest)) observer.Session.Send(chest.Update(observer));
    }

    /// <summary>The key vault's server-side lock: it opens only after the required key deliveries.</summary>
    public string? ChestRefused(Player p, LootChest chest)
    {
        if (!RequiresKey(chest) || chest.DeliveredCarriables >= chest.Template.RequiredCarriableAmount) return null;
        return $"the key vault needs {chest.Template.RequiredCarriableAmount - chest.DeliveredCarriables} more {chest.Template.RequiredCarriable}";
    }

    /// <summary>Called after a key vault is opened: its chest exit stands for 60 seconds and returns through the way back.</summary>
    public void ChestOpened(Player p, LootChest chest)
    {
        if (!RequiresKey(chest) || chest.Map is not { } map || Find(map.Cluster) is not { } instance
            || world.Clusters?.HellDungeonsIfLoaded is not { } data) return;
        if (_day7.GetValueOrDefault(instance) is not { } state) return;
        var exit = new AbyssChestExit(world.ObjectIds.Next(), chest.Spawn,
            instance.Back.Cluster, world.GameNow, data.ChestExitTile);
        map.AddObject(exit);
        state.ChestExits.Add(exit);
        map.Timers.At(world.Now + TimeSpan.FromSeconds(Math.Max(1, data.ChestExitCloseSeconds)), () =>
        {
            if (exit.Map == map) map.RemoveObject(exit);
        });
        Expeditions.Tell(p, "The key vault opened the exit chest.");
    }

    /// <summary>Combat.Kill: a mob category's soul chance drops one HELL_DUNGEON_SOUL where it died.</summary>
    public void Killed(Map map, Mob mob)
    {
        if (Find(map.Cluster) is not { } instance || world.Clusters?.HellDungeonsIfLoaded is not { } data
            || data.SoulDropSetups.GetValueOrDefault(instance.Map.SoulDropSetup) is not { } setup) return;
        var chance = setup.Chance(mob.Template.Category);
        if (chance <= 0 || map.Random.NextDouble() >= chance || world.Smugglers.Data?.Carriable(data.SoulCarriable) is not { } soul) return;
        world.Carriables.Drop(map, soul, data.SoulCarriableRarity, mob.Position);
        Log.Info("world", $"{instance}: {mob.Template.Category} dropped a Hell Dungeon soul");
    }

    /// <summary>The live, grouped ally nearest to the player that a resurrection shrine may raise.</summary>
    private static Player? DownedAlly(Map map, Player user) =>
        map.Players.Values.Where(p => p != user && p.Combat.Down is { Kind: not KnockdownKind.Dead }
                && Pvp.SameParty(user, p))
            .OrderBy(p => Vector2.Distance(p.PositionAt(DateTime.UtcNow), user.PositionAt(DateTime.UtcNow)))
            .FirstOrDefault(p => Vector2.Distance(p.PositionAt(DateTime.UtcNow), user.PositionAt(DateTime.UtcNow)) <= 12);

    private static bool IsSoul(Carriables.Carried carried) => carried.Type.Name == "HELL_DUNGEON_SOUL";
    private static bool IsKey(Carriables.Carried carried) => carried.Type.Name == SmugglerData.Key;
    private static bool RequiresKey(LootChest chest) => chest.Template.RequiredCarriable == SmugglerData.Key;

    private void CloseDay7(AbyssInstance instance)
    {
        _day7.Remove(instance);
        foreach (var p in _day7Deliveries.Where(kv => Find(kv.Value.Map.Cluster) == instance).Select(kv => kv.Key).ToList())
            CancelDelivery(p, "the floor closed");
    }
}
