using System.Globalization;
using System.Numerics;
using AlbionLocal.Photon;
using AlbionLocal.Server.Data;
using AlbionLocal.Server.Entities;
using AlbionLocal.Server.Protocol;

namespace AlbionLocal.Server.Systems;

/// <summary>
/// Mists hurt wisps. The WISPS treasure roll selects one of the client's POWER_CRYSTAL_MOB_WISP entries; its
/// mobs.xml CarriableObject child defines the carried type and rarity. A linked CarriableDrop is picked up through
/// the ordinary carriable protocol. While carried, the player is attackable outside the party and receives a
/// private TreasureDestination. Delivering it awards the matching POWER_CRYSTAL_WISPS objective.
/// </summary>
public sealed partial class Mists
{
    public const string HurtWispPrefix = "TREASURE_WISP_";
    public const float HurtWispDeliverReach = 6;

    public sealed record HurtWispSpawn(Mob Parent, CarriableDrop Drop, HurtWispData.Option Option);

    private sealed class HurtWispRun(Map map, long destinationId, Vector2 destination)
    {
        public Map Map { get; } = map;
        public long DestinationId { get; } = destinationId;
        public Vector2 Destination { get; } = destination;
    }

    private sealed record HurtWispDelivery(HurtWispRun Run, TimeSpan Due);

    private readonly Dictionary<Player, HurtWispRun> _hurtRuns = [];
    private readonly Dictionary<Player, HurtWispDelivery> _hurtDeliveries = [];

    /// <summary>Places the data-selected WISPS treasure mob and its carriable child at <paramref name="at"/>.</summary>
    public HurtWispSpawn? SpawnHurtWisp(MistsZone zone, Map map, Vector2 at, HurtWispData.Option? forced = null)
    {
        if (world.Clusters is not { } store)
        {
            Combat.LogOnce("mists-hurt-wisp:data", "no client data: no hurt wisps");
            return null;
        }
        HurtWispData.Option? option;
        try { option = forced ?? store.HurtWisps.Pick(zone.Tier, zone.Mode.Name.Contains("BLACK", StringComparison.Ordinal), map.Random); }
        catch (Exception e) when (e is InvalidDataException or IOException)
        {
            Combat.LogOnce("mists-hurt-wisp:data", $"hurt-wisp data cannot be read ({e.Message})");
            return null;
        }
        if (option is null || store.Mobs.Find(option.Mob) is not { } template
            || world.Smugglers.Data?.Carriable(option.Carriable) is not { } carriable)
        {
            Combat.LogOnce("mists-hurt-wisp:" + option?.Mob, $"hurt wisp {option?.Mob} cannot be resolved");
            return null;
        }
        var parent = SpawnManager.SpawnAt(map, template, at, (float)(map.Random.NextDouble() * 360), world);
        var drop = world.Carriables.Drop(map, carriable, option.CarriableRarity, at, parent);
        Log.Info("world", $"{zone}: hurt wisp {template.Name} ({option.Carriable} rarity {option.CarriableRarity}) at ({at.X:0.#}, {at.Y:0.#})");
        return new HurtWispSpawn(parent, drop, option);
    }

    /// <summary>A WISPS carriable type, whether held, dropped or being carried.</summary>
    public static bool IsHurtWisp(CarriableType? type) => type?.Name.StartsWith(HurtWispPrefix, StringComparison.Ordinal) == true;

    public bool HurtWispCarrier(Player p) => IsHurtWisp(world.Carriables.Of(p)?.Type);

    /// <summary>Whether either player carries a hurt wisp, making the pair PvP-enabled outside their party.</summary>
    public bool HurtWispUnrestricted(Player a, Player b) =>
        !Pvp.SameParty(a, b) && (HurtWispCarrier(a) || HurtWispCarrier(b));

    public bool IsHurtWispDestination(Player p, long destinationId) =>
        _hurtRuns.GetValueOrDefault(p) is { } run && run.DestinationId == destinationId;

