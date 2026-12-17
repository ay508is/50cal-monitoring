using System.Text.Json;
using FiftyCal.BlackBox.Reporting;
using FiftyCal.Sessions;
using FiftyCal.Stress;
using Json.Schema;

namespace FiftyCal.BlackBox.Tests;

/// <summary>
/// Report format v2 (docs/report-format.md): JSON Schema, privacy, size budget, context from the other features,
/// and the examples in docs/report-format/examples (regenerate with FIFTYCAL_WRITE_EXAMPLES=1 dotnet test).
/// </summary>
public sealed class ReportFormatTests : IDisposable
{
    private readonly string _dir = TestData.TempDir();

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static readonly DateTimeOffset T0 = TestData.T0.AddSeconds(119);

    // ------------------------------------------------------------------ examples

    /// <summary>BSOD 0x116 in nvlddmkm.sys during a game, after GPU temperature warnings; stress test 3 days earlier.</summary>
    internal static (IncidentReport Report, ReportContext Context) BsodInGame()
    {
        var samples = Enumerable.Range(0, 120).Select(i => TestData.Sample(i, gpuTemp: 76 + i * 0.1f, gpuLoad: 97, cpuTemp: 84 + i % 5)).ToList();
        var stack = new[] { FakeDump.NvBase + 0x1F00, FakeDump.NvBase + 0x1F00, FakeDump.NtBase + 0x500 };
        var info = FakeDump.Read(FakeDump.Build(0x116, [0xFFFFB00012345010UL, FakeDump.NvBase + 0x1F2A30, 0xFFFFFFFFC000009AUL, 4], stack: stack, crashTime: T0.AddSeconds(1)));
        var dump = new CrashDump(@"C:\Windows\Minidump\121326-15187-01.dmp", DumpKind.KernelMinidump, T0.AddSeconds(95), 2_400_000, info);
        var events = new[]
        {
            TestData.Event("System", "Display", 4101, "Warning", T0.AddSeconds(-41), null, ("param1", "nvlddmkm")),
            TestData.Event("System", "Microsoft-Windows-WHEA-Logger", 17, "Warning", T0.AddSeconds(-300), null, ("ErrorSource", "PCI Express")),
            TestData.Event("System", "Microsoft-Windows-WHEA-Logger", 17, "Warning", T0.AddSeconds(-120), null, ("ErrorSource", "PCI Express")),
            TestData.Event("System", "Microsoft-Windows-Kernel-Power", 41, "Critical", T0.AddSeconds(75), null, ("BugcheckCode", "278"), ("PowerButtonTimestamp", "0")),
            TestData.Event("System", "Microsoft-Windows-WER-SystemErrorReporting", 1001, "Error", T0.AddSeconds(110), null,
                ("param1", "0x00000116 (0xffffb00012345010, 0xfffff804711f2a30, 0xffffffffc000009a, 0x0000000000000004)"),
                ("param2", @"C:\Windows\Minidump\121326-15187-01.dmp")),
        };
        var ctx = TestData.Context(IncidentTrigger.PreviousSessionEndedUnexpectedly, events, samples) with
        {
            Reason = "previous monitoring session did not end cleanly",
            Dumps = [dump],
            BootTime = T0.AddSeconds(60),
        };
        var report = CrashCorrelator.Analyze(ctx, "GAMING-PC", "Microsoft Windows 10.0.26100", T0.AddSeconds(130));
        var context = new ReportContext
        {
            Alerts =
            [
                new AlertRecord(T0.AddSeconds(-600), "gpu-temp", "warning", "Видеокарта греется", "GPU 86 °C (порог 85 °C)", "Cyberpunk2077.exe"),
                new AlertRecord(T0.AddSeconds(-280), "gpu-temp", "warning", "Видеокарта греется", "GPU 87 °C (порог 85 °C)", "Cyberpunk2077.exe"),
                new AlertRecord(T0.AddSeconds(-41), "system-event", "critical", "Сброс видеодрайвера", "Display 4101: nvlddmkm перезапущен", "Cyberpunk2077.exe"),
            ],
            GameSession = new GameSessionRecord("Cyberpunk2077.exe", "20261213-191512_Cyberpunk2077", T0.AddMinutes(-44), T0.AddSeconds(-50), EndReasons.Interrupted,
                71.4, 48.2, 312, 3, [new FindingRef { Level = "warning", Code = "gpu-hot", Text = "GPU above 85 °C for 9 minutes." }],
                @"C:\ProgramData\FiftyCal\sessions\Cyberpunk2077\20261213-191512_Cyberpunk2077.json",
                new FiftyCal.Core.Games.GameGraphics
                {
                    DriverProfile = "Cyberpunk 2077",
                    DriverSettings =
                    [
                        new("Max frame rate", "141 FPS (game profile, set by 50cal)"),
                        new("DLSS Super Resolution preset override", "Latest (game profile, set by 50cal)"),
                    ],
                    TunedAt = T0.AddDays(-1),
                    Notes = ["Reading REDengine configs is not supported yet"],
                }),
            LastStressTest = new StressRecord(T0.AddDays(-3).AddHours(-2), "quick", "StableWithWarnings", "Stable with warnings", "Completed",
                [new FindingRef { Level = "warning", Code = "gpu-throttle", Text = "GPU clock dropped 12% at 87 °C: thermal throttling." }],
                @"C:\Users\Player\AppData\Local\FiftyCal\stress\stress-20261210-190000\report.json"),
            PreviousReports = [(T0.AddDays(-6), "bsod"), (T0.AddDays(-2), "gpu_tdr")],
            RecentChanges =
            [
                new(T0.AddDays(-9), [new("windows", "Windows", "Windows 11 Home 24H2 build 26100.2454", "Windows 11 Home 24H2 build 26100.2605")]),
            ],
        };
        return (report, context);
    }

