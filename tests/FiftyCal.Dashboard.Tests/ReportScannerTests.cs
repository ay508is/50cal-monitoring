using FiftyCal.Dashboard.Services;

namespace FiftyCal.Dashboard.Tests;

/// <summary>Bullet Monitor reads incident reports of format v2 (docs/report-format.md) and the older 1.x ones.</summary>
public sealed class ReportScannerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bullet-reports-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void Reads_the_v2_example_from_the_docs()
    {
        var example = Path.Combine(RepoRoot(), "docs", "report-format", "examples", "bsod-in-game", "report.json");
        var dir = Path.Combine(_dir, "2026-12-13_20-01-59_bsod");
        Directory.CreateDirectory(dir);
        File.Copy(example, Path.Combine(dir, "report.json"));

        var r = Assert.Single(new ReportScanner([_dir]).Scan());
        Assert.Equal("bsod", r.Type);
        Assert.Equal("Синий экран (BSOD)", r.TypeTitle);
        Assert.Equal(Level.Critical, r.Level);
        Assert.Equal(new DateTimeOffset(2026, 12, 13, 20, 1, 59, TimeSpan.Zero), r.IncidentTime);
        Assert.Contains("nvlddmkm.sys", r.Summary);
        Assert.True(r.Facts > 5);
        Assert.Equal(4, r.Hypotheses);
        Assert.Equal("Код 0x00000116 VIDEO_TDR_FAILURE · виновник: nvlddmkm.sys (NVIDIA graphics driver)", r.Culprit);
    }

    [Theory]
    [InlineData("app_crash", "AppCrash", Level.Warning)]
    [InlineData("unexpected_shutdown", "PowerLossOrHardReset", Level.Critical)]
    [InlineData("monitor_stopped", "MonitorStoppedOnly", Level.Offline)]
    public void Old_and_new_type_names_mean_the_same(string v2, string v1, Level level)
    {
        Assert.Equal(ReportScanner.TypeTitle(v1), ReportScanner.TypeTitle(v2));
        Assert.Equal(level, ReportScanner.TypeLevel(v2));
        Assert.Equal(level, ReportScanner.TypeLevel(v1));
    }

    private static string RepoRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "FiftyCal.sln"))) return d.FullName;
        throw new InvalidOperationException("FiftyCal.sln not found");
    }
}