    /// <summary>DeliverCarriableObjectStart for a hurt wisp's private TreasureDestination.</summary>
    public string? StartHurtWispDelivery(Player p, long destinationId)
    {
        if (!_hurtRuns.TryGetValue(p, out var run) || run.DestinationId != destinationId) return "not this hurt wisp's destination";
        if (p.Map != run.Map) return "left the zone";
        if (p.Combat.Down is { } down) return $"knocked down ({down.Kind})";
        if (world.Carriables.Of(p) is not { } carried || !IsHurtWisp(carried.Type)) return "carries no hurt wisp";
        if (_hurtDeliveries.ContainsKey(p)) return "a delivery is under way";
        var at = p.PositionAt(DateTime.UtcNow);
        if (Vector2.Distance(at, run.Destination) > HurtWispDeliverReach + SpellCasts.RangeTolerance)
            return string.Create(CultureInfo.InvariantCulture, $"{Vector2.Distance(at, run.Destination):0.#} m from its destination");
        var seconds = Math.Max(0.1, carried.Type.DeliverSeconds);
        var now = world.GameNow;
        _hurtDeliveries[p] = new HurtWispDelivery(run, world.Now + TimeSpan.FromSeconds(seconds));
        p.SendAround(new DeliverCarriableObjectStartEvent
        {
            ddn = p.Id, b2v = now, b2w = now + SpellCasts.Seconds(seconds), b2x = run.DestinationId,
            b2y = carried.Type.Index, b2z = carried.Rarity, Extra = new() { [4] = carried.Type.Index },
        });
        p.SendAround(new ReceiveCarriableObjectStartEvent { ddn = run.DestinationId, dsx = carried.Rarity, dsy = carried.Type.Index });
        return null;
    }

    public bool CancelHurtWispDelivery(Player p, string why)
    {
        if (!_hurtDeliveries.Remove(p, out var delivery)) return false;
        var index = world.Carriables.Of(p)?.Type.Index ?? 0;
        p.SendAround(new DeliverCarriableObjectCancelEvent { ddn = p.Id, b2q = index });
        Log.Info("world", $"'{p.Character.Name}' hurt-wisp delivery cancelled: {why}");
        return true;
    }

    public void HurtWispsClosed(Map map)
    {
        foreach (var (p, run) in _hurtRuns.Where(kv => kv.Value.Map == map).ToList())
        {
            _hurtDeliveries.Remove(p);
            _hurtRuns.Remove(p);
        }
    }

    private void UpdateHurtWisps(TimeSpan now)
    {
        foreach (var (p, carried) in world.Carriables.All)
        {
            if (!IsHurtWisp(carried.Type) || _hurtRuns.ContainsKey(p) || p.Map is not { } map) continue;
            if (Find(map.Cluster) is not { } zone) continue;
            StartHurtDestination(p, zone, map);
        }

        foreach (var (p, run) in _hurtRuns.ToList())
        {
            if (p.Map == run.Map && world.Carriables.Of(p) is { } carried && IsHurtWisp(carried.Type)) continue;
            _hurtDeliveries.Remove(p);
            _hurtRuns.Remove(p);
            CloseHurtDestination(p, run);
        }

        foreach (var (p, delivery) in _hurtDeliveries.ToList())
        {
            if (p.Map != delivery.Run.Map || p.Combat.Down is not null)
            {
                CancelHurtWispDelivery(p, p.Map != delivery.Run.Map ? "left the map" : "knocked down");
                continue;
            }
            if (now >= delivery.Due) FinishHurtDelivery(p, delivery);
        }
    }

