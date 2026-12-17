namespace AlbionLocal.Server.Data;

/// <summary>The dynamic clusters, "@KIND@&lt;guid&gt;" (@RANDOMDUNGEON@, @EXPEDITION@, @HELLCLUSTER@, @ARENA@, @MISTS@, @ISLAND@, …).</summary>
public static class InstanceIds
{
    /// <summary>
    /// Whether <paramref name="cluster"/> is one a character goes into for a while and comes back from by <see cref="Game.Character.DungeonReturn"/>: a dungeon,
    /// an expedition, a hellgate, an arena, a mists zone. An island or a hideout is a place of its own.
    /// </summary>
    public static bool IsInside(string? cluster) => cluster is ['@', ..] && !IslandData.IsInstance(cluster) && !HideoutData.IsInstance(cluster);
}
