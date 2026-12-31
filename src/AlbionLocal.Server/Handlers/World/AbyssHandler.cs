using System.Numerics;
using AlbionLocal.Photon;
using AlbionLocal.Server.Entities;
using AlbionLocal.Server.Protocol;
using AlbionLocal.Server.Systems;

namespace AlbionLocal.Server.Network;

/// <summary>
/// The Abyssal Depths (analysis/work/stageR/abyss/SPEC.md, "SPEC" here; Systems/AbyssalDepths): the Hell Den entrance's op 532 and the floors' exits.
/// </summary>
public sealed partial class WorldSession
{
    /// <summary>
    /// HellDungeonUseStaticEntrance (op 532, vq) {0 GameTimeStamp, 1 the entrance (638), 2 the mode's id}: sent by the entrance window's Join
    /// (HellDungeonEntranceGui.OnClickJoin 0x18105DE80 → cnz.af(bum, Action) → c32.j) once the client's own checks pass. Accepted → a bare RC 0
    /// (OnRegisterResponse ignores it) and the way in follows (Systems/AbyssalDepths.Update); refused → ajj {0 blocked until, 1 closed until} with the
    /// code the window shows (21280-21287, SPEC §2.2).
    /// </summary>
    [Handles(OperationCodes.HellDungeonUseStaticEntrance, Status = SessionStatus.InWorld)]
    private AlbionResponse? HellDungeonUseStaticEntrance(HellDungeonUseStaticEntranceRequest req)
    {
        if (Player is not { } player) return null;
        var (code, blocked, closed, why) = world.Abyss.Use(player, req.pz, req.p0);
        if (code == 0) return new HellDungeonUseStaticEntranceResponse();
        Log.Info(Name, $"'{player.Character.Name}' abyssal depths entrance {req.pz} (mode {req.p0}) refused, {code}: {why}");
        return new HellDungeonUseStaticEntranceResponse { ReturnCode = code, bnm = blocked, bnn = closed };
    }

    /// <summary>How early an upward exit is taken: the client opens it at the stamp by its own estimate of the server's clock [assume].</summary>
    private static readonly TimeSpan ExitClockTolerance = TimeSpan.FromSeconds(1);

    /// <summary>
    /// ChangeCluster {0: an Abyssal Depths exit} (the views' EnterExit, SPEC §2.3): in its square and up, then the upward exit (from the floor's
    /// ExitsOpenAt on) out to the way back ({0: the Hell Den}), an Open downward exit into the next floor ({0 id, 3 a9c, 4 clustertype, 5 tier}; a floor not built yet is answered once
    /// it is, with the kept request id). False = not such an exit.
    /// </summary>
    private bool AbyssChange(Player player, ChangeClusterRequest req, out ChangeClusterResponse? response)
    {
        response = null;
        if (player.Map is not { } map || !map.Objects.TryGetValue(req.ee, out var o)) return false;
        if (player.Combat.Down is { } down)
        {
            response = Refuse(player, req.ee, ChangeClusterRefusal.NotNearAnExit, $"knocked down ({down.Kind})");
            return true;
        }
        if (o is AbyssChestExit chestExit)
        {
            if (Reach(player, map, chestExit.Position, new Vector2(world.DungeonSettings.MinSquare), chestExit.Kind) is { } chestRefused)
            {
                response = Refuse(player, req.ee, chestRefused.Code, chestRefused.Why);
                return true;
            }
            var chestTo = world.Abyss.Out(player, world.Abyss.Find(map.Cluster));
            Commit(player, chestTo, $"abyss:{map.Cluster}:chest-exit");
            response = new ChangeClusterResponse { anu = chestTo.Cluster };
            return true;
        }
        if (o is not AbyssExit exit) return false;
        if (Reach(player, map, exit.Position, Vector2.Max(exit.Size, new Vector2(world.DungeonSettings.MinSquare)), exit.Kind) is { } refused)
        {
            response = Refuse(player, req.ee, refused.Code, refused.Why);
            return true;
        }
        var abyss = world.Abyss;
        var from = abyss.Find(map.Cluster);
        if (exit.Upward && from is not null && world.Clock.Now + ExitClockTolerance < from.ExitsOpenAt)
        {
            response = Refuse(player, req.ee, ChangeClusterRefusal.ExitNotConnected, $"the exits open in {(from.ExitsOpenAt - world.Clock.Now).TotalSeconds:0} s");
            return true;
        }
        if (exit.Upward || from is null || exit.ExitKind == AbyssExit.SoulExitKind && exit.State == 0) // stageR abyss: a soul exit a soul opened leads out too
        {
            var to = abyss.Out(player, from);
            Commit(player, to, $"abyss:{map.Cluster}:up");
            response = new ChangeClusterResponse { anu = to.Cluster };
            return true;
        }
        if (exit.ExitKind == "helldungeosoulexit")
        {
            if (exit.State != 0 || world.GameNow < exit.Stamp)
            {
                response = Refuse(player, req.ee, ChangeClusterRefusal.ExitNotConnected, "the soul exit is closed");
                return true;
            }
            var soulTo = abyss.Out(player, from);
            Commit(player, soulTo, $"abyss:{map.Cluster}:soul-exit");
            response = new ChangeClusterResponse { anu = soulTo.Cluster };
            return true;
        }
        if (!exit.Downward || exit.State != (int)AbyssDownwardState.Open)
        {
            response = Refuse(player, req.ee, ChangeClusterRefusal.ExitNotConnected, $"the {exit.ExitKind} is {(AbyssDownwardState)exit.State}");
            return true;
        }
        if (abyss.NextFloor(player, from) is not { } team)
        {
            response = Refuse(player, req.ee, ChangeClusterRefusal.ExitNotConnected, $"{from.Mode.MapSet} has no floor {from.Level + 2}");
            return true;
        }
        if (team.Instance is { } ready)
        {
            response = Down(player, ready, team);
            return true;
        }
        var build = team.Pending!;
        var pending = new PendingChange(player, map, exit.Id, RequestId, RequestEncrypted);
        _changing = pending;
        Log.Info(Name, $"'{player.Character.Name}' takes a downward exit of {from}: building the next floor, the answer follows");
        build.Task.ContinueWith(t => world.Post(() =>
        {
            if (_changing != pending || _closed || Status != SessionStatus.InWorld || Player != pending.Player || pending.Player.Map != pending.Map)
            {
                if (_changing == pending) _changing = null;
                abyss.Withdraw(player, team); // the floor stands for the rest of the teams, if any (Abyss.Update)
                return;
            }
            _changing = null;
            if (!t.IsCompletedSuccessfully) abyss.Withdraw(player, team);
            var resp = t.IsCompletedSuccessfully ? Down(player, team.Instance ?? abyss.Complete(build), team)
                : Refuse(player, pending.ExitId, ChangeClusterRefusal.ExitNotConnected, $"the next floor was not built: {t.Exception?.InnerException?.Message}");
            SendResponse(OperationCodes.ChangeCluster, resp, pending.RequestId, pending.Encrypted);
        }), TaskScheduler.Default);
        return true;
    }

    /// <summary>Into the next floor: admitted (its team counted in, the way back kept), committed, answered {0 id, 3 a9c, 4 clustertype, 5 tier}.</summary>
    private ChangeClusterResponse Down(Player player, AbyssInstance next, AbyssTeam team)
    {
        var to = world.Abyss.Admit(player, next, team, back: null);
        Commit(player, to, $"abyss:{next.Id}:down");
        return new ChangeClusterResponse { anu = next.Id, anx = next.Bytes, any = next.Mode.ClusterType, anz = next.Tier };
    }
}
