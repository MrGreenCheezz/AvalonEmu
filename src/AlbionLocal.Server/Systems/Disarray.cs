using AlbionLocal.Photon;
using AlbionLocal.Server.Entities;
using AlbionLocal.Server.Game;

namespace AlbionLocal.Server.Systems;

/// <summary>
/// Disarray, the penalty of big groups (client-gaps SPEC §6; gamedata &lt;ZergDebuff&gt;, Pvp:Disarray), in the zones whose archetype has
/// zergdebuffenabled (the Outlands' open world and dungeons, the Avalonian roads). Touched only under <see cref="World.Sync"/>.
/// <list type="bullet">
/// <item>Every checkfrequency seconds (20) the members of one alliance (without one: of one guild) in a cluster are counted. From 21 on each
/// of them has a level: 21 → 1, 22 → 2 … the table's 99 rows; battle mounts being ridden add their mountzergdisarraylevels (2-5) where the
/// group's sum is over the free 15 ("the excess is added to the alliance's total Disarray", @LARGE_SCALE_BATTLES_DISARRAY_INFO_TEXT).</item>
/// <item>The level's ZERGDEBUFF_LVLn is on the player, its ZERGDEBUFF_AMPLIFIED_LVLn while a spell with useamplifiedzergdebuff (homesickness)
/// is: markers for the client (icon, level, no Journey Back: <see cref="TownPortals"/>), they change nothing themselves.</item>
/// <item>Its damage and its crowd control times on a player of a lower level are cut by the row of the two levels' difference [infer: "vs players
/// with a lower Disarray level", "the greater the difference in group size, the stronger this penalty"; the formula is the server's alone].</item>
/// </list>
/// </summary>
public sealed class Disarray(World world)
{
    /// <summary>The spell category of the ZERGDEBUFF_* markers.</summary>
    public const string Category = "zergdebuff";

    private long _due;

    /// <summary>A player's Disarray: its level (0 = none), whether amplified, and its group (alliance or guild) with the battle mounts' cost.</summary>
    public readonly record struct State(int Level, bool Amplified, Guid Group, int MountCost);

    private static DisarraySettings Settings(World world) => world.GameData?.Disarray ?? DisarraySettings.None;

    /// <summary>The alliance of <paramref name="p"/>, else its guild; empty for a player without one and for bots.</summary>
    private Guid GroupOf(Player p) =>
        world.Guilds.Of(p.Character.Id) is not { } guild ? Guid.Empty : world.Alliances.OfGuild(guild.Id)?.Id ?? guild.Id;

    private static int MountCostOf(Player p) =>
        p.IsMounted && int.TryParse(p.Mount.Ridden?.Attrs.GetValueOrDefault("mountzergdisarraylevels"), out var cost) ? cost : 0;

    /// <summary>The world tick: every checkfrequency seconds the levels of every zone that has Disarray.</summary>
    public void Update()
    {
        if (!world.Config.PvpDisarray || Settings(world) is not { Rows.Count: > 0 } s || world.GameNow < _due) return;
        _due = world.GameNow + SpellCasts.Seconds(s.CheckSeconds);
        foreach (var map in world.Maps.Maps)
            if (map.Players.Count > 0 && Pvp.RulesOf(world, map).Disarray) Check(map, s);
    }

    private void Check(Map map, DisarraySettings s)
    {
        var groups = map.Players.Values.Select(p => (Player: p, Group: GroupOf(p))).GroupBy(x => x.Group, x => x.Player).ToList();
        foreach (var group in groups)
        {
            var cost = group.Key == Guid.Empty ? 0 : group.Sum(MountCostOf);
            var level = group.Key == Guid.Empty ? 0 : s.LevelOf(group.Count(), cost);
            foreach (var p in group) Set(p, s, new State(level, level > 0 && Amplified(p), group.Key, cost));
        }
    }

    private bool Amplified(Player p) =>
        p.Effects.Spells.Any(x => x.Live(world.GameNow) && x.Subs.Any(sub => sub?.Node.Name.LocalName == "useamplifiedzergdebuff"));

    private void Set(Player p, DisarraySettings s, State state)
    {
        var before = p.PvpState.Disarray;
        p.PvpState.Disarray = state;
        var buff = state.Level == 0 ? null : state.Amplified ? s.Rows[state.Level - 1].AmplifiedDebuff : s.Rows[state.Level - 1].Debuff;
        var held = p.Effects.Spells.Where(x => x.Spell.Category == Category).ToList();
        if (held.Count == (buff is null ? 0 : 1) && held.All(x => x.Spell.Name == buff)) return;
        SpellEffects.Remove(world, p, held.Contains);
        if (buff is null || !Pvp.ApplySpell(p, buff, world.GameNow)) SpellEffects.Send(world, p);
        if ((before.Level == 0) != (state.Level == 0)) Log.Info("pvp", $"'{p.Character.Name}' in {p.Map?.Cluster}: Disarray {(state.Level == 0 ? "over" : $"level {state.Level}")}");
    }

    /// <summary>The row that cuts what <paramref name="attacker"/> does to <paramref name="target"/>; null where nothing does.</summary>
    private static DisarrayRow? RowOf(Player attacker, Player target)
    {
        var more = attacker.PvpState.Disarray.Level - target.PvpState.Disarray.Level;
        if (more <= 0) return null;
        var rows = Settings(attacker.World).Rows;
        return rows.Count == 0 ? null : rows[Math.Min(more, rows.Count) - 1];
    }

    /// <summary>The factor of a hit of <paramref name="attacker"/> on <paramref name="target"/> (<see cref="Pvp.Damage"/>).</summary>
    public static double Damage(Player attacker, Player target) =>
        RowOf(attacker, target) is not { } row ? 1 : attacker.PvpState.Disarray.Amplified ? row.AmplifiedDamage : row.Damage;

    /// <summary>The factor of a crowd control time of <paramref name="attacker"/> on <paramref name="target"/> (<see cref="SpellEffects"/>).</summary>
    public static double CrowdControl(Player attacker, Player target) =>
        RowOf(attacker, target) is not { } row ? 1 : attacker.PvpState.Disarray.Amplified ? row.AmplifiedCc : row.Cc;
}
