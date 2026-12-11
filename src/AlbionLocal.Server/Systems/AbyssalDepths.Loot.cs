using System.Globalization;
using System.Numerics;
using System.Xml.Linq;
using AlbionLocal.Photon;
using AlbionLocal.Server.Data;
using AlbionLocal.Server.Entities;
using AlbionLocal.Server.Game;
using AlbionLocal.Server.Protocol;

namespace AlbionLocal.Server.Systems;

/// <summary>A planned treasure of a floor: its subtype (CHEST, COFFER), the lootchests.xml spawnpoint, where, and the clock time it stands.</summary>
public sealed record AbyssTreasure(string Subtype, string Spawnpoint, Vector2 At, TimeSpan Due);

/// <summary>A key spawn still to come: its &lt;keyspawn&gt; and the clock time.</summary>
public sealed record AbyssKeyDrop(HellDungeonKeySpawn Spawn, TimeSpan Due);

/// <summary>The loot side of one Abyssal Depths floor (SPEC §5): its chests, planned treasures and keys, open soul exits, chest exit and shutdown damage.</summary>
public sealed class AbyssFloor
{
    /// <summary>The treasures still to come (<see cref="AbyssalDepths.UpdateFloor"/> puts each on the map at its time).</summary>
    public List<AbyssTreasure> Treasures { get; } = [];

    /// <summary>The key spawns still to come.</summary>
    public List<AbyssKeyDrop> Keys { get; } = [];

    /// <summary>The floor's key chest (TREASURE_VAULT_HELL_DUNGEON_*), if its key chest layer was rolled.</summary>
    public LootChest? KeyChest { get; set; }

    /// <summary>The boss and miniboss chests still BossLocked.</summary>
    public List<LootChest> Guarded { get; } = [];

    /// <summary>The opened chests to take off at their spawnpoint's despawntimeseconds (the treasures: 300 s).</summary>
    public Dictionary<LootChest, TimeSpan> Despawns { get; } = [];

    /// <summary>The soul exits a soul opened, with the clock time each closes again.</summary>
    public Dictionary<AbyssExit, TimeSpan> OpenSoulExits { get; } = [];

    /// <summary>The chest exit standing (after the key chest's opening) and the clock time it goes.</summary>
    public (AbyssChestExit Exit, TimeSpan Until)? ChestExit { get; set; }

    /// <summary>The shutdown process: whether the damage spell is on, the stacks given and the next stack's time.</summary>
    public bool Burning { get; set; }
    public int Stacks { get; set; }
    public TimeSpan NextStack { get; set; }
}

/// <summary>
/// The Abyssal Depths' loot, souls and keys (analysis/work/stageR/abyss/SPEC.md §5):
/// <list type="bullet">
/// <item>Mobs drop their own &lt;Loot&gt; as everywhere (Combat.Kill, × the floor's randomdungeons.xml difficulty loot factor); a killed mob drops a
/// HELL_DUNGEON_SOUL on the ground (<see cref="Carriables.Drop"/>) by its map's souldropsetup chance of its mobtypecategory (standard and champion 2 %,
/// miniboss and boss 100 %) [data; the drop at the body: infer].</item>
/// <item>The floor's loot chests (its templates' lootchestspawnpoints, the floor's tier): the boss/miniboss layers' HD_DEMON_CHEST_* BossLocked until no boss
/// or miniboss within AbyssalDepths:BossChestRadius of the chest stands, the key chest (TREASURE_VAULT_HELL_DUNGEON_*) LockedByMissingCarriables until
/// requiredcarriableamountforunlock HELL_DUNGEON_KEYs are delivered (NewLootChest key 29 the count) [data].</item>
/// <item>The treasures (the mode's &lt;treasures&gt;): rolls × chance per subtype from its mindifficulty, each HD_TREASURE_&lt;subtype&gt;_&lt;2V2|3V3&gt; on a free
/// treasurespawnpoint of its subtype, standing uniform(initialblocktime, finalblocktime) after the floor's start, Unlocked with its PvP circle (as the
/// Mists' treasures) [infer]; gone despawntimeseconds (300) after the opening.</item>
/// <item>The keys (the mode's &lt;keyspawn&gt;s of the floor's level): keyamount HELL_DUNGEON_KEYs on the ground keyspawndelayinseconds after the start, on
/// helldungeonkeyspawn markers at least spawnminimumdistance from the key chest (else the farthest) [infer: from the chest].</item>
/// <item>The deliveries (op 304/305, the smugglers' events 336/345, 339/346): a soul at a resurrection shrine (b41 TargetType ResurrectionShrine) raises the
/// carrier's dead or knocked-down team members on the floor (AbyssalDepths:ResurrectHealthShare, HELL_DUNGEON_RESURRECTION_EFFECT) and depletes the shrine
/// (628) [infer]; a soul at a soul exit (TargetType SoulExit) opens it for the mode's soulexitopenduration (634 again, key 3 its close) and whoever
/// steps in while it is open (the client's EnterExit sends nothing) or sends ChangeCluster on it leaves the Depths [infer]; a key at the key chest counts.</item>
/// <item>The chest exit (636): at the key chest's first opening, at the chest's attachmentoffset, standing chestexitclosetimeseconds (60); ExitEnterStart (237)
/// on it channels chestexitchannelseconds (2), then out to the way back [infer: its time].</item>
/// <item>The shutdown process: from clustershutdowndamagestart everyone inside gets shutdownprocessdamagespell (HELLDUNGEON_DAMAGE, 0.3 % of the maximum
/// health a second) and a shutdownprocessstackspell charge (HELLDUNGEON_STACK, at 2 charges 7 % a second), one more every shutdownprocessspellinterval
/// (60 s) [data; the order: infer]; both end at a cluster change.</item>
/// </list>
/// Not here: the soul and room shrines (625/626, 643/644: no floor template places one [data]). Under <see cref="World.Sync"/>.
/// </summary>
public sealed partial class AbyssalDepths
{
    /// <summary>ChestState LockedByMissingCarriables (Albion.Common.GameData.LootChests.ChestState 5).</summary>
    public const byte LockedByCarriables = 5;

