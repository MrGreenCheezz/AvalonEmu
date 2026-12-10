using System.Globalization;
using System.Numerics;
using System.Xml.Linq;
using AlbionLocal.Photon;
using AlbionLocal.Server.Data;
using AlbionLocal.Server.Entities;
using AlbionLocal.Server.Game;
using AlbionLocal.Server.Protocol;

namespace AlbionLocal.Server.Systems;

/// <summary>
/// Mists caged wisps. A WISPS treasure roll places a faction cage at a camp; living mobs nearby keep it Protected.
/// Once the guards are gone it is Closed and SimpleAction.OpenMistsWispCage (3) can be channelled for the duration in
/// cagedobjects.xml. Completion moves it to Open and awards PVPCHALLENGE_MISTS_CAGED_WISP once.
/// </summary>
public sealed partial class Mists
{
    public const byte OpenCagedWispAction = 3;
    public const float CagedWispReach = 6;
    public const float CagedWispGuardRadius = 15;

    private sealed record PendingCage(MistsCagedWispObject Cage, byte Counter, bool Flag, TimeSpan Due);

    private readonly Dictionary<Player, PendingCage> _pendingCages = [];

    /// <summary>Places a caged wisp near <paramref name="at"/>; the definition defaults to the zone's faction.</summary>
    public MistsCagedWispObject? SpawnCagedWisp(MistsZone zone, Map map, Vector2 at, string? name = null)
    {
        if (world.Clusters is not { } store)
        {
            Combat.LogOnce("mists-caged-wisp:data", "cagedobjects.bin cannot be read: no caged wisps");
            return null;
        }
        CagedObjectData.Definition? definition;
        try { definition = name is null ? store.CagedObjects.FindCagedWisp(zone.Build.Faction) : store.CagedObjects.Find(name); }
        catch (Exception e) when (e is InvalidDataException or IOException)
        {
            Combat.LogOnce("mists-caged-wisp:data", $"cagedobjects.bin cannot be read ({e.Message}): no caged wisps");
            return null;
        }
        if (definition is null)
        {
            Combat.LogOnce("mists-caged-wisp:" + name, $"caged wisp {name ?? zone.Build.Faction} is not in cagedobjects.bin");
            return null;
        }

        var spawn = new MistsSpot
        {
            Key = new SpawnKey(map.Cluster, "mists-caged-wisp", map.CustomSpawns++), Tile = "CAGED_WISP",
            Position = at, Direction = (float)(map.Random.NextDouble() * 360),
            Component = new XElement("cagedwisp", new XAttribute("uniquename", definition.Name)), Kind = "cagedwisp",
        };
        var state = Guards(map, at).Count > 0 ? CagedObjectState.Protected : CagedObjectState.Closed;
        var cage = new MistsCagedWispObject(world.ObjectIds.Next(), spawn, definition, state);
        map.AddObject(cage);
        Log.Info("world", $"{zone}: caged wisp {definition.Name} at ({at.X:0.#}, {at.Y:0.#}), {state}");
        return cage;
    }

    /// <summary>Starts DoSimpleActionStart(3) for a closed caged wisp within reach and without living guards.</summary>
    public DoSimpleActionStartResponse StartCagedWisp(Player p, DoSimpleActionStartRequest req)
    {
        var answer = new DoSimpleActionStartResponse { aq0 = req.jt, aq1 = req.ju, Extra = { [0] = req.jt } };
        var why = CheckCagedWisp(p, req.jv, out var cage);
        if (why is not null)
        {
            answer.ReturnCode = 1;
            Expeditions.Tell(p, Settings.Text("CagedWispRefused", ("why", why)));
            Log.Info("world", $"'{p.Character.Name}' caged wisp #{req.jv} refused: {why}");
            return answer;
        }

        var now = world.GameNow;
        var span = TimeSpan.FromSeconds(Math.Max(0.1, cage!.Definition.OpenDurationSeconds));
        var end = now + SpellCasts.Seconds(span.TotalSeconds);
        _pendingCages[p] = new PendingCage(cage, req.jt, req.jw, world.Now + span);
        answer.aq2 = end;
        p.SendAround(new DoSimpleActionStartEvent
        {
            ddn = p.Id, b3o = now, b3p = end, b3q = OpenCagedWispAction, b3r = req.jt, b3s = cage.Id,
            Extra = new() { [4] = req.jt },
        });
        Log.Info("world", $"'{p.Character.Name}' opens {cage} ({span.TotalSeconds:0.#} s)");
        return answer;
    }

    /// <summary>Cancels a caged-wisp channel and sends DoSimpleActionCancel (493).</summary>
    public bool CancelCagedWisp(Player p, byte counter)
    {
        if (!_pendingCages.TryGetValue(p, out var pending) || pending.Counter != counter) return false;
        DropCage(p, pending, "cancelled");
        return true;
    }

    /// <summary>Drops channels belonging to a map that is closing.</summary>
    public void CagedWispsClosed(Map map)
    {
        foreach (var (p, pending) in _pendingCages.Where(kv => kv.Value.Cage.Map == map).ToList())
        {
            _pendingCages.Remove(p);
            if (p.Map == map) p.SendAround(new DoSimpleActionCancelEvent
            {
                ddn = p.Id, b3j = pending.Counter, Extra = new() { [1] = pending.Counter },
            });
        }
    }

