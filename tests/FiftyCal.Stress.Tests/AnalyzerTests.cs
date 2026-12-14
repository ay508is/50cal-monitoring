namespace FiftyCal.Stress.Tests;

public sealed class AnalyzerTests
{
    private static StressResult Result(StopReason stop = StopReason.Completed, long cpuErrors = 0, IEnumerable<StressSample>? samples = null,
        IReadOnlyList<StressEvent>? events = null) => new()
    {
        PlanId = "quick",
        StartedUtc = new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero),
        EndedUtc = new DateTimeOffset(2026, 12, 14, 12, 5, 0, TimeSpan.Zero),
        StopReason = stop,
        System = new SystemInfo { Cpu = "AMD Ryzen 9 8940HX", Gpu = "NVIDIA GeForce RTX 5070 Laptop GPU", CpuTempAvailable = true, GpuTempAvailable = true },
        Stages =
        [
            new StageResult
            {
                Kind = StressStageKind.Cpu, PlannedSeconds = 90, ActualSeconds = 90, Completed = cpuErrors == 0,
                Workloads = [new WorkloadResult { Name = "CPU", Device = "32 потоков", Checks = 1000, Errors = cpuErrors, FirstError = cpuErrors > 0 ? "поток 3, блок 5" : null }],
            },
        ],
        Samples = samples?.ToList() ?? Enumerable.Range(0, 90).Select(i => new StressSample { S = i, Stage = StressStageKind.Cpu, CpuTemp = 80, CpuClock = 4500 }).ToList(),
        WindowsEvents = events ?? [],
    };

    [Fact]
    public void Clean_run_is_stable()
    {
        var r = Result();
        StressAnalyzer.Analyze(r);
        Assert.Equal(StressVerdict.Stable, r.Verdict);
        Assert.DoesNotContain(r.Findings, f => f.Level != FindingLevel.Info);
    }

    [Fact]
    public void Cpu_errors_mean_unstable()
    {
        var r = Result(cpuErrors: 3);
        StressAnalyzer.Analyze(r);
        Assert.Equal(StressVerdict.Unstable, r.Verdict);
        var f = Assert.Single(r.Findings, x => x.Code == "cpu_errors");
        Assert.Equal(FindingLevel.Critical, f.Level);
        Assert.Contains("Curve Optimizer", f.TextEn);
    }

    [Fact]
    public void Whea_event_means_unstable_even_without_errors()
    {
        var r = Result(events: [new StressEvent(DateTimeOffset.UtcNow, "System", "Microsoft-Windows-WHEA-Logger", 19, "Warning", "corrected")]);
        StressAnalyzer.Analyze(r);
        Assert.Equal(StressVerdict.Unstable, r.Verdict);
        Assert.Contains(r.Findings, f => f.Code == "whea_errors");
    }

    [Fact]
    public void Hot_clock_drop_is_thermal_throttling()
    {
        var samples = Enumerable.Range(0, 90).Select(i => new StressSample
        {
            S = i, Stage = StressStageKind.Cpu, CpuTemp = i < 20 ? 85 : 97, CpuClock = i < 20 ? 5000 : 3800,
        });
        var r = Result(samples: samples);
        StressAnalyzer.Analyze(r);
        Assert.Contains(r.Findings, f => f.Code == "cpu_thermal_throttling");
        Assert.Equal(StressVerdict.StableWithWarnings, r.Verdict);
    }

    [Fact]
    public void Cool_clock_drop_is_power_limit()
    {
        var samples = Enumerable.Range(0, 90).Select(i => new StressSample
        {
            S = i, Stage = StressStageKind.Cpu, CpuTemp = 75, CpuClock = i < 20 ? 5000 : 3800,
        });
        var r = Result(samples: samples);
        StressAnalyzer.Analyze(r);
        Assert.Contains(r.Findings, f => f.Code == "cpu_power_limit" && f.Level == FindingLevel.Info);
        Assert.Equal(StressVerdict.Stable, r.Verdict);
    }

    [Fact]
    public void Report_has_fixed_sections_and_json_round_trips()
    {
        var r = Result(cpuErrors: 1);
        StressAnalyzer.Analyze(r);
        var md = StressReportWriter.ToMarkdown(r);
        foreach (var h in new[] { "# 50cal stress test report: Unstable", "## Summary", "## Findings", "## Stages", "## Sensors per stage", "## Windows events during the test", "## Method", "## For the AI" })
            Assert.Contains(h, md);
        Assert.Contains("cpu_errors", md);

        var dir = Path.Combine(Path.GetTempPath(), "stress-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var path = StressReportWriter.Write(r, dir);
            Assert.True(File.Exists(path));
            var back = StressReportWriter.ReadJson(Path.Combine(Path.GetDirectoryName(path)!, "report.json"));
            Assert.NotNull(back);
            Assert.Equal(StressVerdict.Unstable, back!.Verdict);
            Assert.Equal(1, back.Stages[0].Workloads[0].Errors);
            Assert.Equal(r.Stages[0].Sensors["cpu_temp_c"].Max, back.Stages[0].Sensors["cpu_temp_c"].Max);
            Assert.Contains("\"verdict\": \"Unstable\"", File.ReadAllText(Path.Combine(Path.GetDirectoryName(path)!, "report.json")));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