    /// <summary>A delivery under way (a soul or key to its target) or a chest exit channel, with its map and due time.</summary>
    private sealed record Channel(Map Map, WorldObject Target, TimeSpan Due, Vector2 From);

    private readonly Dictionary<Player, Channel> _deliveries = [];
    private readonly Dictionary<Player, Channel> _exiting = [];

    /// <summary>Whether an Abyssal Depths delivery or chest-exit channel is under way (the one shared state for other systems).</summary>
    public bool Busy(Player p) => _deliveries.ContainsKey(p) || _exiting.ContainsKey(p);

    private SmugglerData? CarryData => world.Smugglers.Data;

    // ---- the fill ----

    /// <summary>
    /// A floor's chests at its fill (the template's lootchestspawnpoints of its active layers, at the floor's tier), its treasures and keys planned. The
    /// boss chests' guards are fixed after the mobs are on the map (<see cref="Filled"/>).
    /// </summary>
    private List<WorldObject> FillLoot(Map map, AbyssInstance instance, ClusterTemplate template)
    {
        var made = new List<WorldObject>();
        var floor = instance.Floor;
        var now = world.GameNow;
        if (world.Clusters?.LootChestsIfLoaded is { } chests)
            foreach (var point in template.LootChests)
            {
                var boss = RandomDungeons.IsBossChest(point.SpawnBehaviour);
                if (world.Dungeons.MakeChest(map, point, chests, state: boss ? RandomDungeons.BossLocked : (byte)6, lootTier: instance.Tier) is not { } chest) continue;
                if (chest.Template.RequiredCarriable is not null && chest.Template.RequiredCarriableAmount > 0)
                {
                    chest.SetState(LockedByCarriables, now);
                    floor.KeyChest ??= chest;
                }
                else if (boss) floor.Guarded.Add(chest);
                made.Add(chest);
            }
        PlanTreasures(map, instance, template);
        foreach (var k in instance.Mode.KeySpawns.Where(k => k.Level == instance.Level && k.Amount > 0))
            floor.Keys.Add(new AbyssKeyDrop(k, instance.Created + TimeSpan.FromSeconds(k.DelaySeconds)));
        if (made.Count > 0 || floor.Treasures.Count > 0 || floor.Keys.Count > 0)
            Log.Info("world", string.Create(CultureInfo.InvariantCulture,
                $"{instance}: {made.Count} chest(s) ({floor.Guarded.Count} boss-locked{(floor.KeyChest is { } kc ? $", key chest {kc.Template.Name}" : "")}), "
                + $"treasures {string.Join(", ", floor.Treasures.Select(t => $"{t.Spawnpoint} in {(t.Due - instance.Created).TotalSeconds:0} s"))}, "
                + $"keys {string.Join(", ", floor.Keys.Select(k => $"{k.Spawn.Amount} in {k.Spawn.DelaySeconds:0} s"))}"));
        return made;
    }

