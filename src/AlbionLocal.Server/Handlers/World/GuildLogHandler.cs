using AlbionLocal.Photon;
using AlbionLocal.Server.Protocol;

namespace AlbionLocal.Server.Network;

/// <summary>
/// The guild window's logs (analysis/work/stageR/guild/SPEC.md §3; the rows in Systems/Guilds.Logs.cs): the history logs of the account
/// and the members (GetGuildAccountLogs 159 page by page, GetGuildAccountLogsLargeAmount 160 all at once as GuildAccountLogEvent 418), and
/// the chest and access-right logs of the guild vault tabs (analysis/work/guild-vault/SPEC.md §4, Systems/GuildVaults.cs); empty for anything else.
/// </summary>
public sealed partial class WorldSession
{
    /// <summary>
    /// GetGuildAccountLogs (op 159, tq {0 guild, 1 LogType, 2 offset, 3 count, 4 EventFilter, 5 AmountFilter, 6 text, 7 days}): afj with the
    /// matching rows of the page, newest first; empty arrays for another guild (the official answer of an empty log had the five keys).
    /// </summary>
    [Handles(OperationCodes.GetGuildAccountLogs, Status = SessionStatus.InWorld)]
    private AlbionResponse? GetGuildAccountLogs(GetGuildAccountLogsRequest req)
    {
        if (Player is not { } player) return null;
        var rows = world.Guilds.Logs(player, req.mv, req.mw, req.mz, req.m0, req.m1, req.m2) ?? [];
        return Systems.Guilds.LogPage(rows, req.mx, req.my);
    }

    /// <summary>
    /// GetGuildAccountLogsLargeAmount (op 160, tr as 159; no response class): the client's "copy to clipboard" of a long log gets every
    /// matching row as one GuildAccountLogEvent 418 (nothing when there is none).
    /// </summary>
    [Handles(OperationCodes.GetGuildAccountLogsLargeAmount, Status = SessionStatus.InWorld)]
    private AlbionResponse? GetGuildAccountLogsLargeAmount(GetGuildAccountLogsLargeAmountRequest req)
    {
        if (Player is not { } player) return null;
        var rows = world.Guilds.Logs(player, req.m3, req.m4, req.m7, req.m8, req.m9, req.na) ?? [];
        if (Systems.Guilds.LogEvent(rows) is { } e) SendEvent(e);
        return null;
    }

    /// <summary>
    /// GetChestLogs (op 157, tf {0 the container, 1 the tab, 2 offset, 3 count, 4 all / deposits / withdrawals, 5 player text, 6 days}): ae6 {0 players,
    /// 1 item types, 2 qualities, 3 amounts, 4 times, 5 ""} newest first; 6281 without VIEW_CHEST_LOGS; empty for a chest that keeps no log.
    /// </summary>
    [Handles(OperationCodes.GetChestLogs, Status = SessionStatus.InWorld)]
    private AlbionResponse? GetChestLogs(GetChestLogsRequest req)
    {
        if (Player is not { } player || world.GuildVaults.ChestLogs(player, req.mh, req.mi, req.ml, req.mm, req.mn, req.mj, req.mk) is not { } log)
            return new GetChestLogsResponse().FillEmpty();
        var rows = log.Rows;
        return new GetChestLogsResponse
        {
            ReturnCode = log.Code,
            as3 = [.. rows.Select(r => r.Player)], as4 = [.. rows.Select(r => world.Items.Find(r.Item)?.Index ?? (short)0)], as5 = [.. rows.Select(r => (byte)r.Quality)],
            as6 = [.. rows.Select(r => r.Amount)], as7 = [.. rows.Select(r => r.At)], as8 = [.. rows.Select(_ => "")],
        };
    }

    /// <summary>
    /// GetAccessRightLogs (op 158, s9 {0 the building, 1 bool, 2 the tab, 3 offset, 4 count, 5 player text, 6 days}): ae1 {0 who, 1 the group, 2 its
    /// name, 3 old role, 4 new role, 5 old preset, 6 new preset, 7 times} of a guild vault tab; empty for anything else and without the right.
    /// </summary>
    [Handles(OperationCodes.GetAccessRightLogs, Status = SessionStatus.InWorld)]
    private AlbionResponse? GetAccessRightLogs(GetAccessRightLogsRequest req)
    {
        if (Player is not { } player || world.GuildVaults.AccessLogs(player, req.l5, req.l8, req.l9, req.l6, req.l7) is not { } rows)
            return new GetAccessRightLogsResponse().FillEmpty();
        return new GetAccessRightLogsResponse
        {
            ar0 = [.. rows.Select(r => r.Player)], ar1 = [.. rows.Select(r => r.Group)], ar2 = [.. rows.Select(r => r.Name)], ar3 = [.. rows.Select(r => r.OldRole)],
            ar4 = [.. rows.Select(r => r.NewRole)], ar5 = [.. rows.Select(r => r.OldPreset)], ar6 = [.. rows.Select(r => r.NewPreset)], ar7 = [.. rows.Select(r => r.At)],
        };
    }

    /// <summary>SetSavingChestLogsFlag (op 441, aba {0 the container, 1 the tab, 2 on}; no response class): the log of a guild vault tab on or off.</summary>
    [Handles(OperationCodes.SetSavingChestLogsFlag, Status = SessionStatus.InWorld)]
    private AlbionResponse? SetSavingChestLogsFlag(SetSavingChestLogsFlagRequest req)
    {
        if (Player is { } player && !world.GuildVaults.SetLogging(player, req.af8, req.af9, req.aga))
            Log.Info(Name, $"SetSavingChestLogsFlag {req.af8}/{req.af9} {req.aga}: no guild vault tab, or no right to change it");
        return null;
    }

    /// <summary>GetSavingChestLogsFlag (op 442, ux {0 the container, 1 the tab}; no response class): the bare rc 17681 = moves are logged, 0 = not.</summary>
    [Handles(OperationCodes.GetSavingChestLogsFlag, Status = SessionStatus.InWorld)]
    private AlbionResponse? GetSavingChestLogsFlag(GetSavingChestLogsFlagRequest req) =>
        new GenericResponse { ReturnCode = world.GuildVaults.Logging(req.ow, req.ox) ? Systems.GuildVaults.LoggingOn : (short)0 };
}
