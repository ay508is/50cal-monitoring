using FiftyCal.BlackBox.Reporting;

namespace FiftyCal.BlackBox.Tests;

public sealed class RecorderTests : IDisposable
{
    private readonly string _dir = TestData.TempDir();

    private BlackBoxRecorder NewRecorder(ManualTime time, DateTimeOffset boot, params SystemEvent[] events) =>
        new(new BlackBoxOptions { DataDirectory = _dir, JournalFlushInterval = TimeSpan.Zero },
            new FakeEventSource(events), watcher: null, new NoDumps(), time: time, bootTime: () => boot);

    [Fact]
    public void CleanStopProducesNoReport()
    {
        var time = new ManualTime(TestData.T0);
        using (var r = NewRecorder(time, TestData.T0.AddHours(-1)))
        {
            Assert.Null(r.Start());
            r.Record(TestData.Sample(0));
            r.Stop();
        }
        using var again = NewRecorder(time, TestData.T0.AddHours(-1));
        Assert.Null(again.Start());
    }

    [Fact]
    public void UncleanEndIsReportedAtNextStartWithJournalMetrics()
    {
        var time = new ManualTime(TestData.T0);
        var crashed = NewRecorder(time, TestData.T0.AddHours(-1));
        crashed.Start();
        for (var i = 0; i < 90; i++) crashed.Record(TestData.Sample(i, gpuTemp: 60 + i / 3f));
        // No Stop(): simulate the PC losing power.

        var boot = TestData.T0.AddMinutes(4);
        time.Now = TestData.T0.AddMinutes(5);
        var kp41 = TestData.Event("System", "Microsoft-Windows-Kernel-Power", 41, "Critical", boot.AddSeconds(20), null, ("BugcheckCode", "0"), ("PowerButtonTimestamp", "0"));
        using var next = NewRecorder(time, boot, kp41);
        var files = next.Start();

        Assert.NotNull(files);
        Assert.Equal(IncidentType.PowerLossOrHardReset, files!.Report.Type);
        Assert.Equal(TestData.T0.AddSeconds(89), files.Report.IncidentTime);
        Assert.True(files.Report.Metrics.SampleCount > 60);
        var md = File.ReadAllText(files.MarkdownPath);
        Assert.Contains("Kernel-Power 41", md);
        Assert.Contains("thermal", md, StringComparison.OrdinalIgnoreCase); // GPU reached ~89.7 °C
        Assert.True(File.Exists(files.JsonPath));
        Assert.Contains("\"type\": \"PowerLossOrHardReset\"", File.ReadAllText(files.JsonPath));
        crashed.Dispose();
    }

    [Fact]
    public async Task ManualDumpUsesMemoryRing()
    {
        var time = new ManualTime(TestData.T0.AddSeconds(10));
        using var r = NewRecorder(time, TestData.T0.AddHours(-1));
        r.Start();
        for (var i = 0; i < 10; i++) r.Record(TestData.Sample(i));
        IncidentReportFiles? raised = null;
        r.IncidentRecorded += f => raised = f;

        var files = await r.DumpAsync("user pressed hotkey");

        Assert.Same(files, raised);
        Assert.Equal(IncidentType.ManualSnapshot, files.Report.Type);
        Assert.Equal(10, files.Report.Metrics.SampleCount);
        Assert.StartsWith(Path.Combine(_dir, "reports"), files.Directory);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }
}