    /// <summary>The mode's treasures of this floor: each subtype's rolls × chance from its mindifficulty, on distinct treasurespawnpoints of the subtype.</summary>
    private void PlanTreasures(Map map, AbyssInstance instance, ClusterTemplate template)
    {
        var rng = map.Random;
        var used = new HashSet<Vector2>();
        foreach (var t in instance.Mode.Treasures)
        {
            if (instance.Level < t.MinDifficulty) continue;
            var spots = template.MistsSpots.Where(s => s.Kind == "treasure:" + t.Subtype).Select(s => s.Position).Distinct().ToList();
            for (var i = 0; i < t.Rolls; i++)
            {
                if (rng.NextDouble() >= t.Chance) continue;
                var free = spots.Where(s => !used.Contains(s)).ToList();
                if (free.Count == 0) break;
                var at = free[rng.Next(free.Count)];
                used.Add(at);
                var seconds = t.InitialBlockSeconds + rng.NextDouble() * Math.Max(0, t.FinalBlockSeconds - t.InitialBlockSeconds);
                instance.Floor.Treasures.Add(new AbyssTreasure(t.Subtype, $"HD_TREASURE_{t.Subtype}_{instance.Mode.TeamTag}", at, instance.Created + TimeSpan.FromSeconds(seconds)));
            }
        }
    }

    /// <summary>After a floor's fill (MapSpawner, its mobs on the map): each boss chest's guards; one without stands Unlocked at once.</summary>
    public void Filled(Map map)
    {
        if (Find(map.Cluster) is not { } instance) return;
        var radius = world.Config.AbyssalDepthsBossChestRadius;
        var bosses = map.Objects.Values.OfType<Mob>().Where(m => !m.Dead && m.Template.Category is "boss" or "miniboss").ToList();
        foreach (var chest in instance.Floor.Guarded)
            chest.Guards = bosses.Where(m => Vector2.Distance(m.Spawn.Position, chest.Position) <= radius).Select(m => m.Id).ToHashSet();
        CheckGuards(instance, map);
    }

    /// <summary>The boss chests whose guards are all dead or gone unlock (UpdateLootChest to every observer).</summary>
    private void CheckGuards(AbyssInstance instance, Map map)
    {
        foreach (var chest in instance.Floor.Guarded.ToList())
        {
            if (chest.Guards is { } guards && guards.Any(id => map.Objects.TryGetValue(id, out var o) && o is Mob { Dead: false, Removed: false })) continue;
            instance.Floor.Guarded.Remove(chest);
            SetChestState(map, chest, 6);
            Log.Info("world", $"{instance}: {chest} unlocked, no boss guards it any more");
        }
    }

    private void SetChestState(Map map, LootChest chest, byte state)
    {
        chest.SetState(state, world.GameNow);
        foreach (var o in map.ObserversOf(chest)) o.Session.Send(chest.Update(o));
    }

    // ---- the kills (Combat.Kill) ----

    /// <summary>A mob of a floor died: its soul by the map's souldropsetup and its mobtypecategory; a boss or miniboss may free its chest.</summary>
    public void Killed(Map map, Player killer, Mob mob)
    {
        if (Find(map.Cluster) is not { } instance || Data is not { } data) return;
        if (mob.Template.Category is "boss" or "miniboss") CheckGuards(instance, map);
        if (instance.Map.SoulDropSetup is not { } setup || data.SoulDrops.GetValueOrDefault(setup)?.GetValueOrDefault(mob.Template.Category) is not double chance || chance <= 0) return;
        if (map.Random.NextDouble() >= chance) return;
        if (CarryData?.Carriable(data.SoulCarriable) is not { } soul)
        {
            Combat.LogOnce("abyss-soul", $"carriables.xml has no {data.SoulCarriable}: no souls in the Abyssal Depths");
            return;
        }
        var drop = world.Carriables.Drop(map, soul, data.SoulRarity, mob.Position);
        Log.Info("world", $"{instance}: {mob.Template.Name} ({mob.Template.Category}) killed by '{killer.Character.Name}' leaves a soul ({drop})");
    }

