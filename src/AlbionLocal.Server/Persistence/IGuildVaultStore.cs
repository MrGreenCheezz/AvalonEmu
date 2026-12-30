using AlbionLocal.Server.Game;

namespace AlbionLocal.Server.Persistence;

/// <summary>
/// The guild vaults (analysis/work/guild-vault/SPEC.md §5; schema v57): the tabs, their chest logs and access-right logs, every row going with
/// its guild. The items of a tab are not written here but with the character that moved them (<see cref="Character.GuildVaults"/>).
/// </summary>
public interface IGuildVaultStore
{
    IReadOnlyList<GuildVaultTab> LoadVaultTabs();

    /// <summary>The tab without its items: a new row starts empty, an existing one keeps them.</summary>
    void SaveVaultTab(GuildVaultTab tab);

    void DeleteVaultTab(Guid tab);

    void AddChestLogs(Guid tab, IReadOnlyList<ChestLogEntry> rows);

    /// <summary>The page of a tab's rows since <paramref name="since"/> (UTC ticks), newest first; <paramref name="moves"/> 1 = deposits, 2 = withdrawals, else both.</summary>
    IReadOnlyList<ChestLogEntry> ChestLogs(Guid tab, long since, int moves, string player, int offset, int count);

    void AddAccessLogs(Guid tab, IReadOnlyList<AccessLogEntry> rows);

    IReadOnlyList<AccessLogEntry> AccessLogs(Guid tab, long since, string player, int offset, int count);

    /// <summary>Drops the rows of both logs older than <paramref name="before"/> (UTC ticks); returns how many.</summary>
    int PurgeVaultLogs(long before);
}
