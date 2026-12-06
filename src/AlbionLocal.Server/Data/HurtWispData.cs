using System.Globalization;
using System.Xml.Linq;

namespace AlbionLocal.Server.Data;

/// <summary>
/// Mists hurt-wisp treasure mobs. treasuredistribution.xml's Mists/WISPS entries name a visual treasure mob;
/// mobs.xml binds it to the CarriableObject the player can carry. The names differ only in the prefix, so every
/// option is resolved explicitly and skipped if either side is missing.
/// </summary>
public sealed class HurtWispData
{
    public sealed record Option(int Tier, bool Black, byte Rarity, double Weight, string PvpRule, string Mob, string Carriable,
        byte CarriableRarity);

    private readonly IReadOnlyList<Option> _options;

    private HurtWispData(IReadOnlyList<Option> options) => _options = options;

    public IEnumerable<Option> All => _options;

    public Option? Pick(int tier, bool black, Random random)
    {
        var fits = _options.Where(o => o.Tier == tier && o.Black == black && o.Weight > 0).ToList();
        if (fits.Count == 0) fits = _options.Where(o => o.Black == black && o.Weight > 0).ToList();
        if (fits.Count == 0) return null;
        var roll = random.NextDouble() * fits.Sum(o => o.Weight);
        foreach (var option in fits)
        {
            if (roll < option.Weight) return option;
            roll -= option.Weight;
        }
        return fits[^1];
    }

    public static HurtWispData Load(string folder)
    {
        static double D(XElement e, string a, double fallback = 0) =>
            double.TryParse((string?)e.Attribute(a), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : fallback;
        static string S(XElement e, string a) => ((string?)e.Attribute(a) ?? "").Trim();

        var mobs = GameDataFile.Open(folder, "mobs.bin").Root().Elements("Mob")
            .Where(m => S(m, "uniquename").Length > 0).ToDictionary(m => S(m, "uniquename"), StringComparer.Ordinal);
        var treasure = GameDataFile.Open(folder, "treasuredistribution.bin").Root();
        var options = new List<Option>();
        var distributes = 0; var tiers = 0; var entries = 0; var named = 0; var mobsFound = 0; var carriablesFound = 0;
        foreach (var distribute in treasure.Element("GameobjectDistribution")?.Elements("Distribute") ?? [])
        {
            if (!string.Equals(S(distribute, "continent"), "Mists", StringComparison.OrdinalIgnoreCase)
                || !string.Equals(S(distribute, "subtype"), "WISPS", StringComparison.OrdinalIgnoreCase)) continue;
            distributes++;
            foreach (var tier in distribute.Elements("ClusterTier"))
            {
                var number = (int)D(tier, "tier");
                tiers++;
                foreach (var entry in tier.Element("Mists")?.Elements("TreasureMob") ?? [])
                {
                    entries++;
                    var name = S(entry, "name");
                    if (!name.StartsWith("POWER_CRYSTAL_MOB_WISP_", StringComparison.Ordinal)) continue;
                    named++;
                    var black = name.Contains("_BLACK_", StringComparison.Ordinal);
                    var mobName = name.Replace("POWER_CRYSTAL_MOB_WISP_", "MOB_UNIQUE_POWERCRYSTAL_WISP_", StringComparison.Ordinal);
                    if (!mobs.TryGetValue(mobName, out var mob)) continue;
                    mobsFound++;
                    var carried = mob.Descendants().FirstOrDefault(c => c.Name.LocalName.Equals("CarriableObject", StringComparison.OrdinalIgnoreCase));
                    if (carried is null || S(carried, "uniquename") is not { Length: > 0 } carriable) continue;
                    carriablesFound++;
                    options.Add(new Option(number, black, (byte)D(carried, "rarity"), D(entry, "weight", 1), S(entry, "pvprule"),
                        mobName, carriable, (byte)D(carried, "rarity")));
                }
            }
        }
        if (options.Count == 0)
        {
            throw new InvalidDataException(
                $"treasuredistribution.bin: no Mists hurt-wisp options (mobs {mobs.Count}, distributes {distributes}, tiers {tiers}, entries {entries}, named {named}, mobs {mobsFound}, carriables {carriablesFound})");
        }
        return new HurtWispData(options);
    }
}
