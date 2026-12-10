using System.Globalization;
using System.Xml.Linq;

namespace AlbionLocal.Server.Data;

/// <summary>
/// cagedobjects.xml and the PvP challenge objectives its rewards name. The client assigns each top-level caged-object
/// definition a zero-based load-order id; NewCagedObject carries both that id and the uniquename. Read lazily because
/// only mists caged wisps use it here.
/// </summary>
public sealed class CagedObjectData
{
    public const string RunestoneName = "DRAGON_AREA_RUNESTONE";

    public sealed record Reward(string DangerBonusType, string ObjectiveName);

    public sealed record Definition(int Index, string Kind, string Name, string TileRefName, double OpenDurationSeconds,
        double RewardDragonEnergy, IReadOnlyList<Reward> Rewards);

    public sealed record ChallengeObjective(string Name, string PersonalType, double Might, double Favor, double PveKillFame,
        int PveKillFameTier, double MinDivisor, bool UseQuestScalingFactor, IReadOnlyDictionary<string, double> StandingRewards)
    {
        public double StandingReward(string type) => StandingRewards.GetValueOrDefault(type);
    }

    private readonly IReadOnlyDictionary<string, Definition> _definitions;
    private readonly IReadOnlyDictionary<string, ChallengeObjective> _objectives;

    private CagedObjectData(IReadOnlyDictionary<string, Definition> definitions, IReadOnlyDictionary<string, ChallengeObjective> objectives)
    {
        _definitions = definitions;
        _objectives = objectives;
    }

    public IEnumerable<Definition> All => _definitions.Values;

    public Definition? Find(string? name) => name is not null && _definitions.TryGetValue(name, out var value) ? value : null;

    public Definition? FindCagedWisp(string? faction) =>
        Find("CAGED_WISP_" + (string.IsNullOrWhiteSpace(faction) ? "UNDEAD" : faction.ToUpperInvariant()));

    public Definition? FindDragonRunestone() => Find(RunestoneName);

    public ChallengeObjective? ObjectiveFor(Definition definition, string? dangerBonusType) =>
        _objectives.GetValueOrDefault(
            (definition.Rewards.FirstOrDefault(r => string.Equals(r.DangerBonusType, dangerBonusType, StringComparison.OrdinalIgnoreCase))
             ?? definition.Rewards.FirstOrDefault())?.ObjectiveName ?? "");

    public ChallengeObjective? Objective(string? name) => name is not null ? _objectives.GetValueOrDefault(name) : null;

    public static CagedObjectData Load(string folder)
    {
        var cages = GameDataFile.Open(folder, "cagedobjects.bin").Root();
        var definitions = new Dictionary<string, Definition>(StringComparer.Ordinal);
        var index = 0;
        foreach (var e in cages.Elements())
        {
            var current = index++;
            var name = ((string?)e.Attribute("uniquename") ?? "").Trim();
            if (name.Length == 0) continue;
            var rewards = e.Descendants("reward")
                .Select(r => new Reward(((string?)r.Attribute("clusterdangerbonustype") ?? "").Trim(),
                    ((string?)r.Attribute("objectivename") ?? "").Trim()))
                .Where(r => r.ObjectiveName.Length > 0)
                .ToList();
            definitions[name] = new Definition(current, e.Name.LocalName.ToLowerInvariant(), name,
                (string?)e.Attribute("tilerefname") ?? "", Number(e, "cageopendurationsec"), Number(e, "rewarddragonenergy"), rewards);
        }

        var objectives = new Dictionary<string, ChallengeObjective>(StringComparer.Ordinal);
        var challenge = GameDataFile.Open(folder, "pvpchallenge.bin").Root();
        foreach (var e in challenge.Descendants("objective"))
        {
            var name = ((string?)e.Attribute("uniquename") ?? "").Trim();
            if (name.Length == 0) continue;
            var standings = e.Elements("standingreward")
                .Where(s => !string.IsNullOrWhiteSpace((string?)s.Attribute("type")))
                .ToDictionary(s => ((string?)s.Attribute("type") ?? "").Trim(), s => Number(s, "value"), StringComparer.OrdinalIgnoreCase);
            objectives[name] = new ChallengeObjective(name, (string?)e.Attribute("personaltype") ?? "",
                Number(e, "might"), Number(e, "favor"), Number(e, "pvekillfame"), (int)Number(e, "pvekillfametier"), Number(e, "mindivisor"),
                string.Equals((string?)e.Attribute("usequestscalingfactor"), "true", StringComparison.OrdinalIgnoreCase), standings);
        }

        return new CagedObjectData(definitions, objectives);
    }

    private static double Number(XElement e, string attribute) =>
        double.TryParse((string?)e.Attribute(attribute), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : 0;
}
