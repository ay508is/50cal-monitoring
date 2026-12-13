namespace FiftyCal.BlackBox.Tests;

public sealed class CorrelatorTests
{
    private static List<MetricSample> Samples(int count, float gpuTemp = 70, float ramLoad = 60) =>
        Enumerable.Range(0, count).Select(i => TestData.Sample(i, gpuTemp: gpuTemp, ramLoad: ramLoad)).ToList();

    private static IncidentReport Analyze(IncidentContext ctx) =>
        CrashCorrelator.Analyze(ctx, "PC", "Windows 11", TestData.T0.AddHours(1));

    [Fact]
    public void BsodWithTdrPointsToGpu()
    {
        var samples = Samples(60);
        var events = new[]
        {
            TestData.Event("System", "Display", 4101, "Warning", TestData.T0.AddSeconds(55), "Display driver nvlddmkm stopped responding and has successfully recovered."),
            TestData.Event("System", "Microsoft-Windows-Kernel-Power", 41, "Critical", TestData.T0.AddMinutes(2), null, ("BugcheckCode", "278"), ("PowerButtonTimestamp", "0")),
            TestData.Event("System", "Microsoft-Windows-WER-SystemErrorReporting", 1001, "Error", TestData.T0.AddMinutes(2), null, ("param1", "0x00000116 (0x1, 0x2, 0x3, 0x4)"), ("param2", @"C:\Windows\Minidump\121326-1.dmp")),
        };
        var r = Analyze(TestData.Context(IncidentTrigger.PreviousSessionEndedUnexpectedly, events, samples));

        Assert.Equal(IncidentType.Bsod, r.Type);
        Assert.Equal(CauseCategory.Gpu, r.Hypotheses[0].Category);
        Assert.Contains(r.Facts, f => f.Contains("VIDEO_TDR_FAILURE"));
        Assert.Contains(r.Facts, f => f.Contains(@"Minidump\121326-1.dmp"));
    }

    [Fact]
    public void PowerLossWithHotGpuSuggestsThermal()
    {
        var samples = Samples(60, gpuTemp: 92);
        var events = new[]
        {
            TestData.Event("System", "Microsoft-Windows-Kernel-Power", 41, "Critical", TestData.T0.AddMinutes(3), null, ("BugcheckCode", "0"), ("PowerButtonTimestamp", "0")),
        };
        var r = Analyze(TestData.Context(IncidentTrigger.PreviousSessionEndedUnexpectedly, events, samples));

        Assert.Equal(IncidentType.PowerLossOrHardReset, r.Type);
        Assert.Equal("thermal-shutdown", r.Hypotheses[0].Id);
        Assert.Contains(r.Hypotheses, h => h.Id == "psu-overload"); // GPU load 95% before power-off
    }

    [Fact]
    public void PowerButtonMeansFreeze()
    {
        var events = new[]
        {
            TestData.Event("System", "Microsoft-Windows-Kernel-Power", 41, "Critical", TestData.T0.AddMinutes(3), null, ("BugcheckCode", "0"), ("PowerButtonTimestamp", "133789000000")),
        };
        var r = Analyze(TestData.Context(IncidentTrigger.PreviousSessionEndedUnexpectedly, events, Samples(10)));
        Assert.Equal(IncidentType.FreezeThenPowerButton, r.Type);
        Assert.Equal("freeze", r.Hypotheses[0].Id);
    }

    [Fact]
    public void AppCrashInGpuDriverModule()
    {
        var crash = TestData.Event("Application", "Application Error", 1000, "Error", TestData.T0.AddSeconds(30), null,
            ("AppName", "Game.exe"), ("ModuleName", "nvwgf2umx.dll"), ("ExceptionCode", "0xc0000005"));
        var r = Analyze(TestData.Context(IncidentTrigger.LiveEvent, new[] { crash }, Samples(30), rebooted: null, triggerEvent: crash));

        Assert.Equal(IncidentType.AppCrash, r.Type);
        Assert.StartsWith("app-gpu-driver", r.Hypotheses[0].Id);
        Assert.Contains("access violation", r.Hypotheses[0].Evidence[0]);
    }

    [Fact]
    public void MonitorStoppedWithoutRebootIsNotASystemCrash()
    {
        var r = Analyze(TestData.Context(IncidentTrigger.PreviousSessionEndedUnexpectedly, Array.Empty<SystemEvent>(), Samples(10), rebooted: false));
        Assert.Equal(IncidentType.MonitorStoppedOnly, r.Type);
        Assert.Equal("monitor-only", r.Hypotheses.Single().Id);
    }