    /// <summary>A chest was opened (RandomDungeons.OpenChest): a treasure goes after its despawn time; the key chest's opening brings the chest exit.</summary>
    public void Opened(LootChest chest)
    {
        if (chest.Map is not { } map || Find(map.Cluster) is not { } instance || Data is not { } data) return;
        var floor = instance.Floor;
        if (world.Clusters?.LootChestsIfLoaded?.Spawnpoints.GetValueOrDefault(chest.SpawnpointName) is { DespawnSeconds: > 0 } sp && !floor.Despawns.ContainsKey(chest))
            floor.Despawns[chest] = world.Clock.Now + TimeSpan.FromSeconds(sp.DespawnSeconds);
        if (chest != floor.KeyChest || floor.ChestExit is not null) return;
        var offset = chest.Template.AttachmentOffset ?? Vector2.Zero;
        var at = chest.Position + Rotate(offset, chest.Direction);
        var spot = SmugglerSpawn.At(map.Cluster, map.CustomSpawns++, data.ChestExitTile, at, chest.Direction, "helldungeonchestexit");
        var until = TimeSpan.FromSeconds(data.ChestExitCloseSeconds);
        var exit = new AbyssChestExit(world.ObjectIds.Next(), spot, instance.Back.Cluster, data.ChestExitTile) { Until = world.GameNow + until.Ticks };
        map.AddObject(exit);
        floor.ChestExit = (exit, world.Clock.Now + until);
        Log.Info("world", string.Create(CultureInfo.InvariantCulture, $"{instance}: the key chest is open; the chest exit stands at ({at.X:0.#}, {at.Y:0.#}) for {until.TotalSeconds:0} s"));
    }

    /// <summary>A template-frame offset turned by <paramref name="degrees"/> (the tiles' yaw: clockwise seen from above, x → −z at 90° [infer: as TileMath's placements]).</summary>
    private static Vector2 Rotate(Vector2 v, float degrees)
    {
        var r = degrees * MathF.PI / 180;
        var (s, c) = MathF.SinCos(r);
        return new Vector2(v.X * c + v.Y * s, -v.X * s + v.Y * c);
    }

    // ---- the deliveries (op 304 / 305) ----

    /// <summary>Whether <paramref name="id"/> is an Abyssal Depths delivery target on <paramref name="p"/>'s floor (a soul shrine or resurrection shrine, a soul exit, a key chest).</summary>
    public bool IsTarget(Player p, long id) =>
        p.Map is { } map && Find(map.Cluster) is not null && map.Objects.TryGetValue(id, out var o)
        && o is AbyssSoulShrine or AbyssResurrectionShrine or AbyssExit { Soul: true } or LootChest { Template.RequiredCarriable: not null };

    /// <summary>
    /// DeliverCarriableObjectStart (op 304) at an Abyssal Depths target: the right carriable carried (a soul for a shrine or soul exit, the chest's
    /// requiredcarriabletypeforunlock for a key chest), the target waiting for it (an Active shrine with someone of the team to raise, a Closed soul exit, a
    /// key chest still locked), within the delivery range, not knocked down, nothing else under way; then 336 and 345 and the delivery after the type's
    /// deliverduration. Returns why it was refused, or null.
    /// </summary>
    public string? StartDeliver(Player p, long id)
    {
        if (p.Map is not { } map || Find(map.Cluster) is not { } instance || !map.Objects.TryGetValue(id, out var target)) return $"no Abyssal Depths target #{id} here";
        if (p.Combat.Down is { } down) return $"knocked down ({down.Kind})";
        if (world.Carriables.Of(p) is not { } carried) return "carries nothing";
        if (_deliveries.ContainsKey(p) || _exiting.ContainsKey(p) || world.Carriables.PickingUp(p) || world.Smugglers.Busy(p)) return "a pickup or delivery is under way";
        var soul = Data?.SoulCarriable ?? "HELL_DUNGEON_SOUL";
        var size = 0f;
        switch (target)
        {
            case AbyssSoulShrine soulShrine:
                if (carried.Type.Name != soul) return $"the shrine takes no {carried.Type.Name}";
                if (soulShrine.State != AbyssSoulShrineState.WaitingForSoul)
                    return soulShrine.State == AbyssSoulShrineState.AllSlotsOccupied
                        ? "the shrine has no free soul slot"
                        : $"the shrine is {soulShrine.State}";
                if (soulShrine.Used + _deliveries.Values.Count(d => d.Target == soulShrine) >= soulShrine.MaxSlots)
                    return "the shrine has no free soul slot";
                break;
            case AbyssResurrectionShrine shrine:
                if (carried.Type.Name != soul) return $"the shrine takes no {carried.Type.Name}";
                if (shrine.State != 0) return "the shrine is depleted";
                if (!ToRaise(p, map).Any()) return "nobody of the team to raise";
                break;
            case AbyssExit exit:
                if (carried.Type.Name != soul) return $"the soul exit takes no {carried.Type.Name}";
                if (exit.State == 0) return "the soul exit is open already";
                size = Math.Max(exit.Size.X, exit.Size.Y) / 2;
                break;
            case LootChest chest:
                if (carried.Type.Name != chest.Template.RequiredCarriable) return $"the chest takes no {carried.Type.Name}";
                if (chest.LockState != LockedByCarriables) return "the chest is not locked by keys";
                break;
            default:
                return $"#{id} takes no carriable";
        }
        var at = p.PositionAt(DateTime.UtcNow);
        var reach = Math.Max(size, (float)(CarryData?.DeliverRange ?? 5)) + world.Config.Transfer.PositionTolerance + SpellCasts.RangeTolerance;
        if (Vector2.Distance(at, target.Position) > reach) return string.Create(CultureInfo.InvariantCulture, $"{Vector2.Distance(at, target.Position):0.#} m away (reach {reach:0.#})");
        var seconds = Math.Max(0.1, carried.Type.DeliverSeconds);
        var now = world.GameNow;
        _deliveries[p] = new Channel(map, target, world.Clock.Now + TimeSpan.FromSeconds(seconds), at);
        p.SendAround(new DeliverCarriableObjectStartEvent
        {
            ddn = p.Id, b2v = now, b2w = now + SpellCasts.Seconds(seconds), b2x = target.Id, b2y = carried.Type.Index, b2z = carried.Rarity,
            Extra = new() { [4] = carried.Type.Index },
        });
        map.SendToObservers(target, new ReceiveCarriableObjectStartEvent { ddn = target.Id, dsx = carried.Rarity, dsy = carried.Type.Index });
        Log.Info("world", $"'{p.Character.Name}' delivers {carried.Type.Name} to {target} in {instance}");
        return null;
    }

