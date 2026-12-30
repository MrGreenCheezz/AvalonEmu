using System.Text.Json;
using AlbionLocal.Server.Game;
using Microsoft.Data.Sqlite;

namespace AlbionLocal.Server.Persistence;

/// <summary><see cref="IGuildVaultStore"/> in the character database (schema v57), and the guilds' access tags (guild_tags, written with their guild).</summary>
public sealed partial class SqliteCharacterRepository : IGuildVaultStore
{
    /// <summary>The guild_tags row of a guild: its tags and the own tags each member holds.</summary>
    private sealed record StoredTags(List<GuildTag> Tags, Dictionary<Guid, List<Guid>> Held);

    private void LoadGuildTags(Dictionary<Guid, Guild> guilds)
    {
        using var select = Command("SELECT guild, data FROM guild_tags", null);
        using var r = select.ExecuteReader();
        while (r.Read())
        {
            if (!guilds.TryGetValue(Guid.Parse(r.GetString(0)), out var g) || JsonSerializer.Deserialize<StoredTags>(r.GetString(1)) is not { } stored) continue;
            if (stored.Tags.All(t => t.Id != g.MasterTag)) continue; // not this guild's tags: it keeps the default ones
            g.AccessTags = stored.Tags;
            foreach (var m in g.Members)
                if (stored.Held.TryGetValue(m.Id, out var held)) m.OwnTags = held;
        }
    }

    private void SaveGuildTags(Guild g, SqliteTransaction tx)
    {
        var stored = new StoredTags(g.AccessTags, g.Members.Where(m => m.OwnTags.Count > 0).ToDictionary(m => m.Id, m => m.OwnTags));
        using var upsert = Command("INSERT INTO guild_tags (guild, data) VALUES ($guild, $data) ON CONFLICT (guild) DO UPDATE SET data = $data", tx,
            ("$guild", g.Id.ToString()), ("$data", JsonSerializer.Serialize(stored)));
        upsert.ExecuteNonQuery();
    }

    public IReadOnlyList<GuildVaultTab> LoadVaultTabs()
    {
        lock (_sync)
        {
            var tabs = new List<GuildVaultTab>();
            using var select = Command("SELECT data, items, revision FROM guild_vault_tabs ORDER BY guild, position, id", null);
            using var r = select.ExecuteReader();
            while (r.Read())
                if (JsonSerializer.Deserialize<GuildVaultTab>(r.GetString(0)) is { } tab)
                {
                    (tab.Items, tab.Revision) = (JsonSerializer.Deserialize<List<InventoryItem?>>(r.GetString(1)) ?? [], r.GetInt64(2));
                    tabs.Add(tab);
                }
            return tabs;
        }
    }

    public void SaveVaultTab(GuildVaultTab tab)
    {
        lock (_sync)
        {
            using var upsert = Command("""
                INSERT INTO guild_vault_tabs (id, guild, position, data, items, revision) VALUES ($id, $guild, $position, $data, '[]', 0)
                ON CONFLICT (id) DO UPDATE SET data = $data
                """, null, ("$id", tab.Id.ToString()), ("$guild", tab.Guild.ToString()), ("$position", tab.Position), ("$data", JsonSerializer.Serialize(tab)));
            upsert.ExecuteNonQuery();
        }
    }

    public void DeleteVaultTab(Guid tab)
    {
        lock (_sync)
        {
            using var delete = Command("DELETE FROM guild_vault_tabs WHERE id = $id", null, ("$id", tab.ToString())); // the logs follow
            delete.ExecuteNonQuery();
        }
    }

    /// <summary>In a character's save transaction: the tabs it changed, unless the row is newer already or gone.</summary>
    private void WriteGuildVaults(Character c, SqliteTransaction tx)
    {
        foreach (var v in c.GuildVaults.Values)
        {
            using var held = Command("SELECT revision FROM guild_vault_tabs WHERE id = $id", tx, ("$id", v.Tab.ToString()));
            if (held.ExecuteScalar() is not long revision || revision >= v.Revision) continue;
            using var update = Command("UPDATE guild_vault_tabs SET items = $items, revision = $revision WHERE id = $id", tx,
                ("$id", v.Tab.ToString()), ("$items", JsonSerializer.Serialize(v.Items)), ("$revision", v.Revision));
            update.ExecuteNonQuery();
        }
    }

