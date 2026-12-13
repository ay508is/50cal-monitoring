namespace FiftyCal.BlackBox.Tests;

/// <summary>Regressions from the FailFast test on a laptop with Ukrainian Windows.</summary>
public sealed class AppCrashTests
{
    private const string Ukrainian = "Ім'я програми, що спричинила помилку: powershell.exe, версія: 10.0.26100.1";

    private static readonly SystemEvent AppError = TestData.Event("Application", "Application Error", 1000, "Error", TestData.T0.AddSeconds(30), Ukrainian,
        ("AppName", "powershell.exe"), ("AppVersion", "10.0.26100.1"), ("ModuleName", "unknown"), ("ModuleVersion", "0.0.0.0"),
        ("ExceptionCode", "80131623"), ("FaultingOffset", "00007ffd1c2a3b4c"));

    private static readonly SystemEvent FailFast = TestData.Event("Application", ".NET Runtime", 1025, "Error", TestData.T0.AddSeconds(30), "Застосунок: powershell.exe ...",
        ("param1", "Application: powershell.exe\r\nCoreCLR Version: 8.0.1124.51707\r\n.NET Version: 8.0.11\r\nDescription: The application requested process termination through System.Environment.FailFast.\r\nMessage: 50cal crash test\r\nStack:\r\n   at System.Environment.FailFast(System.String)\r\n   at Program.Main()\r\n"));

    private static List<MetricSample> HotCpu() => Enumerable.Range(0, 30).Select(i => new MetricSample(TestData.T0.AddSeconds(i), new[]
    {
        new SensorReading("Cpu", "Ryzen 9 8940HX", "Temperature", "CCD1 (Tdie)", "/amdcpu/0/temperature/3", 90 + i % 10 + 0.4f, "°C"),
        new SensorReading("Cpu", "Ryzen 9 8940HX", "Temperature", "CCDs Max (Tdie)", "/amdcpu/0/temperature/5", 91 + i % 9 + 0.4f, "°C"),
        new SensorReading("Cpu", "Ryzen 9 8940HX", "Temperature", "Core (Tctl/Tdie)", "/amdcpu/0/temperature/2", 95 + i % 3 + 0.5f, "°C"),
        new SensorReading("Cpu", "Ryzen 9 8940HX", "Load", "CPU Total", "/amdcpu/0/load/0", 20 + i % 5, "%"),
    })).ToList();

    private static IncidentReport Analyze(params SystemEvent[] events) =>
        CrashCorrelator.Analyze(TestData.Context(IncidentTrigger.LiveEvent, events, HotCpu(), rebooted: null, triggerEvent: events[0]),
            "PC", "Windows", TestData.T0.AddMinutes(1));

    [Fact]
    public void FailFastIsSoftwareAndRankedFarAboveTemperatures()
    {
        var r = Analyze(AppError, FailFast);

        Assert.Equal(IncidentType.AppCrash, r.Type);
        Assert.StartsWith("app-failfast", r.Hypotheses[0].Id);
        Assert.Equal(0.8, r.Hypotheses[0].Confidence);
        Assert.DoesNotContain(r.Hypotheses, h => h.Category == CauseCategory.Thermal);
        Assert.Contains(r.Hypotheses[0].NextSteps, s => s.Contains("50cal crash test"));
        Assert.DoesNotContain(r.Hypotheses, h => h.Title.Contains("unknown", StringComparison.OrdinalIgnoreCase));
        Assert.Single(r.Hypotheses); // the 1000 and 1025 events are one crash
    }

    [Fact]
    public void CpuTemperaturesAreOneFact()
    {
        var r = Analyze(AppError, FailFast);
        var cpu = r.Facts.Where(f => f.StartsWith("Sensor: CPU temperature", StringComparison.Ordinal)).ToList();
        Assert.Single(cpu);
        Assert.Contains("Core (Tctl/Tdie)", cpu[0]);
        Assert.Contains("CCD1 (Tdie)", cpu[0]);
    }

    [Fact]
    public void ReportUsesNeutralFieldsNotLocalizedText()
    {
        var r = Analyze(AppError, FailFast);
        var md = FiftyCal.BlackBox.Reporting.ReportWriter.ToMarkdown(r);
        Assert.DoesNotContain("Ім'я програми", md);
        Assert.DoesNotContain("Застосунок", md);
        Assert.Contains("0x80131623 (COR_E_FAILFAST", md);
        Assert.Contains("module unknown", md); // as recorded, but not used as a module name in hypotheses
        Assert.Contains("stack at System.Environment.FailFast", md);
    }

    [Theory]
    [InlineData("c0000005", "access violation")]
    [InlineData("e0434352", "unhandled .NET exception")]
    [InlineData("c0000409", "fail-fast")]
    [InlineData("0x80131623", "COR_E_FAILFAST")]
    public void DecodesCommonExceptionCodes(string raw, string expected) =>
        Assert.Contains(expected, FiftyCal.BlackBox.Events.ExceptionCodes.Format(raw));

    [Fact]
    public void DotNetRuntimeEventsAreInTheCatalog()
    {
        Assert.Equal(EventKind.ManagedCrash, EventCatalog.Classify(".NET Runtime", 1025, "Error", new Dictionary<string, string>()));
        Assert.Equal(EventKind.ManagedCrash, EventCatalog.Classify(".NET Runtime", 1026, "Error", new Dictionary<string, string>()));
    }
}
