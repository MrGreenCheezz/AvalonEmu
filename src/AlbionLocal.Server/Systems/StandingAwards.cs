using AlbionLocal.Server.Entities;
using AlbionLocal.Server.Protocol;

namespace AlbionLocal.Server.Systems;

/// <summary>StandingType values and the persisted standing awards used by consumable spells.</summary>
public static class StandingAwards
{
    public const int Dragons = 3;

    /// <summary>Awards a7m raw standing. The amount in spells.xml is in whole standing points.</summary>
    public static long Award(Player p, string type, long points)
    {
        var raw = Math.Max(0, points) * 10000;
        if (raw == 0) return 0;
        if (string.Equals(type, "smugglers", StringComparison.OrdinalIgnoreCase))
            return p.World.Smugglers.GainStanding(p, raw);
        if (!string.Equals(type, "dragons", StringComparison.OrdinalIgnoreCase)) return 0;
        var before = p.Character.DragonStanding;
        p.Character.DragonStanding = Math.Min(long.MaxValue / 4, before + raw);
        var gained = p.Character.DragonStanding - before;
        if (gained > 0)
        {
            p.World.Saves.MarkChanged(p.Character);
            Send(p, gained);
        }
        return gained;
    }

    /// <summary>The client keeps standings locally; send the dragon total again after every Join.</summary>
    public static void Joined(Player p)
    {
        if (p.Character.DragonStanding > 0) Send(p, 0);
    }

    private static void Send(Player p, long gained) =>
        p.Session.Send(new UpdateStandingEvent { d5y = Dragons, d5z = p.Character.DragonStanding, d50 = gained, d51 = 0 });
}