    /// <summary>A game crashed to desktop (Application Error 1000, access violation in the NVIDIA user-mode driver).</summary>
    internal static (IncidentReport Report, ReportContext Context) AppCrash()
    {
        var samples = Enumerable.Range(0, 120).Select(i => TestData.Sample(i, gpuTemp: 71, gpuLoad: 92)).ToList();
        var crash = TestData.Event("Application", "Application Error", 1000, "Error", T0, null,
            ("AppName", "eldenring.exe"), ("AppVersion", "1.16.0.0"), ("ModuleName", "nvwgf2umx.dll"), ("ModuleVersion", "32.0.15.6614"),
            ("ExceptionCode", "c0000005"), ("FaultingOffset", "0x00000000009a1b2c"), ("AppPath", @"C:\Users\Player\Games\ELDEN RING\Game\eldenring.exe"));
        var ctx = TestData.Context(IncidentTrigger.LiveEvent, [crash], samples, rebooted: null, triggerEvent: crash) with { IncidentTime = T0, BootTime = T0.AddHours(-3), Reason = "AppCrash: Application Error 1000" };
        var report = CrashCorrelator.Analyze(ctx, "GAMING-PC", "Microsoft Windows 10.0.26100", T0.AddSeconds(6));
        var context = new ReportContext
        {
            GameSession = new GameSessionRecord("eldenring.exe", "20261213-183000_eldenring", T0.AddMinutes(-90), T0.AddSeconds(-2), EndReasons.InProgress,
                58.9, 41.0, 95, 0, [], @"C:\ProgramData\FiftyCal\sessions\_active\20261213-183000_eldenring.json"),
        };
        return (report, context);
    }

    /// <summary>
    /// An Unreal Engine 5 game hit a GPU crash on a laptop running on battery. The engine caught it (Aftermath dump,
    /// crash folder), so Windows logged nothing: the report comes only from the game crash report scan.
    /// Modeled on a real case (i7-13700HX + RTX 4060 Laptop, December 2026).
    /// </summary>
    internal static (IncidentReport Report, ReportContext Context) GameGpuCrash()
    {
        // Like the real case: the engine said "on battery", but the battery sensor shows the charger (0 W, not discharging).
        var samples = Enumerable.Range(0, 120).Select(i => TestData.WithBattery(TestData.Sample(i, gpuTemp: 66, gpuLoad: 88, cpuTemp: 88 + i % 9), "Charge/Discharge Rate", 0)).ToList();
        var crash = GameCrashFixtures.Parse(T0, @"C:\Users\Player\AppData\Local\Skyforge\Saved\Crashes\UECC-Windows-5E7EC14A_0000",
            [@"C:\Users\Player\AppData\Local\Skyforge\Saved\Crashes\UECC-Windows-5E7EC14A_0000\D3D12.0.2026.12.13-20.01.59.nv-gpudmp"],
            GameCrashFixtures.LogLines);
        var ctx = TestData.Context(IncidentTrigger.LiveEvent, [], samples, rebooted: null) with
        {
            IncidentTime = T0, BootTime = T0.AddHours(-2), Reason = "Game crash report: Skyforge (SkyforgeClient-Win64-Shipping.exe) GPUCrash (Aftermath crash dump)",
            GameCrashes = [crash],
        };
        var report = CrashCorrelator.Analyze(ctx, "GAMING-PC", "Microsoft Windows 10.0.26300", T0.AddSeconds(40));
        var context = new ReportContext
        {
            GameSession = new GameSessionRecord("SkyforgeClient-Win64-Shipping.exe", "20261213-195300_SkyforgeClient-Win64-Shipping", T0.AddSeconds(-500), T0.AddSeconds(-1),
                EndReasons.GameClosed, 87.2, 41.5, 140, 0, [], @"C:\ProgramData\FiftyCal\sessions\SkyforgeClient-Win64-Shipping\20261213-195300_SkyforgeClient-Win64-Shipping.json"),
            RecentChanges =
            [
                new(T0.AddDays(-2).AddHours(-3), [new("gpu-driver", "GPU driver (NVIDIA GeForce RTX 4060 Laptop GPU)", "566.14 (2024-12-10)", "572.16 (2025-01-30)")]),
            ],
        };
        return (report, context);
    }