    public void AddChestLogs(Guid tab, IReadOnlyList<ChestLogEntry> rows)
    {
        lock (_sync)
        {
            using var tx = Begin();
            foreach (var e in rows)
            {
                using var insert = Command("INSERT INTO guild_chest_logs (tab, player, item, quality, amount, at) VALUES ($tab, $player, $item, $quality, $amount, $at)", tx,
                    ("$tab", tab.ToString()), ("$player", e.Player), ("$item", e.Item), ("$quality", e.Quality), ("$amount", e.Amount), ("$at", e.At));
                insert.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    public IReadOnlyList<ChestLogEntry> ChestLogs(Guid tab, long since, int moves, string player, int offset, int count)
    {
        lock (_sync)
        {
            var rows = new List<ChestLogEntry>();
            using var select = Command("""
                SELECT player, item, quality, amount, at FROM guild_chest_logs
                WHERE tab = $tab AND at >= $since AND ($moves = 0 OR $moves = 1 AND amount > 0 OR $moves = 2 AND amount < 0) AND instr(lower(player), lower($player)) > 0
                ORDER BY at DESC, id DESC LIMIT $count OFFSET $offset
                """, null, ("$tab", tab.ToString()), ("$since", since), ("$moves", moves is 1 or 2 ? moves : 0), ("$player", player), ("$count", count), ("$offset", offset));
            using var r = select.ExecuteReader();
            while (r.Read()) rows.Add(new ChestLogEntry(r.GetString(0), r.GetString(1), r.GetInt32(2), r.GetInt32(3), r.GetInt64(4)));
            return rows;
        }
    }

    public void AddAccessLogs(Guid tab, IReadOnlyList<AccessLogEntry> rows)
    {
        lock (_sync)
        {
            using var tx = Begin();
            foreach (var e in rows)
            {
                using var insert = Command("""
                    INSERT INTO guild_access_logs (tab, player, target, name, old_role, new_role, old_preset, new_preset, at)
                    VALUES ($tab, $player, $target, $name, $oldrole, $newrole, $oldpreset, $newpreset, $at)
                    """, tx, ("$tab", tab.ToString()), ("$player", e.Player), ("$target", e.Group), ("$name", e.Name), ("$oldrole", e.OldRole), ("$newrole", e.NewRole),
                    ("$oldpreset", e.OldPreset), ("$newpreset", e.NewPreset), ("$at", e.At));
                insert.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    public IReadOnlyList<AccessLogEntry> AccessLogs(Guid tab, long since, string player, int offset, int count)
    {
        lock (_sync)
        {
            var rows = new List<AccessLogEntry>();
            using var select = Command("""
                SELECT player, target, name, old_role, new_role, old_preset, new_preset, at FROM guild_access_logs
                WHERE tab = $tab AND at >= $since AND instr(lower(player), lower($player)) > 0 ORDER BY at DESC, id DESC LIMIT $count OFFSET $offset
                """, null, ("$tab", tab.ToString()), ("$since", since), ("$player", player), ("$count", count), ("$offset", offset));
            using var r = select.ExecuteReader();
            while (r.Read())
                rows.Add(new AccessLogEntry(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetInt32(5), r.GetInt32(6), r.GetInt64(7)));
            return rows;
        }
    }

    public int PurgeVaultLogs(long before)
    {
        lock (_sync)
        {
            using var delete = Command("DELETE FROM guild_chest_logs WHERE at < $before", null, ("$before", before));
            using var access = Command("DELETE FROM guild_access_logs WHERE at < $before", null, ("$before", before));
            return delete.ExecuteNonQuery() + access.ExecuteNonQuery();
        }
    }
}
