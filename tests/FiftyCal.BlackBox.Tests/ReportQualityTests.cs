using System.Globalization;

namespace FiftyCal.BlackBox.Tests;

/// <summary>Regressions from the first crash test on a Ryzen 9 8940HX + RTX 5070 Laptop.</summary>
public sealed class ReportQualityTests
{
    private static SensorReading R(string hwType, string hw, string type, string name, string id, float v, string unit) =>
        new(hwType, hw, type, name, id, v, unit);

    private static List<MetricSample> Laptop(int count = 30) => Enumerable.Range(0, count).Select(i => new MetricSample(TestData.T0.AddSeconds(i), new[]
    {
        R("Cpu", "Ryzen 9 8940HX", "Temperature", "CCD1 (Tdie)", "/amdcpu/0/temperature/3", 90 + i % 13, "°C"),
        R("Cpu", "Ryzen 9 8940HX", "Temperature", "CCDs Max (Tdie)", "/amdcpu/0/temperature/5", 90 + i % 13, "°C"),
        R("Cpu", "Ryzen 9 8940HX", "Clock", "Cores (Average)", "/amdcpu/0/clock/1", 3000 + i, "MHz"),
        R("Cpu", "Ryzen 9 8940HX", "Voltage", "Core #12 VID", "/amdcpu/0/voltage/13", 0.319f, "V"),
        R("Cpu", "Ryzen 9 8940HX", "Voltage", "Core #5 VID", "/amdcpu/0/voltage/6", 0.319f, "V"),
        R("Storage", "KIOXIA", "Temperature", "Composite Temperature", "/nvme/0/temperature/0", 41 + i % 2, "°C"),
        R("Storage", "KIOXIA", "Temperature", "Composite Temperature", "/nvme/1/temperature/0", 36 + i % 2, "°C"),
        R("Storage", "KIOXIA", "Temperature", "Critical Temperature", "/nvme/0/temperature/11", 84, "°C"),
        R("Storage", "KIOXIA", "Temperature", "Warning Temperature", "/nvme/1/temperature/10", 82, "°C"),
        R("Storage", "KIOXIA", "Data", "Total Space", "/nvme/0/data/32", 1024, "GB"),
        R("Memory", "Samsung DIMM (#0)", "Temperature", "Thermal Sensor Critical High Limit", "/memory/dimm/0/temperature/5", 85, "°C"),
        R("Memory", "Samsung DIMM (#0)", "Temperature", "Temperature Sensor Resolution", "/memory/dimm/0/temperature/1", 0.25f, "°C"),
        R("GpuAmd", "AMD Radeon(TM) 610M", "Power", "GPU Core", "/gpu-amd/0/power/0", 40 + i % 20, "W"),
        R("GpuNvidia", "RTX 5070 Laptop", "Load", "GPU Bus", "/gpu-nvidia/0/load/3", 100, "%"),
        R("GpuNvidia", "RTX 5070 Laptop", "Load", "D3D Copy", "/gpu-nvidia/0/load/7", 0, "%"),
        R("Motherboard", "Board", "Voltage", "+12V", "/lpc/0/voltage/1", 11.1f, "V"),
    })).ToList();

    private static IncidentReport MonitorStopped(List<MetricSample> samples) =>
        CrashCorrelator.Analyze(
            TestData.Context(IncidentTrigger.PreviousSessionEndedUnexpectedly, Array.Empty<SystemEvent>(), samples, rebooted: false),
            "PC", "Windows", TestData.T0.AddHours(1));

    [Fact]
    public void OnlyMotherboardRailsAreCheckedAsPsuVoltages()
    {
        var m = MetricsSummarizer.Summarize(Laptop(), TimeSpan.FromMinutes(2), new Thresholds(), 40);
        Assert.DoesNotContain(m.Sensors, s => s.Name.Contains("VID") && s.Flag is not null);
        Assert.NotNull(m.Sensors.Single(s => s.Name == "+12V").Flag);
    }

    [Fact]
    public void ThresholdsAreNotTemperatures()
    {
        var m = MetricsSummarizer.Summarize(Laptop(), TimeSpan.FromMinutes(2), new Thresholds(), 40);
        Assert.DoesNotContain(m.Sensors, s => s.Name is "Critical Temperature" or "Warning Temperature");
        Assert.DoesNotContain(m.Sensors, s => s.Name.Contains("Limit") || s.Name.Contains("Resolution"));
    }

    [Fact]
    public void IdenticalDevicesAndIdenticalSensorsAreDistinguishedAndMerged()
    {
        var m = MetricsSummarizer.Summarize(Laptop(), TimeSpan.FromMinutes(2), new Thresholds(), 40);
        Assert.Contains(m.Sensors, s => s.Hardware == "KIOXIA (#0)");
        Assert.Contains(m.Sensors, s => s.Hardware == "KIOXIA (#1)");
        Assert.Single(m.Sensors, s => s.Name.Contains("CCD"));
        Assert.Equal("CCD1 (Tdie) = CCDs Max (Tdie)", m.Sensors.Single(s => s.Name.Contains("CCD")).Name);
    }

    [Fact]
    public void NoiseIsDroppedAndImplausibleReadingsAreMarked()
    {
        var m = MetricsSummarizer.Summarize(Laptop(), TimeSpan.FromMinutes(2), new Thresholds(), 40);
        Assert.DoesNotContain(m.Sensors, s => s.Name is "D3D Copy" or "Total Space");
        Assert.True(m.OmittedSensors >= 2);
        Assert.NotNull(m.Sensors.Single(s => s.Name == "GPU Bus").Unreliable);
        Assert.NotNull(m.Sensors.Single(s => s.Hardware == "AMD Radeon(TM) 610M" && s.SensorType == "Power").Unreliable);
    }

    [Fact]
    public void MonitorStoppedPutsMonitorFirstAndTemperaturesOnlyAsFacts()
    {
        var r = MonitorStopped(Laptop());
        Assert.Equal(IncidentType.MonitorStoppedOnly, r.Type);
        Assert.Equal("monitor-only", r.Hypotheses[0].Id);
        Assert.DoesNotContain(r.Hypotheses, h => h.Id is "overheating" or "psu-rails");
        Assert.Contains(r.Facts, f => f.Contains("CPU temperature reached"));
        Assert.Equal(r.Facts.Count, r.Facts.Distinct().Count());
    }

    [Fact]
    public void NumbersUseInvariantCultureOnRussianWindows()
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("ru-RU");
        try
        {
            var samples = Laptop().Select(s => s with { Readings = s.Readings.Select(x => x.SensorName == "CCD1 (Tdie)" ? x with { Value = 102.3f } : x).ToList() }).ToList();
            var r = MonitorStopped(samples);
            var md = FiftyCal.BlackBox.Reporting.ReportWriter.ToMarkdown(r);
            Assert.Contains("102.3", md);
            Assert.DoesNotContain("102,3", md);
            Assert.Contains("score 0.70", md);
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }
}