    private static readonly ReportBuildOptions ExampleOptions = new() { MachineName = "GAMING-PC", RamGb = 31.3, ToolVersion = "0.2.0" };

    public static TheoryData<string> ExampleNames => new() { "bsod-in-game", "app-crash", "game-gpu-crash" };

    private static IncidentDocument Example(string name)
    {
        var (report, context) = name switch
        {
            "bsod-in-game" => BsodInGame(),
            "app-crash" => AppCrash(),
            "game-gpu-crash" => GameGpuCrash(),
            _ => throw new ArgumentException(name),
        };
        return ReportDocumentBuilder.Build(report, context, ExampleOptions);
    }

    [Theory]
    [MemberData(nameof(ExampleNames))]
    public void ExamplesMatchTheSchemaAndTheDocs(string name)
    {
        var doc = Example(name);
        var json = ReportWriter.ToJson(doc);
        AssertValid(json);

        var dir = Path.Combine(RepoRoot(), "docs", "report-format", "examples", name);
        var md = ReportWriter.ToMarkdown(doc);
        if (Environment.GetEnvironmentVariable("FIFTYCAL_WRITE_EXAMPLES") == "1")
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "report.json"), json);
            File.WriteAllText(Path.Combine(dir, "report.md"), md);
            return;
        }
        // The committed example must be what the code writes today (regenerate it when the format changes).
        Assert.Equal(Lf(json), Lf(File.ReadAllText(Path.Combine(dir, "report.json"))));
        // report.md shows T0 in local time: compare only where local time is UTC (CI, the cloud container).
        if (TimeZoneInfo.Local.BaseUtcOffset == TimeSpan.Zero && !TimeZoneInfo.Local.SupportsDaylightSavingTime)
            Assert.Equal(Lf(md), Lf(File.ReadAllText(Path.Combine(dir, "report.md"))));
    }

    [Fact]
    public void BsodReportHasEverySectionInOrder()
    {
        var doc = Example("bsod-in-game");
        Assert.Equal("2.2", doc.SchemaVersion);
        Assert.Equal("bsod", doc.Incident.Type);
        Assert.Equal("20261213-200159_bsod", doc.ReportId);
        Assert.True(doc.Incident.SystemRebooted);
        Assert.Equal(60, doc.Incident.BootTS);
        Assert.Contains("nvlddmkm.sys", doc.SuspectedCauses[0].Cause);
        Assert.All(doc.SuspectedCauses.SelectMany(c => c.EvidenceIds), id => Assert.Contains(doc.Evidence, e => e.Id == id));
        Assert.Equal(1, doc.History.SameTypeLast30Days);
        Assert.Equal(2, doc.History.AllLast30Days);
        Assert.Contains(doc.Timeline, t => t.Source == "alert" && t.TS == -600);
        Assert.Contains(doc.Timeline, t => t.Source == "game" && t.Event.StartsWith("Cyberpunk2077.exe started", StringComparison.Ordinal));
        Assert.Equal(2, doc.Events.Single(e => e.EventId == 17).Count);

        var md = ReportWriter.ToMarkdown(doc);
        var headings = md.Split('\n').Where(l => l.StartsWith("## ", StringComparison.Ordinal)).Select(l => l.Trim()).ToList();
        Assert.Equal(new[]
        {
            "## Summary", "## Suspected causes", "## Key metrics at failure", "## Timeline", "## Evidence", "## Relevant events",
            "## Crash dumps", "## Alerts", "## Game session", "## Last stress test", "## System snapshot", "## Recent system changes (last 30 days, newest first)",
            "## History", "## Data gaps", "## For the AI",
        }, headings);
        Assert.StartsWith("# 50cal incident report: bsod", md);
        Assert.Contains("<!-- 50cal-report incident v2.2 | id 20261213-200159_bsod |", md);
        Assert.Contains("| T-600s | alert |", md);
        Assert.Contains("Reply in Russian.", md);
    }

    [Fact]
    public void Recent_gpu_driver_change_is_listed_and_suspected()
    {
        var doc = Example("game-gpu-crash");
        var change = Assert.Single(doc.RecentChanges);
        Assert.Equal("gpu-driver", change.Kind);
        Assert.Equal("572.16 (2025-01-30)", change.After);
        Assert.InRange(change.DaysBefore, 2, 2.2);
        var cause = Assert.Single(doc.SuspectedCauses, c => c.Id == "recent-gpu-driver-change");
        Assert.Equal("driver", cause.Category);
        Assert.Contains(doc.Evidence, e => cause.EvidenceIds.Contains(e.Id) && e.Summary.Contains("566.14"));
        Assert.Contains("572.16", ReportWriter.ToMarkdown(doc));
        Assert.Empty(Example("app-crash").RecentChanges);
    }

    [Fact]
    public void ComputerAndUserNamesNeverLeaveThePc()
    {
        var (report, context) = AppCrash();
        report = report with { Reason = @"crash of GAMING-PC\Player C:\Users\Player\Games\x.exe" };
        var json = ReportWriter.ToJson(ReportDocumentBuilder.Build(report, context, ExampleOptions));
        var md = ReportWriter.ToMarkdown(ReportDocumentBuilder.Build(report, context, ExampleOptions));
        foreach (var text in new[] { json, md })
        {
            Assert.DoesNotContain("GAMING-PC", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(@"Users\Player", text.Replace(@"\\", @"\", StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase);
            Assert.Contains("<user>", text);
        }
        Assert.Contains(@"C:\\Users\\<user>\\Games\\ELDEN RING", json);
        Assert.Equal("eldenring.exe", ReportDocumentBuilder.Build(report, context, ExampleOptions).Incident.Process);
    }

    [Fact]
    public void LongReportIsCutToTheBudgetButKeepsTheConclusion()
    {
        var doc = Example("bsod-in-game");
        var full = ReportWriter.ToMarkdown(doc, int.MaxValue);
        var cut = ReportWriter.ToMarkdown(doc, 4_000);
        Assert.True(cut.Length < full.Length);
        Assert.Contains("### Key series", full);
        Assert.DoesNotContain("### Key series", cut);
        Assert.Contains("left out to fit the size budget", cut);
        Assert.Contains(doc.SuspectedCauses[0].Cause, cut);
        Assert.Contains("**E1**", cut);
    }

    // ------------------------------------------------------------------ files of the other features

    [Fact]
    public void ContextIsReadFromTheFilesTheOtherFeaturesWrite()
    {
        // Alerts: the line AlertLogService writes (camelCase, UTC).
        var alerts = Path.Combine(_dir, "logs");
        Directory.CreateDirectory(alerts);
        File.WriteAllLines(Path.Combine(alerts, $"alerts-{T0.UtcDateTime:yyyy-MM-dd}.jsonl"),
        [
            JsonSerializer.Serialize(new { t = T0.AddMinutes(-5), rule = "gpu-temp", level = "warning", title = "GPU hot", message = "GPU 88 °C", game = "Game.exe" }, Web),
            JsonSerializer.Serialize(new { t = T0.AddHours(-2), rule = "old", level = "info", title = "Too old", message = "", game = (string?)null }, Web),
            "{ broken line",
        ]);

        // Game session: the crashed run's checkpoint, written by the real SessionStore.
        var sessions = Path.Combine(_dir, "sessions");
        var store = new SessionStore(sessions);
        store.SaveCheckpoint(new GameSession
        {
            Id = $"{T0.AddMinutes(-30).UtcDateTime:yyyyMMdd-HHmmss}_Game",
            Game = "Game.exe",
            Start = T0.AddMinutes(-30),
            End = T0.AddSeconds(-40),
            EndReason = EndReasons.InProgress,
            CpuName = "AMD Ryzen 9 8940HX",
            GpuName = "NVIDIA GeForce RTX 5070 Laptop GPU",
            Frames = new FrameSummary { AvgFps = 88.04, Low1Fps = 51.2, Stutters = 40, FreezeSeconds = 2 },
            Findings = [new SessionFinding { Severity = "warning", Code = "cpu-thermal-throttling", Text = "CPU throttled.", TextRu = "…" }],
        });
        // An older finished run of the same game must not be picked.
        store.Save(new GameSession { Id = $"{T0.AddHours(-5).UtcDateTime:yyyyMMdd-HHmmss}_Game", Game = "Game.exe", Start = T0.AddHours(-5), End = T0.AddHours(-4), EndReason = EndReasons.GameClosed });

        // Stress test: written by the real StressReportWriter.
        var stress = Path.Combine(_dir, "stress");
        StressReportWriter.Write(new StressResult
        {
            PlanId = "quick",
            StartedUtc = T0.AddDays(-2),
            EndedUtc = T0.AddDays(-2).AddMinutes(10),
            Verdict = StressVerdict.Unstable,
            VerdictTitleEn = "Unstable",
            Findings = [new StressFinding(FindingLevel.Critical, "ram-errors", "…", "RAM test found 3 errors.")],
        }, stress);

        // Earlier report of schema 1.1 (before v2).
        var reports = Path.Combine(_dir, "reports");
        Directory.CreateDirectory(Path.Combine(reports, "old"));
        File.WriteAllText(Path.Combine(reports, "old", "report.json"), $$"""{ "schemaVersion": "1.1", "type": "Bsod", "incidentTime": "{{T0.AddDays(-1):O}}" }""");

        var options = new BlackBoxOptions
        {
            AlertsDirectory = alerts,
            SessionDirectories = [sessions],
            StressDirectories = [stress],
            ScanUserProfilesForStressTests = false,
        };
        var ctx = ReportContextLoader.Load(options, T0, reports);

        var alert = Assert.Single(ctx.Alerts);
        Assert.Equal("GPU hot", alert.Title);
        Assert.Equal("Game.exe", ctx.GameSession!.Game);
        Assert.Equal(EndReasons.InProgress, ctx.GameSession.EndReason);
        Assert.Equal(88.04, ctx.GameSession.AvgFps);
        Assert.Equal("cpu-thermal-throttling", Assert.Single(ctx.GameSession.Findings).Code);
        Assert.Equal("AMD Ryzen 9 8940HX", ctx.CpuName);
        Assert.Equal("Unstable", ctx.LastStressTest!.Verdict);
        Assert.Equal("critical", Assert.Single(ctx.LastStressTest.Findings).Level);
        Assert.Equal(("bsod"), Assert.Single(ctx.PreviousReports).Type);

        var (report, _) = BsodInGame();
        var doc = ReportDocumentBuilder.Build(report, ctx, ExampleOptions);
        AssertValid(ReportWriter.ToJson(doc));
        Assert.Equal(88, doc.GameSession!.AvgFps);
        Assert.Equal(1, doc.History.SameTypeLast30Days);
    }

    [Fact]
    public void RecorderWritesV2ThatTheSchemaAccepts()
    {
        var samples = Enumerable.Range(0, 30).Select(i => TestData.Sample(i)).ToList();
        var report = CrashCorrelator.Analyze(TestData.Context(IncidentTrigger.PreviousSessionEndedUnexpectedly, [], samples, rebooted: false), "PC", "Windows", T0);
        var files = ReportWriter.Write(report, _dir, ReportContext.Empty);
        AssertValid(File.ReadAllText(files.JsonPath));
        Assert.EndsWith("_monitor_stopped", Path.GetFileName(files.Directory), StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ helpers

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static readonly Lazy<JsonSchema> Schema = new(() =>
        JsonSchema.FromText(File.ReadAllText(Path.Combine(RepoRoot(), "docs", "report-format", "incident.schema.json"))));

    internal static void AssertValid(string json)
    {
        var result = Schema.Value.Evaluate(JsonDocument.Parse(json).RootElement, new EvaluationOptions { OutputFormat = OutputFormat.List, RequireFormatValidation = true });
        if (!result.IsValid)
        {
            var errors = (result.Details ?? []).Where(d => d.Errors is { Count: > 0 })
                .Select(d => $"{d.InstanceLocation}: {string.Join("; ", d.Errors!.Values)}");
            Assert.Fail("report.json does not match incident.schema.json:\n" + string.Join("\n", errors));
        }
    }

    internal static string RepoRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "FiftyCal.sln"))) return d.FullName;
        throw new InvalidOperationException("FiftyCal.sln not found above " + AppContext.BaseDirectory);
    }

    private static string Lf(string s) => s.Replace("\r\n", "\n", StringComparison.Ordinal);
}
