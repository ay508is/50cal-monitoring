using System.Text;
using FiftyCal.BlackBox.Reporting;

namespace FiftyCal.BlackBox.Tests;

/// <summary>Crash context of an Unreal Engine 5 GPU crash, cut down from a real one (identifiers replaced).</summary>
internal static class GameCrashFixtures
{
    public const string Xml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <FGenericCrashContext>
        <RuntimeProperties>
        <CrashVersion>3</CrashVersion>
        <CrashGUID>UECC-Windows-5E7EC14A_0000</CrashGUID>
        <IsEnsure>false</IsEnsure>
        <IsStall>false</IsStall>
        <IsAssert>false</IsAssert>
        <CrashType>GPUCrash</CrashType>
        <ErrorMessage>Aftermath crash dump</ErrorMessage>
        <ProcessId>8044</ProcessId>
        <SecondsSinceStart>496</SecondsSinceStart>
        <GameName>UE-Skyforge</GameName>
        <ExecutableName>SkyforgeClient-Win64-Shipping</ExecutableName>
        <EngineVersion>5.7.4-548173+++Skyforge+Live</EngineVersion>
        <BaseDir>F:/Steam/steamapps/common/Skyforge/Binaries/Win64/</BaseDir>
        <MachineId>BA644FEA44963F86A5AFEB8FC0C6A74F</MachineId>
        <EpicAccountId>db9daf2eb9614f1790f6e33d771f41a0</EpicAccountId>
        <Misc.CPUBrand>13th Gen Intel(R) Core(TM) i7-13700HX</Misc.CPUBrand>
        <Misc.PrimaryGPUBrand>NVIDIA GeForce RTX 4060 Laptop GPU</Misc.PrimaryGPUBrand>
        <Misc.IsStuck>true</Misc.IsStuck>
        <MemoryStats.bIsOOM>0</MemoryStats.bIsOOM>
        <CallStack></CallStack>
        </RuntimeProperties>
        <PlatformProperties>
        <IsRunningOnBattery>true</IsRunningOnBattery>
        </PlatformProperties>
        <EngineData>
        <RHI.Aftermath>true</RHI.Aftermath>
        <RHI.RHIName>D3D12</RHI.RHIName>
        <RHI.AdapterName>NVIDIA GeForce RTX 4060 Laptop GPU</RHI.AdapterName>
        <RHI.UserDriverVersion>621.47</RHI.UserDriverVersion>
        <RHI.DriverDate>11-28-2026</RHI.DriverDate>
        </EngineData>
        </FGenericCrashContext>
        """;

    public const string Log = """
        [2026.12.13-20.01.50:100][812]LogNet: Display: something normal
        [2026.12.13-20.01.58:900][901]LogD3D12RHI: Error: GPU crash detected: DXGI_ERROR_DEVICE_HUNG
        [2026.12.13-20.01.58:901][901]LogNvidiaAftermath: Aftermath crash dump written
        [2026.12.13-20.01.59:000][901]LogWindows: Error: Fatal error!
        """;

    public static IReadOnlyList<string> LogLines => GameCrashLocator.ErrorLines(Log);

    public static GameCrash Parse(DateTimeOffset time, string folder, IReadOnlyList<string> gpuDumps, IReadOnlyList<string> logLines) =>
        GameCrashLocator.Parse(Xml, folder, time, gpuDumps, logLines);

    /// <summary>A fake .nv-gpudmp: binary header, encrypted-looking payload, crash context XML at the end (as Unreal writes it).</summary>
    public static byte[] GpuDump()
    {
        var payload = new byte[4096];
        new Random(1).NextBytes(payload);
        return [0xCD, 0xF6, 0xDF, 0x6C, 2, 0, 0, 0, .. payload, .. Encoding.UTF8.GetBytes(Xml), 0, 0];
    }
}

public sealed class GameCrashTests : IDisposable
{
    private readonly string _dir = TestData.TempDir();

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void ParsesUnrealCrashContext()
    {
        var c = GameCrashFixtures.Parse(TestData.T0, "x", [], []);
        Assert.Equal("Skyforge", c.Game);
        Assert.Equal("SkyforgeClient-Win64-Shipping", c.Executable);
        Assert.Equal("GPUCrash", c.CrashType);
        Assert.True(c.IsGpuCrash);
        Assert.True(c.OnBattery);
        Assert.True(c.ThreadStuck);
        Assert.False(c.OutOfMemory);
        Assert.Equal("D3D12", c.Rhi);
        Assert.Equal("621.47", c.GpuDriverVersion);
        Assert.Equal(496, c.SecondsSinceStart);
        Assert.Empty(c.CallStack);
    }

    [Fact]
    public void ReadsTheXmlEmbeddedInAnAftermathDump()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "D3D12.0.2026.12.13-20.01.59.nv-gpudmp");
        File.WriteAllBytes(path, GameCrashFixtures.GpuDump());
        var c = GameCrashLocator.TryReadGpuDump(path);
        Assert.NotNull(c);
        Assert.Equal("Skyforge", c!.Game);
        Assert.Equal([path], c.GpuDumps);
        Assert.True(c.OnBattery);
    }

    [Fact]
    public void FindsCrashFoldersInLocalAppDataAndKeepsLogErrors()
    {
        var crashDir = Path.Combine(_dir, "Skyforge", "Saved", "Crashes", "UECC-Windows-5E7EC14A_0000");
        Directory.CreateDirectory(crashDir);
        File.WriteAllText(Path.Combine(crashDir, "CrashContext.runtime-xml"), GameCrashFixtures.Xml);
        File.WriteAllText(Path.Combine(crashDir, "Skyforge.log"), GameCrashFixtures.Log);
        File.WriteAllBytes(Path.Combine(crashDir, "D3D12.0.2026.12.13-20.01.59.nv-gpudmp"), GameCrashFixtures.GpuDump());
        // A game without crashes and an unrelated folder.
        Directory.CreateDirectory(Path.Combine(_dir, "OtherGame", "Saved", "Logs"));
        Directory.CreateDirectory(Path.Combine(_dir, "Temp"));

        var now = DateTimeOffset.UtcNow;
        var found = new GameCrashLocator(() => [_dir]).Find(now.AddMinutes(-10), now.AddMinutes(1));

        var c = Assert.Single(found);
        Assert.Equal("Skyforge", c.Game);
        Assert.Single(c.GpuDumps);
        Assert.Equal(3, c.LogLines.Count);
        Assert.StartsWith("[2026.12.13-20.01.58:900] LogD3D12RHI: Error: GPU crash detected", c.LogLines[0]);

        // Outside the window: nothing.
        Assert.Empty(new GameCrashLocator(() => [_dir]).Find(now.AddDays(-3), now.AddDays(-2)));
    }

    private static IncidentReport Analyze(IReadOnlyList<SystemEvent> events, IReadOnlyList<MetricSample> samples)
    {
        var crash = GameCrashFixtures.Parse(TestData.T0.AddSeconds(100), "x", ["d.nv-gpudmp"], []);
        var ctx = TestData.Context(IncidentTrigger.LiveEvent, events, samples, rebooted: null) with { IncidentTime = crash.Time, GameCrashes = [crash] };
        return CrashCorrelator.Analyze(ctx, "PC", "Windows", TestData.T0.AddSeconds(160));
    }

    [Fact]
    public void GpuCrashOnChargerIgnoresTheEnginesBatteryFlag()
    {
        // The real case: Unreal said IsRunningOnBattery=true, the battery sensor showed 0 W (charger, battery full).
        var (report, _) = ReportFormatTests.GameGpuCrash();
        Assert.Equal(IncidentType.GpuDriverTimeout, report.Type);
        Assert.StartsWith("game-gpu-crash:", report.Hypotheses[0].Id);
        Assert.DoesNotContain(report.Hypotheses, h => h.Id == "on-battery");
        Assert.DoesNotContain(report.Hypotheses, h => h.Id == "gpu-timeout"); // no Windows TDR event: do not claim one
        Assert.Contains(report.Facts, f => f.Contains("false positive", StringComparison.Ordinal));
        Assert.DoesNotContain(report.Facts, f => f.Contains("was running on battery", StringComparison.Ordinal));
        Assert.Contains(report.Facts, f => f.Contains("driver 621.47", StringComparison.Ordinal));
    }

    [Fact]
    public void KernelPowerEventDecidesThePowerSource()
    {
        var samples = Enumerable.Range(0, 120).Select(i => TestData.Sample(i)).ToList();
        var toAc = TestData.Event("System", "Microsoft-Windows-Kernel-Power", 105, "Information", TestData.T0.AddSeconds(50), null, ("AcOnline", "true"));
        Assert.DoesNotContain(Analyze([toAc], samples).Hypotheses, h => h.Id == "on-battery");

        var toBattery = TestData.Event("System", "Microsoft-Windows-Kernel-Power", 105, "Information", TestData.T0.AddSeconds(50), null, ("AcOnline", "false"));
        var onBattery = Analyze([toBattery], samples);
        Assert.Contains(onBattery.Hypotheses, h => h.Id == "on-battery" && h.Confidence >= 0.5);
        Assert.Contains(onBattery.Facts, f => f.Contains("confirmed: Windows Kernel-Power 105", StringComparison.Ordinal));
    }

    [Fact]
    public void BatterySensorDischargingConfirmsBattery()
    {
        var samples = Enumerable.Range(0, 120).Select(i => TestData.WithBattery(TestData.Sample(i), "Discharge Rate", 85)).ToList();
        Assert.Contains(Analyze([], samples).Hypotheses, h => h.Id == "on-battery" && h.Confidence >= 0.5);
    }

    [Fact]
    public void EngineBatteryFlagAloneIsOnlyALowGuess()
    {
        var h = Assert.Single(Analyze([], []).Hypotheses, x => x.Id == "on-battery");
        Assert.True(h.Confidence < 0.2);
        Assert.Contains(h.NextSteps, s => s.Contains("powercfg /batteryreport", StringComparison.Ordinal));
    }

    [Fact]
    public void DocumentKeepsNoAccountIdentifiers()
    {
        var (report, context) = ReportFormatTests.GameGpuCrash();
        var doc = ReportDocumentBuilder.Build(report, context, new ReportBuildOptions { MachineName = "GAMING-PC", RamGb = 32 });
        var json = ReportWriter.ToJson(doc);
        Assert.DoesNotContain("BA644FEA", json);
        Assert.DoesNotContain("db9daf2e", json);
        Assert.DoesNotContain("Player", json);
        Assert.Equal("SkyforgeClient-Win64-Shipping.exe", doc.Incident.Process);
        var g = Assert.Single(doc.GameCrashes);
        Assert.True(g.GpuCrash);
        Assert.Contains("## Game crash reports", ReportWriter.ToMarkdown(doc));
        Assert.Contains(doc.Evidence, e => e.Source == "game crash report");
    }

    [Fact]
    public async Task RecorderReportsANewGameCrashWithoutAnyWindowsEvent()
    {
        var time = new ManualTime(TestData.T0);
        var locator = new FakeGameCrashes();
        using var r = new BlackBoxRecorder(
            new BlackBoxOptions { DataDirectory = _dir, FallbackDataDirectory = _dir + "-fb", JournalFlushInterval = TimeSpan.Zero, LateDumpWait = TimeSpan.Zero },
            new FakeEventSource(), watcher: null, new NoDumps(), time: time, bootTime: () => TestData.T0.AddHours(-1), gameCrashes: locator);
        r.Start();
        IncidentReportFiles? raised = null;
        r.IncidentRecorded += f => raised = f;

        for (var i = 0; i < 30; i++) { time.Now = TestData.T0.AddSeconds(i); r.Record(TestData.Sample(i)); }
        if (r.GameCrashScanTask is { } first) await first;
        Assert.Null(raised);

        locator.Crashes.Add(GameCrashFixtures.Parse(TestData.T0.AddSeconds(40), Path.Combine(_dir, "crash1"), ["d.nv-gpudmp"], []));
        for (var i = 30; i < 70; i++) { time.Now = TestData.T0.AddSeconds(i); r.Record(TestData.Sample(i)); }
        time.Now = TestData.T0.AddSeconds(70);
        r.Record(TestData.Sample(70));
        await r.GameCrashScanTask!;

        Assert.NotNull(raised);
        Assert.Equal(IncidentType.GpuDriverTimeout, raised!.Report.Type);
        Assert.Equal(TestData.T0.AddSeconds(40), raised.Report.IncidentTime);
        Assert.Contains("gpu_tdr", File.ReadAllText(raised.JsonPath));

        // The same crash is not reported again on the next scan.
        raised = null;
        time.Now = TestData.T0.AddSeconds(140);
        r.Record(TestData.Sample(140));
        await r.GameCrashScanTask!;
        Assert.Null(raised);
        if (Directory.Exists(_dir + "-fb")) Directory.Delete(_dir + "-fb", true);
    }

    private sealed class FakeGameCrashes : IGameCrashLocator
    {
        public List<GameCrash> Crashes { get; } = [];
        public IReadOnlyList<GameCrash> Find(DateTimeOffset from, DateTimeOffset to) => Crashes.Where(c => c.Time >= from && c.Time <= to).ToList();
    }
}
