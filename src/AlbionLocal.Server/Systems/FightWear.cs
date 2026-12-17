using System.Globalization;
using System.Xml.Linq;
using AlbionLocal.Photon;
using AlbionLocal.Server.Entities;
using AlbionLocal.Server.Protocol;

namespace AlbionLocal.Server.Systems;

/// <summary>
/// gamedata.xml &lt;DurabilityData&gt;&lt;DurabilityLoss&gt;: the points of durability by tier (all 1 in 345319; a bare hand, tier 0, wears nothing) of an
/// attack with a weapon, a spell of an item, an attack and a spell received.
/// </summary>
public sealed record FightWearTables(IReadOnlyDictionary<int, double> Attack, IReadOnlyDictionary<int, double> UseSpell,
    IReadOnlyDictionary<int, double> ReceivedAttack, IReadOnlyDictionary<int, double> ReceivedSpell)
{
    private static readonly Dictionary<int, double> Ones = Enumerable.Range(0, 9).ToDictionary(t => t, t => t == 0 ? 0.0 : 1.0);

    /// <summary>The 345319 values.</summary>
    public static FightWearTables Default { get; } = new(Ones, Ones, Ones, Ones);

    internal static FightWearTables Read(XElement gamedata)
    {
        var loss = gamedata.Descendants("DurabilityData").FirstOrDefault()?.Element("DurabilityLoss");
        IReadOnlyDictionary<int, double> Of(string name, IReadOnlyDictionary<int, double> missing) =>
            loss?.Element(name) is not { HasElements: true } e ? missing
                : e.Elements().GroupBy(x => (int)N(x, "tier")).ToDictionary(g => g.Key, g => N(g.First(), "durabilityloss"));
        return new FightWearTables(Of("Attack", Ones), Of("UseSpell", Ones), Of("ArmorOnReceiveAttack", Ones), Of("ArmorOnReceiveSpell", Ones));
    }

    private static double N(XElement e, string name) =>
        double.TryParse((string?)e.Attribute(name), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
}

/// <summary>
/// The wear of a player's equipment in a fight (client-gaps SPEC §7, Combat:FightWear), as in the recordings 114814 and 002835 (72 swings,
/// 65 casts and 36 received hits): not every time but about every tenth [infer: 10 %, 16 of 173], then
/// <list type="bullet">
/// <item>an auto-attack takes 1 point off the weapon as its swing starts;</item>
/// <item>a spell takes 10 off the item it belongs to as the cast goes off (after its EnergyUpdate, before CastFinished);</item>
/// <item>a hit received, by a mob or a player, takes 10 off everything else worn (off hand, head, armour, shoes, cape and bag, not the main
/// hand) and off the mount if it is ridden; the ticks of a damage over time do not count [assume].</item>
/// </list>
/// Each × the gamedata table of the tier and the item's durabilityloss_attack | spelluse | receivedattack | receivedspell (a mount's
/// *_mounted: a spell takes 5 times as much). One worn item goes out as its NewEquipmentItem, several as one DurabilityChanged (97) {ids,
/// durabilities}. Bots wear nothing.
/// </summary>
public static class FightWear
{
    /// <summary>How often a swing, a cast or a received hit wears anything.</summary>
    public const double Chance = 0.1;

    private const double AttackPoints = 1, SpellPoints = 10, ReceivedPoints = 10;

    private static bool Rolls(Player p) =>
        !p.IsBot && p.World.Config.FightWear > 0 && p.World.WearRoll() < Chance;

    private static FightWearTables Tables(Player p) => p.World.GameData?.FightWear ?? FightWearTables.Default;

    /// <summary><paramref name="p"/> starts a swing with its main hand.</summary>
    public static void Attacked(Player p)
    {
        if (p.Inventory.Equipment[0] is { } weapon && Rolls(p) && Take(p, weapon, AttackPoints * Tables(p).Attack.GetValueOrDefault(weapon.Template.Tier), "durabilityloss_attack"))
            Changed(p, [weapon]);
    }

    /// <summary><paramref name="p"/>'s cast of a spell of <paramref name="item"/> goes off.</summary>
    public static void Cast(Player p, Item? item)
    {
        if (item is not null && Rolls(p) && Take(p, item, SpellPoints * Tables(p).UseSpell.GetValueOrDefault(item.Template.Tier), "durabilityloss_spelluse"))
            Changed(p, [item]);
    }

    /// <summary>A hit on <paramref name="p"/> from a mob or weapon of tier <paramref name="tier"/> (0 = a bare hand).</summary>
    public static void Struck(Player p, int tier, HitOrigin origin)
    {
        if (origin is HitOrigin.OverTime or HitOrigin.Reflected || !Rolls(p)) return;
        var spell = origin is not (HitOrigin.MeleeAutoAttack or HitOrigin.RangedAutoAttack);
        var points = ReceivedPoints * (spell ? Tables(p).ReceivedSpell.GetValueOrDefault(Math.Max(1, tier)) : Tables(p).ReceivedAttack.GetValueOrDefault(tier));
        var kind = spell ? "durabilityloss_receivedspell" : "durabilityloss_receivedattack";
        var worn = new List<Item>();
        for (var slot = 1; slot < p.Inventory.Equipment.Count; slot++)
            if (p.Inventory.Equipment[slot] is { } item && Take(p, item, points, item.Template.Mount is not null && p.IsMounted ? kind + "_mounted" : kind)) worn.Add(item);
        if (worn.Count > 0) Changed(p, worn);
    }

    private static bool Take(Player p, Item item, double points, string attribute)
    {
        if (item.Template.MaxDurability <= 0 || item.DurabilityRaw <= 0) return false;
        var factor = double.TryParse(item.Template.Attrs.GetValueOrDefault(attribute), NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : 0;
        var loss = (long)Math.Round(points * factor * p.World.Config.FightWear * 10000);
        if (loss <= 0) return false;
        item.DurabilityRaw = Math.Max(0, item.DurabilityRaw - loss);
        if (item.DurabilityRaw == 0) p.World.Modules.Broke(p, item, "fight"); // Items.OnBreak
        return true;
    }

    private static void Changed(Player p, List<Item> items)
    {
        if (items.Count == 1) Network.WorldSession.SendItemTo(p, items[0]);
        else p.Session.Send(new DurabilityChangedEvent { b4e = [.. items.Select(i => i.Id)], b4f = [.. items.Select(i => i.DurabilityRaw)] });
        p.SaveItems();
        var now = p.World.GameNow;
        if (p.RecalculateStats(now, keep: true)) p.SendAround(Combat.PlayerCombo(p, now)); // a worn item has less item power
    }
}
