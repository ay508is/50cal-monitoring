using FiftyCal.BlackBox.Reporting;

namespace FiftyCal.BlackBox.Tests;

public sealed class RecorderTests : IDisposable
{
    private readonly string _dir = TestData.TempDir();

    private string Fallback => Path.Combine(_dir + "-fallback");

    private BlackBoxRecorder NewRecorder(ManualTime time, DateTimeOffset boot, params SystemEvent[] events) =>
        new(new BlackBoxOptions { DataDirectory = _dir, FallbackDataDirectory = Fallback, JournalFlushInterval = TimeSpan.Zero, LateDumpWait = TimeSpan.Zero },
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

    [Fact]
    public async Task UnwritableFolderFallsBackAndNeverThrows()
    {
        // A file where the primary folder should be: CreateDirectory fails like a folder without write access.
        File.WriteAllText(_dir, "not a folder");
        var time = new ManualTime(TestData.T0);
        var r = NewRecorder(time, TestData.T0.AddHours(-1));

        Assert.Null(r.Start());
        Assert.Equal(Fallback, r.DataDirectory);
        r.Record(TestData.Sample(0));
        var files = await r.DumpAsync("manual");
        Assert.StartsWith(Fallback, files.Directory);

        // The marker becomes unwritable while running: a folder where the temp file goes makes the write fail
        // on every OS (the journal stays open, so the folder itself cannot be removed on Windows).
        Directory.CreateDirectory(Path.Combine(Fallback, "session.json.tmp"));
        r.Stop();
        r.Dispose();
        r.Dispose();
    }

    [Fact]
    public void NoWritableFolderMeansMemoryOnly()
    {
        File.WriteAllText(_dir, "x");
        File.WriteAllText(Fallback, "x");
        using var r = NewRecorder(new ManualTime(TestData.T0), TestData.T0.AddHours(-1));
        Assert.Null(r.Start());
        Assert.Null(r.DataDirectory);
        r.Record(TestData.Sample(0));
        Assert.Single(r.Recent);
    }

    [Fact]
    public void CrashInReadOnlyFolderIsReportedOnce()
    {
        var time = new ManualTime(TestData.T0);
        var crashed = NewRecorder(time, TestData.T0.AddHours(-1));
        crashed.Start();
        for (var i = 0; i < 5; i++) crashed.Record(TestData.Sample(i));
        crashed.Dispose(); // ends cleanly...
        // ...but pretend it crashed: put a "running" marker back, as a crash would leave it.
        File.WriteAllText(Path.Combine(_dir, "session.json"),
            "{\"sessionId\":\"abc\",\"startedAt\":\"2026-12-13T20:00:00+00:00\",\"bootTime\":\"2026-12-13T19:00:00+00:00\",\"state\":\"running\"}");
        // The marker cannot be reset by the next run: make the primary folder unusable for writing the marker.
        var markerDir = Path.Combine(_dir, "session.probe.json");
        Directory.CreateDirectory(markerDir); // a folder where the probe file goes -> write fails

        time.Now = TestData.T0.AddMinutes(5);
        using (var next = NewRecorder(time, TestData.T0.AddMinutes(4)))
        {
            Assert.NotNull(next.Start());
            Assert.Equal(Fallback, next.DataDirectory);
        }
        using (var again = NewRecorder(time, TestData.T0.AddMinutes(4)))
            Assert.Null(again.Start()); // already handled
    }

    public void Dispose()
    {
        foreach (var p in new[] { _dir, Fallback })
        {
            try { if (File.Exists(p)) File.Delete(p); else if (Directory.Exists(p)) Directory.Delete(p, true); } catch (IOException) { }
        }
    }
}
