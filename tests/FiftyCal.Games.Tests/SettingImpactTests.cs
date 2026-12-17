using FiftyCal.Core.Games;
using FiftyCal.Games.Advisor;
using FiftyCal.Sessions;

namespace FiftyCal.Games.Tests;

public sealed class SettingImpactTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 18, 0, 0, TimeSpan.Zero);
    private static GameGraphics G(string shadows) => new() { Settings = [new("Shadows", shadows)] };

    [Fact]
    public void Benchmarks_compare_each_run_with_the_one_before()
    {
        var runs = new[]
        {
            new BenchmarkRun { Id = "a", Start = T0, Frames = new FrameSummary { AvgFps = 50, Low1Fps = 36 }, Graphics = G("3 (Epic)") },
            new BenchmarkRun { Id = "b", Start = T0.AddMinutes(5), Frames = new FrameSummary { AvgFps = 58, Low1Fps = 41 }, Graphics = G("1 (Medium)") },
            new BenchmarkRun { Id = "c", Start = T0.AddMinutes(9), Frames = new FrameSummary { AvgFps = 57, Low1Fps = 42 }, Graphics = G("1 (Medium)") },
        };
        var list = SettingImpacts.FromBenchmarks(runs);
        Assert.Equal(2, list.Count);
        Assert.Empty(list[0].Changes); // repeat
        Assert.Equal(["Shadows: 3 (Epic) → 1 (Medium)"], list[1].Changes);
        Assert.Equal(16, list[1].FpsChangePercent);
        Assert.Equal(13.9, list[1].LowChangePercent);
    }

    [Fact]
    public void Sessions_are_grouped_by_settings()
    {
        GameSession S(int day, double fps, string shadows) => new()
        {
            Id = "s" + day, Game = "G.exe", Start = T0.AddDays(day), EndReason = EndReasons.GameClosed, DurationSeconds = 1800,
            Frames = new FrameSummary { AvgFps = fps, Low1Fps = fps * 0.7 }, Graphics = G(shadows),
        };
        var list = SettingImpacts.FromSessions([S(0, 50, "3"), S(1, 52, "3"), S(2, 48, "3"), S(3, 60, "1"), S(4, 62, "1")]);
        var i = Assert.Single(list);
        Assert.Equal(3, i.RunsBefore);
        Assert.Equal(2, i.RunsAfter);
        Assert.Equal(50, i.FpsBefore);
        Assert.Equal(61, i.FpsAfter);
        Assert.Equal("sessions", i.Source);
    }
}