    /// <summary>DeliverCarriableObjectCancel (op 305), a move off, a knockdown: the delivery under way ends (337). False when none ran.</summary>
    public bool CancelDeliver(Player p, string why)
    {
        if (!_deliveries.Remove(p)) return false;
        p.SendAround(new DeliverCarriableObjectCancelEvent { ddn = p.Id, b2q = world.Carriables.Of(p)?.Type.Index ?? 0 });
        Log.Info("world", $"'{p.Character.Name}' abyssal depths delivery cancelled: {why}");
        return true;
    }

    /// <summary>The key vault's server-side lock: it opens only after the required key deliveries.</summary>
    public string? ChestRefused(Player p, LootChest chest)
    {
        if (chest.Template.RequiredCarriable != HellDungeonData.KeyCarriable
            || chest.CarriablesDelivered >= chest.Template.RequiredCarriableAmount) return null;
        return $"the key vault needs {chest.Template.RequiredCarriableAmount - chest.CarriablesDelivered} more {chest.Template.RequiredCarriable}";
    }

    /// <summary>A closed floor cancels its deliveries and chest-exit channels before its map goes.</summary>
    internal void CloseChannels(AbyssInstance instance)
    {
        foreach (var p in _deliveries.Where(kv => kv.Value.Map.Cluster == instance.Id).Select(kv => kv.Key).ToList())
            CancelDeliver(p, "the floor closed");
        foreach (var p in _exiting.Where(kv => kv.Value.Map.Cluster == instance.Id).Select(kv => kv.Key).ToList())
            CancelExit(p, "the floor closed");
    }

    /// <summary>The members of <paramref name="p"/>'s team (its party) on <paramref name="map"/> who are dead or knocked down, <paramref name="p"/> left out.</summary>
    private IEnumerable<Player> ToRaise(Player p, Map map)
    {
        var team = TeamOf(p);
        return map.Players.Values.Where(m => m != p && m.Combat.Down is { Kind: KnockdownKind.Dead or KnockdownKind.Pve or KnockdownKind.Pvp } && TeamOf(m) == team);
    }

