using System.Text.Json.Serialization;
using AlbionLocal.Server.Entities;

namespace AlbionLocal.Server.Game;

/// <summary>The rights of accessrights.xml AccessRightsContainers a guild vault tab asks for (PICKUP and GIVEUP belong to furniture).</summary>
public enum VaultRight { Inspect, Put, Remove, Change }

/// <summary>One line of a tab's access list (AccessStatus 209 keys 4-6): the group key ("@P_&lt;character&gt;", "@G_&lt;guild&gt;", "@A_&lt;alliance&gt;",
/// "@T_&lt;guild&gt;_&lt;tag&gt;", "@_Guild", "@_Everyone"), its role (coowner, user, supplier, blacklist) and the text the client shows for it.</summary>
public sealed record VaultAccess(string Group, string Role, string Name);

/// <summary>
/// A tab of a guild's vault (analysis/work/guild-vault/SPEC.md §1; schema v57 guild_vault_tabs): the Guid the client gave it, its guild, the
/// vault location (the guild island's or the hideout's instance id; for a recovery tab the city bank's), its look, who may use it and whether
/// its item moves are logged. One <see cref="Container"/> for everybody who opens it, made at the first opening.
/// </summary>
public sealed class GuildVaultTab
{
    public Guid Id { get; init; }

    public Guid Guild { get; init; }

    public string Location { get; set; } = "";

    /// <summary>Its place among the tabs of its location (the purchase order).</summary>
    public int Position { get; init; }

    public string Name { get; set; } = "";

    public string Icon { get; set; } = "";

    public int Colour { get; set; }

    /// <summary>AccessRights Preset: 0 closed, 1 private (the guild), 2 public, 3 custom (<see cref="Access"/>).</summary>
    public int Preset { get; set; } = 1;

    public List<VaultAccess> Access { get; set; } = [];

    /// <summary>Whether item moves are written to the chest log (SetSavingChestLogsFlag 441).</summary>
    public bool Logging { get; set; }

    /// <summary>Set when its hideout is gone: a recovery vault tab of the guild (RecoveryVaultGuildInfo 415).</summary>
    public RecoveryTab? Recovery { get; set; }

    /// <summary>Deleted by its guild: the row stays until the next start, in case the save of who emptied it never came.</summary>
    public bool Deleted { get; set; }

    /// <summary>The items as last written, by slot; up to date with <see cref="Container"/> after every change.</summary>
    [JsonIgnore] public List<InventoryItem?> Items { get; set; } = [];

    /// <summary>Counts the changes of <see cref="Items"/>: an older one never replaces a newer one in the database.</summary>
    [JsonIgnore] public long Revision { get; set; }

    /// <summary>The live items; null until somebody opened the tab.</summary>
    [JsonIgnore] public Container? Container { get; set; }

    /// <summary>What the viewers and the log were told last, by slot.</summary>
    [JsonIgnore] public VaultSlot?[] Shown { get; set; } = [];

    /// <summary>The characters whose saves may still wait with an earlier change of this tab (<see cref="Persistence.SaveScheduler.SaveTogether"/>).</summary>
    [JsonIgnore] public HashSet<Guid> Changers { get; } = [];

    [JsonIgnore] public bool Empty => Items.All(i => i is null);
}

/// <summary>An occupied slot as the viewers know it.</summary>
public sealed record VaultSlot(long Id, string Type, int Quality, int Count);

/// <summary>
/// The items of a guild vault tab after a change by a character, saved in the same transaction as that character
/// (<see cref="Character.GuildVaults"/>): a crash keeps both sides of a move or neither.
/// </summary>
public sealed record GuildVaultItems(Guid Tab, long Revision, IReadOnlyList<InventoryItem?> Items);

/// <summary>A row of a tab's chest log (GetChestLogs 157): who, what, how many (positive put in, negative taken out), when (UTC ticks).</summary>
public sealed record ChestLogEntry(string Player, string Item, int Quality, int Amount, long At);

/// <summary>A row of a tab's access-right log (GetAccessRightLogs 158): who changed whom from which role to which, and the presets before and after.</summary>
public sealed record AccessLogEntry(string Player, string Group, string Name, string OldRole, string NewRole, int OldPreset, int NewPreset, long At);
