using System.Numerics;
using System.Xml.Linq;
using AlbionLocal.Photon;
using AlbionLocal.Server.Data;
using AlbionLocal.Server.Entities;
using AlbionLocal.Server.Protocol;

namespace AlbionLocal.Server.Systems;

/// <summary>
/// The local three-slot soul shrine on an Abyssal Depths floor. Deliveries, soul drops, keys, soul exits
/// and shutdown damage stay in AbyssalDepths.Loot.cs; this file owns only the shrine object and its rewards.
/// </summary>
public sealed partial class AbyssalDepths
{
    private sealed class ShrineMap(AbyssInstance instance)
    {
        public AbyssInstance Instance { get; } = instance;
        public List<AbyssSoulShrine> Shrines { get; } = [];
    }

    private readonly Dictionary<AbyssInstance, ShrineMap> _soulShrines = [];

    /// <summary>A Hell Dungeon soul on <paramref name="map"/> (GM and self-test).</summary>
    public CarriableDrop? SpawnSoul(Map map, Vector2 at)
    {
        if (world.Clusters?.HellDungeonsIfLoaded is not { } data || world.Smugglers.Data?.Carriable(data.SoulCarriable) is not { } soul) return null;
        return world.Carriables.Drop(map, soul, data.SoulCarriableRarity, at);
    }

    /// <summary>A Hell Dungeon key on <paramref name="map"/> (GM and self-test).</summary>
    public CarriableDrop? SpawnKey(Map map, Vector2 at) =>
        world.Smugglers.Data?.Carriable(HellDungeonData.KeyCarriable) is { } key ? world.Carriables.Drop(map, key, 0, at) : null;

    /// <summary>The local soul-shrine objects of a floor; all delivery handling stays in AbyssalDepths.Loot.cs.</summary>
    private List<WorldObject> ShrineObjects(AbyssInstance instance, ClusterTemplate template)
    {
        var made = new List<WorldObject>();
        var state = new ShrineMap(instance);
        _soulShrines[instance] = state;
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
        }
        foreach (var spot in shrineSpots)
        {
            var shrine = new AbyssSoulShrine(world.ObjectIds.Next(), spot);
            state.Shrines.Add(shrine);
            made.Add(shrine);
        }
        Log.Info("world", $"{instance}: {state.Shrines.Count} local soul shrine(s)");
        return made;
    }

    /// <summary>Clearing the DEMON guards makes a Protected shrine ready for souls.</summary>
    private void UpdateSoulShrines(AbyssInstance instance, Map map)
    {
        if (!_soulShrines.TryGetValue(instance, out var state)) return;
        foreach (var shrine in state.Shrines.Where(s => s.State == AbyssSoulShrineState.Protected))
        {
            var guarded = map.Objects.Values.OfType<Mob>()
                .Any(m => !m.Dead && !m.Removed && m.Template.Faction == "DEMON" && Vector2.Distance(m.Position, shrine.Position) <= 20);
            if (guarded) continue;
            shrine.State = AbyssSoulShrineState.WaitingForSoul;
            map.SendToObservers(shrine, shrine.BuildUpdate());
            Log.Info("world", $"{instance}: {shrine} is ready for souls");
        }
    }

    /// <summary>A soul reached the shrine through the unified delivery channel.</summary>
    private void FinishSoulShrine(Player p, Map map, AbyssSoulShrine shrine)
    {
        if (shrine.Offer(p.Character.Id, world.GameNow) < 0) return;
        map.SendToObservers(shrine, shrine.BuildUpdate());
        Expeditions.Tell(p, $"Soul offered ({shrine.Used}/{shrine.MaxSlots}).");
        if (shrine.State != AbyssSoulShrineState.AllSlotsOccupied) return;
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
        Log.Info("world", $"{Find(map.Cluster)}: {shrine} completed");
    }

    private void CloseShrines(AbyssInstance instance) => _soulShrines.Remove(instance);
}