    private void FinishDeliver(Player p, Channel ch)
    {
        _deliveries.Remove(p);
        var map = ch.Map;
        if (world.Carriables.Release(p) is not { } carried)
        {
            p.SendAround(new DeliverCarriableObjectCancelEvent { ddn = p.Id });
            return;
        }
        p.SendAround(new DeliverCarriableObjectFinishedEvent { ddn = p.Id, b2r = carried.Type.Index, b2s = carried.Rarity, Extra = new() { [1] = carried.Type.Index } });
        map.SendToObservers(ch.Target, new ReceiveCarriableObjectFinishedEvent { ddn = ch.Target.Id, dst = true, dsu = carried.Rarity, dsv = carried.Type.Index });
        var instance = Find(map.Cluster);
        switch (ch.Target)
        {
            case AbyssSoulShrine soulShrine:
                FinishSoulShrine(p, map, soulShrine);
                Log.Info("world", $"'{p.Character.Name}' offered a soul at {soulShrine} in {instance}");
                break;
            case AbyssResurrectionShrine shrine:
                var raised = ToRaise(p, map).ToList();
                foreach (var m in raised)
                {
                    Knockdown.GetUp(m, world.Config.AbyssalDepthsResurrectHealth);
                    if (Data is { } data) Pvp.ApplySpell(m, data.ResurrectionSpell, world.GameNow);
                    Expeditions.Tell(m, $"'{p.Character.Name}' brought a soul to the shrine: you rise again.");
                }
                shrine.State = 1;
                map.SendToObservers(shrine, shrine.Update());
                Log.Info("world", $"'{p.Character.Name}' delivered a soul at {shrine} in {instance}: raised {string.Join(", ", raised.Select(m => m.Character.Name))}");
                break;
            case AbyssExit exit:
                var open = TimeSpan.FromSeconds(Math.Max(1, instance?.Mode.SoulExitOpenSeconds ?? 30));
                SetSoulExit(map, exit, open: true, world.GameNow + open.Ticks);
                if (instance is not null) instance.Floor.OpenSoulExits[exit] = world.Clock.Now + open;
                Log.Info("world", $"'{p.Character.Name}' delivered a soul at {exit} in {instance}: open for {open.TotalSeconds:0} s");
                break;
            case LootChest chest:
                chest.CarriablesDelivered++;
                var unlocked = chest.CarriablesDelivered >= chest.Template.RequiredCarriableAmount;
                if (unlocked) chest.SetState(6, world.GameNow);
                foreach (var o in map.ObserversOf(chest)) o.Session.Send(chest.Update(o));
                Log.Info("world", $"'{p.Character.Name}' delivered a key at {chest} in {instance}: {chest.CarriablesDelivered}/{chest.Template.RequiredCarriableAmount}{(unlocked ? ", unlocked" : "")}");
                break;
        }
    }

    /// <summary>A soul exit Open (key 3 its close) or Closed: 634 again to its observers (cjb.c updates a known one, cnx.af(a2u) firing its state event).</summary>
    private static void SetSoulExit(Map map, AbyssExit exit, bool open, long stamp)
    {
        exit.State = open ? 0 : 1;
        exit.Stamp = stamp;
        foreach (var o in map.ObserversOf(exit))
            foreach (var e in exit.BuildCreate(o)) o.Session.Send(e);
    }

    // ---- the chest exit (ExitEnterStart 237 / 238) ----

    /// <summary>Whether <paramref name="id"/> is a chest exit on <paramref name="p"/>'s map.</summary>
    public bool IsChestExit(Player p, long id) => p.Map is { } map && map.Objects.TryGetValue(id, out var o) && o is AbyssChestExit;

    /// <summary>ExitEnterStart on the chest exit: in its square, up, nothing under way; the channel of chestexitchannelseconds (253). Why not, or null.</summary>
    public string? StartExit(Player p, long id)
    {
        if (p.Map is not { } map || !map.Objects.TryGetValue(id, out var o) || o is not AbyssChestExit exit) return $"no chest exit #{id} here";
        if (p.Combat.Down is { } down) return $"knocked down ({down.Kind})";
        if (_deliveries.ContainsKey(p) || _exiting.ContainsKey(p)) return "a delivery or exit is under way";
        var at = p.PositionAt(DateTime.UtcNow);
        if (!Transfers.InSquare(exit.Position, new Vector2(Math.Max(10, world.DungeonSettings.MinSquare)), at, world.Config.Transfer.PositionTolerance)) return "not at the exit";
        var length = TimeSpan.FromSeconds(Data?.ChestExitChannelSeconds ?? 2);
        var now = world.GameNow;
        _exiting[p] = new Channel(map, exit, world.Clock.Now + length, at);
        p.SendToObservers(new ExitEnterStartEvent { ddn = p.Id, b5w = now, b5x = now + length.Ticks, b5y = exit.Id });
        return null;
    }

    /// <summary>ExitEnterCancel 238, a move, a knockdown: 254. False when none ran.</summary>
    public bool CancelExit(Player p, string why)
    {
        if (!_exiting.Remove(p)) return false;
        p.SendAround(new ExitEnterCancelEvent { ddn = p.Id });
        Log.Info("world", $"'{p.Character.Name}' abyssal depths chest exit cancelled ({why})");
        return true;
    }

    /// <summary><paramref name="p"/> leaves its floor by an exit of <paramref name="kind"/>: out to the way back.</summary>
    private void Leave(Player p, Map map, string kind)
    {
        var instance = Find(map.Cluster);
        var to = Out(p, instance);
        Log.Info("world", $"'{p.Character.Name}' leaves {instance?.ToString() ?? map.Cluster} by the {kind} to {to.Cluster}");
        p.Session.Teleport(to, $"abyss:{map.Cluster}:{kind}");
    }