    [Fact]
    public void SummarizerFlagsAndDropsPerCoreSensors()
    {
        var samples = Enumerable.Range(0, 120).Select(i => TestData.Sample(i, gpuTemp: 60 + i / 4f, ramLoad: 97)).ToList();
        var m = MetricsSummarizer.Summarize(samples, TimeSpan.FromSeconds(60), new Thresholds(), 20);
        Assert.Equal(61, m.SampleCount);
        Assert.DoesNotContain(m.Sensors, s => s.Name == "CPU Core #1");
        var ram = m.Sensors.Single(s => s.Id == "/ram/load/0");
        Assert.NotNull(ram.Flag);
        Assert.All(m.Sensors.Take(2), s => Assert.NotNull(s.Flag)); // flagged first
        var gpuTemp = m.Sensors.Single(s => s.Id == "/gpu-nvidia/0/temperature/0");
        Assert.NotNull(gpuTemp.Series);
        Assert.True(gpuTemp.Series!.Count <= 21);
        Assert.Equal(gpuTemp.Last, gpuTemp.Series[^1]);
        Assert.Null(m.Sensors.Single(s => s.Id == "/amdcpu/0/load/0").Series); // flat line: no series
    }

    [Fact]
    public void MissingCpuTemperatureIsReportedAsGap()
    {
        var samples = Enumerable.Range(0, 10).Select(i =>
        {
            var s = TestData.Sample(i);
            return s with { Readings = s.Readings.Select(r => r.HardwareType == "Cpu" && r.SensorType == "Temperature" ? r with { Value = null } : r).ToList() };
        }).ToList();
        var gaps = MetricsSummarizer.DetectGaps(samples);
        Assert.Contains(gaps, g => g.StartsWith("CPU temperature"));
        Assert.Contains(gaps, g => g.StartsWith("CPU clocks"));

        var kp41 = TestData.Event("System", "Microsoft-Windows-Kernel-Power", 41, "Critical", TestData.T0.AddMinutes(3), null, ("BugcheckCode", "0"));
        var ctx = TestData.Context(IncidentTrigger.PreviousSessionEndedUnexpectedly, new[] { kp41 }, samples) with { DataGaps = gaps };
        var r = Analyze(ctx);
        Assert.Contains(r.Hypotheses, h => h.Id == "thermal-unknown");
        Assert.Contains("## Data gaps", FiftyCal.BlackBox.Reporting.ReportWriter.ToMarkdown(r));
    }
}

public class GameFrameFlagTests
{
    private static MetricSample Fps(int second, float fps, float stutters = 0) =>
        new(TestData.T0.AddSeconds(second), new[]
        {
            new SensorReading("Game", "Game.exe", "Fps", "FPS", "/fps/game.exe/fps", fps, "FPS"),
            new SensorReading("Game", "Game.exe", "Stutter", "Stutters", "/fps/game.exe/stutters", stutters, "count"),
        });

    [Fact]
    public void FreezeBeforeCrashIsFlaggedAndBecomesAFact()
    {
        var samples = Enumerable.Range(0, 60).Select(i => Fps(i, i < 52 ? 140 : 0)).ToList();
        var m = MetricsSummarizer.Summarize(samples, TimeSpan.FromMinutes(2), new Thresholds(), 40);
        var fps = m.Sensors.Single(s => s.Id == "/fps/game.exe/fps");
        Assert.Contains("presented no frames", fps.Flag);
        Assert.DoesNotContain("froze", fps.Flag);
        Assert.Contains("8 sample", fps.Flag);
        Assert.NotNull(fps.Series);

        var report = CrashCorrelator.Analyze(TestData.Context(IncidentTrigger.PreviousSessionEndedUnexpectedly, Array.Empty<SystemEvent>(), samples), "pc", "win", TestData.T0);
        Assert.Contains(report.Facts, f => f.Contains("Game.exe presented no frames"));
    }

    [Fact]
    public void FpsDropAndStuttersFlagged()
    {
        var samples = Enumerable.Range(0, 60).Select(i => Fps(i, i < 55 ? 120 : 30, i % 4 == 0 ? 1 : 0)).ToList();
        var m = MetricsSummarizer.Summarize(samples, TimeSpan.FromMinutes(2), new Thresholds(), 40);
        Assert.Contains("fell to 30", m.Sensors.Single(s => s.Name == "FPS").Flag);
        Assert.Contains("15 stutters", m.Sensors.Single(s => s.Name == "Stutters").Flag);
    }

    [Fact]
    public void SteadyGameNotFlagged()
    {
        var samples = Enumerable.Range(0, 60).Select(i => Fps(i, 60 + i % 3)).ToList();
        var m = MetricsSummarizer.Summarize(samples, TimeSpan.FromMinutes(2), new Thresholds(), 40);
        Assert.Empty(m.Flagged);
    }
}