    /// <summary>Transitions Protected cages after their guards die and finishes due channels.</summary>
    private void UpdateCagedWisps(Map map, TimeSpan now)
    {
        foreach (var cage in map.Objects.Values.OfType<MistsCagedWispObject>())
        {
            if (cage.State != CagedObjectState.Protected || Guards(map, cage.Position).Count > 0) continue;
            SetCageState(map, cage, CagedObjectState.Closed);
        }

        if (_pendingCages.Count == 0) return;
        foreach (var (p, pending) in _pendingCages.ToList())
        {
            var cage = pending.Cage;
            if (p.Map != map || cage.Map != map || !map.Objects.ContainsKey(cage.Id))
            {
                _pendingCages.Remove(p);
                continue;
            }
            if (p.Combat.Down is not null) DropCage(p, pending, "broken (knocked down)");
            else if (Vector2.Distance(p.PositionAt(DateTime.UtcNow), cage.Position) > CagedWispReach + 2) DropCage(p, pending, "broken (moved away)");
            else if (Guards(map, cage.Position).Count > 0) DropCage(p, pending, "broken (guards returned)");
            else if (now >= pending.Due) FinishCage(p, pending);
        }
    }

    private string? CheckCagedWisp(Player p, long id, out MistsCagedWispObject? cage)
    {
        cage = null;
        if (p.Map is not { } map || !map.Objects.TryGetValue(id, out var o) || o is not MistsCagedWispObject found)
            return $"no caged wisp #{id} here";
        cage = found;
        if (found.State == CagedObjectState.Open) return "it is open already";
        if (p.Combat.Down is { } down) return $"knocked down ({down.Kind})";
        if (_pendingCages.ContainsKey(p)) return "an action is under way";
        if (_pendingCages.Values.Any(x => x.Cage == found)) return "another player is opening it";
        if (Vector2.Distance(p.PositionAt(DateTime.UtcNow), found.Position) > CagedWispReach) return "out of reach";
        if (Guards(map, found.Position).Count > 0)
        {
            SetCageState(map, found, CagedObjectState.Protected);
            return "its guards still stand";
        }
        if (found.State == CagedObjectState.Protected) SetCageState(map, found, CagedObjectState.Closed);
        return null;
    }

    private void FinishCage(Player p, PendingCage pending)
    {
        _pendingCages.Remove(p);
        var cage = pending.Cage;
        if (cage.Map is not { } map) return;
        SetCageState(map, cage, CagedObjectState.Open);
        p.SendAround(new DoSimpleActionFinishedEvent
        {
            ddn = p.Id, b3k = pending.Counter, b3l = OpenCagedWispAction, b3m = cage.Id, b3n = pending.Flag,
            Extra = new() { [1] = pending.Counter },
        });
        Expeditions.Tell(p, Settings.Text("CagedWispOpened"));
        AwardCagedWisp(p, map, cage.Definition);
        Log.Info("world", $"'{p.Character.Name}' freed {cage}");
    }

    private void AwardCagedWisp(Player p, Map map, CagedObjectData.Definition definition)
    {
        CagedObjectData.ChallengeObjective? objective;
        try { objective = world.Clusters?.CagedObjects.ObjectiveFor(definition, map.Template?.DangerType); }
        catch (Exception e) when (e is InvalidDataException or IOException)
        {
            Combat.LogOnce("mists-caged-wisp:objective", $"pvpchallenge.bin cannot be read ({e.Message}): no caged-wisp reward");
            return;
        }
        if (objective is null)
        {
            Combat.LogOnce("mists-caged-wisp:reward", $"{definition.Name} names no PvP challenge objective");
            return;
        }
        AwardObjective(p, map, objective, definition.Name);
    }

    private void AwardObjective(Player p, Map map, CagedObjectData.ChallengeObjective objective, string source)
    {
        var fame = Rates.ScaleFame(Combat.Fame(objective.PveKillFame, 1, objective.MinDivisor).Gain, world.Rates.Fame * world.Rates.CombatFame);
        if (fame > 0)
            Destiny.Award(p, fame, Destiny.Kill(p, objective.PveKillFameTier));
        var standing = (long)Math.Round(objective.StandingReward("mistcity") * 10000);
        GainStanding(p, standing);
        var favor = (long)Math.Round(objective.Favor * 10000);
        if (favor > 0)
        {
            p.Character.MistFavor += favor;
            world.Saves.MarkChanged(p.Character);
            if (world.Factions.Data is { } factions && factions.CurrencyIndex.TryGetValue("FAVOR", out var index))
                p.Session.Send(new UpdateCurrencyEvent { d2x = index, d2y = favor, d24 = p.Character.MistFavor });
        }
        if (objective.Might > 0)
            Conqueror.Add(p, objective.PersonalType, objective.PersonalType, objective.Might * 10000);
        Log.Info("world", string.Create(CultureInfo.InvariantCulture,
            $"'{p.Character.Name}': {source} reward {objective.Name}, fame {fame / 10000.0:0.####}, Brecilien standing {standing / 10000.0:0.#}, favor {favor / 10000.0:0.###}"));
    }

    private void DropCage(Player p, PendingCage pending, string why)
    {
        _pendingCages.Remove(p);
        p.SendAround(new DoSimpleActionCancelEvent
        {
            ddn = p.Id, b3j = pending.Counter, Extra = new() { [1] = pending.Counter },
        });
        Log.Info("world", $"'{p.Character.Name}' caged-wisp action {why}");
    }

    private static List<Mob> Guards(Map map, Vector2 at) =>
        [.. map.Objects.Values.OfType<Mob>().Where(m => !m.Dead && !m.Removed
            && Vector2.Distance(m.Position, at) <= CagedWispGuardRadius)];

    private static void SetCageState(Map map, MistsCagedWispObject cage, CagedObjectState state)
    {
        if (cage.State == state) return;
        cage.State = state;
        if (cage.Map == map) map.SendToObservers(cage, cage.BuildState());
    }
}
