using FiftyCal.Sessions;

namespace FiftyCal.Games.Advisor;

/// <summary>What a settings change did: FPS and 1% low before and after, measured by benchmarks or by whole sessions.</summary>
public sealed record SettingImpact
{
    public DateTimeOffset When { get; init; }
    /// <summary>"Shadows: 3 (Epic) → 1 (Medium)" per changed setting; empty = the same settings (repeat run, shows the noise).</summary>
    public List<string> Changes { get; init; } = [];
    public double? FpsBefore { get; init; }
    public double? FpsAfter { get; init; }
    public double? LowBefore { get; init; }
    public double? LowAfter { get; init; }
    public int RunsBefore { get; init; }
    public int RunsAfter { get; init; }
    /// <summary>"benchmark" (same scene, comparable) or "sessions" (whole runs, scenes differ).</summary>
    public string Source { get; init; } = "benchmark";

    public double? FpsChangePercent => Pct(FpsAfter, FpsBefore);
    public double? LowChangePercent => Pct(LowAfter, LowBefore);

    private static double? Pct(double? after, double? before) =>
        after is { } a && before is { } b && b > 0 ? Math.Round((a / b - 1) * 100, 1) : null;
}

/// <summary>Builds the map "which setting gave how many frames" for one game from its benchmarks and sessions.</summary>
public static class SettingImpacts
{
    /// <summary>Each benchmark against the one before it (newest first).</summary>
    public static List<SettingImpact> FromBenchmarks(IReadOnlyList<BenchmarkRun> runs)
    {
        var ordered = runs.OrderBy(r => r.Start).ToList();
        var list = new List<SettingImpact>();
        for (var i = 1; i < ordered.Count; i++)
        {
            var (a, b) = (ordered[i - 1], ordered[i]);
            list.Add(new SettingImpact
            {
                When = b.Start, Changes = SessionAnalyzer.GraphicsChanges(a.Graphics, b.Graphics),
                FpsBefore = a.Frames.AvgFps, FpsAfter = b.Frames.AvgFps, LowBefore = a.Frames.Low1Fps, LowAfter = b.Frames.Low1Fps,
                RunsBefore = 1, RunsAfter = 1, Source = "benchmark",
            });
        }
        list.Reverse();
        return list;
    }

    /// <summary>
    /// Sessions grouped into stretches with the same graphics settings; each change of settings compares the stretch before
    /// with the stretch after (median of up to 3 runs each, weighted by nothing: scenes differ, so this is a rough guide).
    /// </summary>
    public static List<SettingImpact> FromSessions(IReadOnlyList<GameSession> sessions)
    {
        var ordered = sessions.Where(s => !s.IsInProgress && s.Graphics is not null && s.Frames.AvgFps is > 0).OrderBy(s => s.Start).ToList();
        var groups = new List<List<GameSession>>();
        foreach (var s in ordered)
        {
            if (groups.Count > 0 && SessionAnalyzer.GraphicsChanges(groups[^1][^1].Graphics, s.Graphics).Count == 0) groups[^1].Add(s);
            else groups.Add([s]);
        }
        var list = new List<SettingImpact>();
        for (var i = 1; i < groups.Count; i++)
        {
            var before = groups[i - 1].TakeLast(3).ToList();
            var after = groups[i].Take(3).ToList();
            list.Add(new SettingImpact
            {
                When = after[0].Start, Changes = SessionAnalyzer.GraphicsChanges(before[^1].Graphics, after[0].Graphics),
                FpsBefore = Median(before.Select(s => s.Frames.AvgFps)), FpsAfter = Median(after.Select(s => s.Frames.AvgFps)),
                LowBefore = Median(before.Select(s => s.Frames.Low1Fps)), LowAfter = Median(after.Select(s => s.Frames.Low1Fps)),
                RunsBefore = before.Count, RunsAfter = after.Count, Source = "sessions",
            });
        }
        list.Reverse();
        return list;
    }

    private static double? Median(IEnumerable<double?> values)
    {
        var v = values.Where(x => x is not null).Select(x => x!.Value).OrderBy(x => x).ToList();
        if (v.Count == 0) return null;
        return Math.Round(v.Count % 2 == 1 ? v[v.Count / 2] : (v[v.Count / 2 - 1] + v[v.Count / 2]) / 2, 1);
    }
}
