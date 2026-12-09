using Microsoft.Data.Sqlite;

namespace AlbionLocal.Server.Persistence;

/// <summary><see cref="IRoadStore"/> in the character database (schema v26: road_links, road_slots).</summary>
public sealed partial class SqliteCharacterRepository : IRoadStore
{
    public (IReadOnlyList<RoadLinkRow> Links, IReadOnlyList<RoadSlotRow> Slots) LoadRoads()
    {
        lock (_sync)
        {
            var links = new List<RoadLinkRow>();
            using (var select = Command("""
                       SELECT id, out_cluster, out_path, in_cluster, in_path, type, opened, closes, charges, next_charge, recent_until FROM road_links ORDER BY id
                       """, null))
            using (var r = select.ExecuteReader())
                while (r.Read())
                    links.Add(new RoadLinkRow(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetInt32(5), r.GetInt64(6), r.GetInt64(7),
                        r.GetInt32(8), r.GetInt64(9), r.GetInt64(10)));
            var slots = new List<RoadSlotRow>();
            using (var select = Command("SELECT cluster, path, state, keyword, closes FROM road_slots ORDER BY cluster, path", null))
            using (var r = select.ExecuteReader())
                while (r.Read())
                    slots.Add(new RoadSlotRow(r.GetString(0), r.GetString(1), r.GetInt32(2), r.IsDBNull(3) ? null : r.GetString(3), r.GetInt64(4)));
            return (links, slots);
        }
    }

    public void SaveRoads(IReadOnlyList<RoadLinkRow> links, IReadOnlyList<long> droppedLinks, IReadOnlyList<RoadSlotRow> slots, IReadOnlyList<(string Cluster, string Path)> droppedSlots)
    {
        lock (_sync)
        {
            using var tx = Begin(); // one Commit for the batch
            // One prepared command per statement, its parameters set per row: the Roads' first flush after a start is every exit's row
            // (about 4900), 25-45 ms on the world thread with a command made and its SQL parsed per row.
            if (droppedLinks.Count > 0)
            {
                using var delete = Prepared("DELETE FROM road_links WHERE id = $id", tx, "$id");
                foreach (var id in droppedLinks) Run(delete, id);
            }
            if (links.Count > 0)
            {
                using var upsert = Prepared("""
                    INSERT INTO road_links (id, out_cluster, out_path, in_cluster, in_path, type, opened, closes, charges, next_charge, recent_until)
                    VALUES ($id, $oc, $op, $ic, $ip, $type, $opened, $closes, $charges, $next, $recent)
                    ON CONFLICT (id) DO UPDATE SET closes = $closes, charges = $charges, next_charge = $next, recent_until = $recent
                    """, tx, "$id", "$oc", "$op", "$ic", "$ip", "$type", "$opened", "$closes", "$charges", "$next", "$recent");
                foreach (var l in links)
                    Run(upsert, l.Id, l.OutCluster, l.OutPath, l.InCluster, l.InPath, l.Type, l.Opened, l.Closes, l.Charges, l.NextCharge, l.RecentUntil);
            }
            if (droppedSlots.Count > 0)
            {
                using var delete = Prepared("DELETE FROM road_slots WHERE cluster = $c AND path = $p", tx, "$c", "$p");
                foreach (var (cluster, path) in droppedSlots) Run(delete, cluster, path);
            }
            if (slots.Count > 0)
            {
                using var upsert = Prepared("""
                    INSERT INTO road_slots (cluster, path, state, keyword, closes) VALUES ($c, $p, $state, $keyword, $closes)
                    ON CONFLICT (cluster, path) DO UPDATE SET state = $state, keyword = $keyword, closes = $closes
                    """, tx, "$c", "$p", "$state", "$keyword", "$closes");
                foreach (var s in slots) Run(upsert, s.Cluster, s.Path, s.State, s.Keyword, s.Closes);
            }
            tx.Commit();
        }
    }

    /// <summary>A command of <paramref name="sql"/> in <paramref name="tx"/> with its <paramref name="names"/> parameters, prepared for many rows (<see cref="Run"/>).</summary>
    private SqliteCommand Prepared(string sql, SqliteTransaction tx, params string[] names)
    {
        var cmd = Command(sql, tx);
        foreach (var name in names) cmd.Parameters.Add(new SqliteParameter { ParameterName = name });
        cmd.Prepare();
        return cmd;
    }

    /// <summary>One row through a <see cref="Prepared"/> command: the values in its parameters' order (null as NULL, as Command does).</summary>
    private static void Run(SqliteCommand cmd, params object?[] values)
    {
        for (var i = 0; i < values.Length; i++) cmd.Parameters[i].Value = values[i] ?? DBNull.Value;
        cmd.ExecuteNonQuery();
    }

    public void ClearRoads()
    {
        lock (_sync)
        {
            using var tx = Begin();
            using (var links = Command("DELETE FROM road_links", tx)) links.ExecuteNonQuery();
            using (var slots = Command("DELETE FROM road_slots", tx)) slots.ExecuteNonQuery();
            tx.Commit();
        }
    }
}
