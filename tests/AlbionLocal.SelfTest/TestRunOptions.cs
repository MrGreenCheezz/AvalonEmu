namespace AlbionLocal.SelfTest;

/// <summary>Options belong to the runner, rather than to the server's configuration.</summary>
public sealed record TestRunOptions(string? ClientGameData = null, string? Only = null,
    string? Report = null, string? Lab = null, bool Trace = false, bool Verbose = false, bool Help = false, int? Bench = null,
    int BenchHumans = 4, int BenchClusters = 1, bool BenchFight = false, bool BenchDb = false, string? Sweep = null, string? SweepOnly = null, bool SweepMobs = false,
    (int Index, int Of)? Part = null)
{
    public static TestRunOptions Parse(IEnumerable<string> args)
    {
        var result = new TestRunOptions();
        var seen = new HashSet<string>();
        foreach (var arg in args)
        {
            var parts = arg.Split('=', 2);
            if (!seen.Add(parts[0])) throw new ArgumentException($"duplicate option: {parts[0]}");
            if (parts.Length == 2 && string.IsNullOrWhiteSpace(parts[1]))
                throw new ArgumentException($"empty option: {parts[0]}");
            result = (parts[0], parts.Length) switch
            {
                ("--client-gamedata", 2) => result with { ClientGameData = Path.GetFullPath(parts[1]) },
                ("--only", 2) => result with { Only = parts[1] },
                ("--part", 2) when parts[1].Split('/') is [var i, var n] && int.TryParse(i, out var index) && int.TryParse(n, out var of) && index >= 1 && index <= of
                    => result with { Part = (index, of) },
                ("--report", 2) => result with { Report = Path.GetFullPath(parts[1]) },
                ("--lab", 2) when parts[1] is "all" or "serialization" or "transport" or "session" or "messages"
                    => result with { Lab = parts[1] },
                ("--protocol-trace", 1) => result with { Trace = true },
                ("--bench", 2) when int.TryParse(parts[1], out var bots) && bots >= 0 => result with { Bench = bots },
                ("--bench-humans", 2) when int.TryParse(parts[1], out var humans) && humans >= 0 => result with { BenchHumans = humans },
                ("--bench-clusters", 2) when int.TryParse(parts[1], out var clusters) && clusters >= 1 => result with { BenchClusters = clusters },
                ("--bench-fight", 1) => result with { BenchFight = true },
                ("--bench-db", 1) => result with { BenchDb = true },
                ("--sweep", 2) when parts[1].Length > 0 => result with { Sweep = parts[1] },
                ("--sweep-mobs", 1) => result with { SweepMobs = true },
                ("--sweep-only", 2) when parts[1].Length > 0 => result with { SweepOnly = parts[1] },
                ("-v", 1) => result with { Verbose = true },
                ("--help", 1) => result with { Help = true },
                _ => throw new ArgumentException($"unknown or invalid option: {parts[0]}"),
            };
        }
        return result;
    }
}

public sealed class TestSkippedException(string message) : Exception(message);

public sealed record TestResult(string Name, string Status, double DurationMs, string? Detail = null);