    /// <summary>Every tick: the deliveries and the chest exit channels due end; those of a gone, moved or knocked-down player are cancelled.</summary>
    private void UpdateChannels()
    {
        foreach (var (p, ch) in _deliveries.ToList())
        {
            if (p.Map != ch.Map || p.Session.Player != p) _deliveries.Remove(p);
            else if (p.Combat.Down is not null) CancelDeliver(p, "knocked down");
            else if (!ch.Map.Objects.ContainsKey(ch.Target.Id)) CancelDeliver(p, "the target is gone");
            else if (world.Carriables.Of(p) is null) CancelDeliver(p, "carries nothing any more");
            else if (world.Clock.Now >= ch.Due) FinishDeliver(p, ch);
        }
        foreach (var (p, ch) in _exiting.ToList())
        {
            if (p.Map != ch.Map || p.Session.Player != p) _exiting.Remove(p);
            else if (p.Combat.Down is not null) CancelExit(p, "knocked down");
            else if (!ch.Map.Objects.ContainsKey(ch.Target.Id)) CancelExit(p, "the exit is gone");
            else if (Vector2.Distance(p.PositionAt(DateTime.UtcNow), ch.From) > world.DungeonSettings.ExitCancelDistance) CancelExit(p, "moved");
            else if (world.Clock.Now >= ch.Due)
            {
                _exiting.Remove(p);
                p.SendAround(new ExitEnterFinishedEvent { ddn = p.Id, b5v = ch.Target.Id });
                Leave(p, ch.Map, "chest exit");
            }
        }
    }

    // ---- a floor's timers ----

    /// <summary>
    /// Every tick for a live floor's map: the treasures and keys due, the opened chests to take off, the soul exits to close and the players stepping into
    /// an open one, the chest exit's end, the shutdown damage and stacks.
    /// </summary>
    internal void UpdateFloor(AbyssInstance instance, Map map, TimeSpan now)
    {
        var floor = instance.Floor;
        foreach (var t in floor.Treasures.Where(t => now >= t.Due).ToList())
        {
            floor.Treasures.Remove(t);
            PlaceTreasure(instance, map, t);
        }
        foreach (var k in floor.Keys.Where(k => now >= k.Due).ToList())
        {
            floor.Keys.Remove(k);
            DropKeys(instance, map, k.Spawn);
        }
        foreach (var (chest, due) in floor.Despawns.Where(d => now >= d.Value).ToList())
        {
            floor.Despawns.Remove(chest);
            if (chest.Map == map && map.Objects.ContainsKey(chest.Id)) map.RemoveObject(chest);
        }
        foreach (var (exit, until) in floor.OpenSoulExits.ToList())
        {
            if (now >= until)
            {
                floor.OpenSoulExits.Remove(exit);
                SetSoulExit(map, exit, open: false, world.GameNow);
                continue;
            }
            foreach (var p in map.Players.Values.ToList())
                if (p.Combat.Down is null && p.Session.Status == Network.SessionStatus.InWorld && p.Session.Player == p
                    && Transfers.InSquare(exit.Position, exit.Size, p.PositionAt(DateTime.UtcNow), 0))
                    Leave(p, map, "soul exit");
        }
        if (floor.ChestExit is { } ce && now >= ce.Until)
        {
            floor.ChestExit = null;
            if (map.Objects.ContainsKey(ce.Exit.Id)) map.RemoveObject(ce.Exit);
        }
        if (Data is not { } data || now < instance.Created + TimeSpan.FromSeconds(instance.Map.ShutdownDamageSeconds)) return;
        if (!floor.Burning)
        {
            floor.Burning = true;
            floor.NextStack = now;
            Log.Info("world", $"{instance}: the shutdown damage begins ({data.ShutdownDamageSpell}, {data.ShutdownStackSpell} every {data.ShutdownSpellInterval:0} s)");
            foreach (var p in map.Players.Values) Pvp.ApplySpell(p, data.ShutdownDamageSpell, world.GameNow);
        }
        if (now >= floor.NextStack && floor.Stacks < StackCap(data))
        {
            floor.Stacks++;
            floor.NextStack = now + TimeSpan.FromSeconds(Math.Max(1, data.ShutdownSpellInterval));
            foreach (var p in map.Players.Values) Pvp.ApplySpell(p, data.ShutdownStackSpell, world.GameNow);
        }
    }

    /// <summary>The stack spell's maxcharges (HELLDUNGEON_STACK 2, SpellTemplate.StackLimit): no stack is given beyond it.</summary>
    private int StackCap(HellDungeonData data) => world.Spells?.Template(data.ShutdownStackSpell) is { } s && s.StackLimit > 0 ? s.StackLimit : 2;

