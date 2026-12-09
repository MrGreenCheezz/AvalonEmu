using AlbionLocal.Server.Persistence;

namespace AlbionLocal.Server.Commands.Builtin;

/// <summary>Dragon areas (analysis/work/stageR/dragon-areas/SPEC.md): .dragon entrance places an entrance next to the GM, .dragon list and .dragon close the instances.</summary>
public static class DragonAreaCommands
{
    /// <summary>.dragon entrance [type]: a dragon area entrance of that dragonarea.xml entrance type (default DRAGON_AREA_ORANGE_SMALL) 4 m in front of the player.</summary>
    [Command("dragon entrance", Level = AccountLevel.GameMaster, Help = "places a dragon area entrance next to you: [type, default DRAGON_AREA_ORANGE_SMALL]")]
    public static void Entrance(CommandContext ctx, string type = "DRAGON_AREA_ORANGE_SMALL")
    {
        var player = ctx.RequirePlayer();
        if (player.Map is not { } map) throw new CommandError("not on a map");
        var at = player.PositionAt(DateTime.UtcNow) + new System.Numerics.Vector2(0, 4);
        var (entrance, why) = ctx.World.DragonAreas.Spawn(map, at, 0, type);
        if (entrance is null) throw new CommandError(why ?? "no entrance");
        ctx.Reply($"{entrance} placed, open for {entrance.Type.LifeSeconds:0} s");
    }

    /// <summary>.dragon list: the live dragon area instances.</summary>
    [Command("dragon list", Level = AccountLevel.GameMaster, Help = "lists the live dragon area instances")]
    public static void List(CommandContext ctx)
    {
        var lines = ctx.World.DragonAreas.Describe().ToList();
        ctx.Reply(lines.Count == 0 ? "no dragon area instance" : $"{lines.Count} dragon area instance(s):\n{string.Join("\n", lines)}");
    }

    /// <summary>.dragon close: closes the dragon area instance the GM stands in (everyone out in front of its entrance).</summary>
    [Command("dragon close", Level = AccountLevel.GameMaster, Help = "closes the dragon area instance you are in")]
    public static void Close(CommandContext ctx)
    {
        var player = ctx.RequirePlayer();
        if (ctx.World.DragonAreas.Find(player.Map?.Cluster) is not { } instance) throw new CommandError("you are in no dragon area instance");
        ctx.World.DragonAreas.Close(instance, "closed by a GM");
        ctx.Reply($"{instance} closed");
    }

    /// <summary>.dragon key: a carried island key next to the GM, for checking the pedestal interaction without the NPC.</summary>
    [Command("dragon key", Level = AccountLevel.GameMaster, Help = "puts a Dragon Area Island Key next to you in an Ancient Lands instance")]
    public static void Key(CommandContext ctx)
    {
        var player = ctx.RequirePlayer();
        if (player.Map is not { } map || ctx.World.DragonAreas.Find(map.Cluster) is null)
            throw new CommandError("you are in no Ancient Lands instance");
        var drop = ctx.World.DragonAreas.SpawnIslandKey(map, player.PositionAt(DateTime.UtcNow) + new System.Numerics.Vector2(2, 0))
            ?? throw new CommandError("DRAGON_AREA_ISLAND_KEY data is unavailable");
        ctx.Reply($"{drop} spawned");
    }

    /// <summary>.dragon runestone: moves the GM to the nearest Spirit Essence statue in the current Ancient Lands instance.</summary>
    [Command("dragon runestone", Level = AccountLevel.GameMaster, Help = "moves you to the nearest Spirit Essence statue")]
    public static void Runestone(CommandContext ctx)
    {
        var player = ctx.RequirePlayer();
        if (player.Map is not { } map || ctx.World.DragonAreas.Find(map.Cluster) is null)
            throw new CommandError("you are in no Ancient Lands instance");
        var statues = map.Objects.Values.OfType<AlbionLocal.Server.Entities.DragonAreaRunestone>().ToList();
        var statue = statues
            .MinBy(r => System.Numerics.Vector2.Distance(r.Position, player.PositionAt(DateTime.UtcNow)))
            ?? throw new CommandError("no Spirit Essence statue is placed");
        player.Teleport(statue.Position, statue.Direction, DateTime.UtcNow);
        ctx.Reply($"moved to Spirit Essence #{statue.Id} at ({statue.Position.X:0.##}, {statue.Position.Y:0.##}), "
                  + $"state {statue.State}; {statues.Count} statue(s) in this instance");
    }
}