    private void StartHurtDestination(Player p, MistsZone zone, Map map)
    {
        var candidates = zone.Template.MistsSpots.Where(s => s.Kind is "MistsSpecialExitSpawnpoint" or "MistsSpawnpoint")
            .Select(s => s.Position).Concat(zone.Template.MobSpawnPoints.Select(s => s.Position)).Distinct().ToList();
        if (candidates.Count == 0) return;
        var utc = DateTime.UtcNow;
        var at = p.PositionAt(utc);
        var players = map.Players.Values.Where(x => x != p).Select(x => x.PositionAt(utc)).ToList();
        var destinations = _hurtRuns.Values.Where(x => x.Map == map).Select(x => x.Destination).ToList();
        var free = candidates.Where(c => Vector2.Distance(c, at) >= 60 && players.All(x => Vector2.Distance(c, x) >= 30)
            && destinations.All(x => Vector2.Distance(c, x) >= 60)).ToList();
        var pool = free.Count > 0 ? free : candidates;
        var destination = pool[map.Random.Next(pool.Count)];
        var id = world.ObjectIds.Next();
        var run = new HurtWispRun(map, id, destination);
        _hurtRuns[p] = run;
        var definition = world.Clusters?.Treasures.ClientIndex("TreasureDestination", "CRYSTAL_DESTINATION") ?? 0;
        p.Session.Send(new NewTreasureDestinationObjectEvent
        {
            db0 = id, db1 = definition, db2 = destination, db3 = Transfers.Facing(at, destination), db4 = true,
        });
        p.Session.Send(new TreasureDestinationObjectStatusEvent { d1z = id, d10 = true });
        Log.Info("world", $"'{p.Character.Name}' carries a hurt wisp; destination #{id} at ({destination.X:0.#}, {destination.Y:0.#})");
    }

    private void FinishHurtDelivery(Player p, HurtWispDelivery delivery)
    {
        _hurtDeliveries.Remove(p);
        if (world.Carriables.Of(p) is not { } carried || !IsHurtWisp(carried.Type)
            || Vector2.Distance(p.PositionAt(DateTime.UtcNow), delivery.Run.Destination) > HurtWispDeliverReach + SpellCasts.RangeTolerance + 2)
        {
            p.SendAround(new DeliverCarriableObjectCancelEvent { ddn = p.Id, b2q = world.Carriables.Of(p)?.Type.Index ?? 0 });
            Log.Info("world", $"'{p.Character.Name}' hurt-wisp delivery dropped: its wisp or destination moved");
            return;
        }
        world.Carriables.Release(p);
        p.SendAround(new DeliverCarriableObjectFinishedEvent
        {
            ddn = p.Id, b2r = carried.Type.Index, b2s = carried.Rarity, Extra = new() { [1] = carried.Type.Index },
        });
        p.SendAround(new ReceiveCarriableObjectFinishedEvent
        {
            ddn = delivery.Run.DestinationId, dst = true, dsu = carried.Rarity, dsv = carried.Type.Index,
        });
        p.Session.Send(new TreasureDestinationObjectStatusEvent { d1z = delivery.Run.DestinationId, d10 = false });
        p.Session.Send(new CloseTreasureDestinationObjectEvent { bx8 = delivery.Run.DestinationId });
        _hurtRuns.Remove(p);
        AwardHurtWisp(p, delivery.Run.Map, carried);
        Log.Info("world", $"'{p.Character.Name}' delivered hurt wisp {carried.Type.Name} rarity {carried.Rarity}");
    }

    private void CloseHurtDestination(Player p, HurtWispRun run)
    {
        p.Session.Send(new TreasureDestinationObjectStatusEvent { d1z = run.DestinationId, d10 = false });
        p.Session.Send(new CloseTreasureDestinationObjectEvent { bx8 = run.DestinationId });
    }

    private void AwardHurtWisp(Player p, Map map, Carriables.Carried carried)
    {
        CagedObjectData.ChallengeObjective? objective;
        try { objective = world.Clusters?.CagedObjects.Objective(carried.Info.MightReward); }
        catch (Exception e) when (e is InvalidDataException or IOException)
        {
            Combat.LogOnce("mists-hurt-wisp:objective", $"pvpchallenge.bin cannot be read ({e.Message})");
            return;
        }
        if (objective is null)
        {
            Combat.LogOnce("mists-hurt-wisp:reward", $"{carried.Type.Name} rarity {carried.Rarity} has no objective");
            return;
        }
        AwardObjective(p, map, objective, carried.Type.Name);
    }
}