    /// <summary>A player joining a burning floor (a relog) gets the damage spell and the stacks given so far.</summary>
    private void ShutdownSpellsOn(Player p, AbyssInstance instance)
    {
        if (!instance.Floor.Burning || Data is not { } data) return;
        Pvp.ApplySpell(p, data.ShutdownDamageSpell, world.GameNow);
        for (var i = 0; i < instance.Floor.Stacks; i++) Pvp.ApplySpell(p, data.ShutdownStackSpell, world.GameNow);
    }

    /// <summary>Out of the Depths: the shutdown spells end (persistsafterclusterchange false, which the effects do not read themselves).</summary>
    private void EndShutdownSpells(Player p)
    {
        if (p.Effects.Count == 0) return;
        var (stack, damage) = (Data?.ShutdownStackSpell ?? "HELLDUNGEON_STACK", Data?.ShutdownDamageSpell ?? "HELLDUNGEON_DAMAGE");
        if (!SpellEffects.Remove(world, p, s => s.Spell.Name == stack || s.Spell.Name == damage)) return;
        SpellEffects.Send(world, p);
        SpellEffects.Refresh(world, p);
    }

    /// <summary>A treasure due: its spawnpoint's chest, Unlocked, with its PvP circle and listing (as the Mists' treasures).</summary>
    private void PlaceTreasure(AbyssInstance instance, Map map, AbyssTreasure t)
    {
        if (world.Clusters?.LootChestsIfLoaded is not { } chests || !chests.Spawnpoints.TryGetValue(t.Spawnpoint, out var behaviour))
        {
            Combat.LogOnce("abyss-treasure:" + t.Spawnpoint, $"abyssal depths treasure {t.Spawnpoint} is not in lootchests.xml: not spawned");
            return;
        }
        var point = new LootChestSpawn
        {
            Key = new SpawnKey(map.Cluster, "abyss-treasure", map.CustomSpawns++), Tile = "", Position = t.At, Direction = 0,
            Component = new XElement("lootchestspawnpoint", new XAttribute("spawnbehaviour", t.Spawnpoint)), SpawnBehaviour = t.Spawnpoint, Behaviour = behaviour,
        };
        if (world.Dungeons.MakeChest(map, point, chests, state: 6, lootTier: instance.Tier) is not { } chest) return;
        world.TreasureCoffers.Contest(map, chest, t.Subtype);
        map.AddObject(chest);
        Log.Info("world", $"{instance}: treasure {t.Subtype} {chest}");
    }

    /// <summary>A key spawn due: its keyamount keys on distinct helldungeonkeyspawn markers, those at least spawnminimumdistance from the key chest first.</summary>
    private void DropKeys(AbyssInstance instance, Map map, HellDungeonKeySpawn spawn)
    {
        if (CarryData?.Carriable(HellDungeonData.KeyCarriable) is not { } key)
        {
            Combat.LogOnce("abyss-key", $"carriables.xml has no {HellDungeonData.KeyCarriable}: no keys in the Abyssal Depths");
            return;
        }
        if (instance.Floor.KeyChest is not { } chest)
        {
            Log.Info("world", $"{instance}: no key chest on this floor, no keys");
            return;
        }
        var taken = map.Objects.Values.OfType<CarriableDrop>().Where(d => d.Type == key).Select(d => d.Position).ToHashSet();
        var spots = instance.Template.MistsSpots.Where(s => s.Kind == "helldungeonkeyspawn").Select(s => s.Position).Distinct().Where(s => !taken.Contains(s)).ToList();
        if (spots.Count == 0)
        {
            Log.Warn("world", $"{instance}: no free helldungeonkeyspawn marker, {spawn.Amount} key(s) not placed");
            return;
        }
        var far = spots.Where(s => Vector2.Distance(s, chest.Position) >= spawn.MinDistance).OrderBy(_ => map.Random.Next()).ToList();
        var order = far.Concat(spots.Except(far).OrderByDescending(s => Vector2.Distance(s, chest.Position))).Take(spawn.Amount).ToList();
        foreach (var at in order) world.Carriables.Drop(map, key, 0, at);
        foreach (var p in map.Players.Values) Expeditions.Tell(p, order.Count == 1 ? "A key to the vault has appeared in the Depths." : $"{order.Count} keys to the vault have appeared in the Depths.");
        Log.Info("world", string.Create(CultureInfo.InvariantCulture,
            $"{instance}: {order.Count} key(s) at {string.Join(", ", order.Select(s => $"({s.X:0}, {s.Y:0}) {Vector2.Distance(s, chest.Position):0} m from the vault"))}"));
    }
}
