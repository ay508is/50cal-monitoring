namespace FiftyCal.BlackBox.Tests;

internal static class TestData
{
    public static readonly DateTimeOffset T0 = new(2026, 12, 13, 20, 0, 0, TimeSpan.Zero);

    public static MetricSample Sample(int second, float gpuTemp = 70, float gpuLoad = 95, float cpuTemp = 70, float ramLoad = 60) =>
        new(T0.AddSeconds(second), new[]
        {
            new SensorReading("Cpu", "Ryzen 7 5800X", "Temperature", "Core (Tctl/Tdie)", "/amdcpu/0/temperature/2", cpuTemp, "°C"),
            new SensorReading("Cpu", "Ryzen 7 5800X", "Load", "CPU Total", "/amdcpu/0/load/0", 60, "%"),
            new SensorReading("Cpu", "Ryzen 7 5800X", "Load", "CPU Core #1", "/amdcpu/0/load/1", 50, "%"),
            new SensorReading("GpuNvidia", "RTX 4070", "Temperature", "GPU Core", "/gpu-nvidia/0/temperature/0", gpuTemp, "°C"),
            new SensorReading("GpuNvidia", "RTX 4070", "Load", "GPU Core", "/gpu-nvidia/0/load/0", gpuLoad, "%"),
            new SensorReading("GpuNvidia", "RTX 4070", "Power", "GPU Package", "/gpu-nvidia/0/power/0", 200, "W"),
            new SensorReading("Memory", "Generic Memory", "Load", "Memory", "/ram/load/0", ramLoad, "%"),
            new SensorReading("Cpu", "Ryzen 7 5800X", "Clock", "Bus Speed", "/amdcpu/0/clock/0", null, "MHz"),
        });

    public static MetricSample WithBattery(MetricSample s, string rateName, float rateW) =>
        s with
        {
            Readings = s.Readings.Concat(new[]
            {
                new SensorReading("Battery", "L22B4PC0", "Level", "Charge Level", "/battery/0/level/0", 95, "%"),
                new SensorReading("Battery", "L22B4PC0", "Power", rateName, "/battery/0/power/0", rateW, "W"),
            }).ToList(),
        };

    public static SystemEvent Event(string log, string provider, int id, string level, DateTimeOffset time, string? message = null, params (string Key, string Value)[] data) =>
        new(time, log, provider, id, level, message, data.ToDictionary(d => d.Key, d => d.Value, StringComparer.OrdinalIgnoreCase));

    public static IncidentContext Context(IncidentTrigger trigger, IReadOnlyList<SystemEvent> events, IReadOnlyList<MetricSample> samples, bool? rebooted = true, SystemEvent? triggerEvent = null) =>
        new(trigger, samples.Count > 0 ? samples[^1].Timestamp : T0, "test", triggerEvent, rebooted, T0.AddMinutes(2), events, Array.Empty<CrashDump>(),
            MetricsSummarizer.Summarize(samples, TimeSpan.FromMinutes(2), new Thresholds(), 40));

    public static string TempDir() => Path.Combine(Path.GetTempPath(), "fiftycal-bb-" + Guid.NewGuid().ToString("N"));
}

internal sealed class FakeEventSource(params SystemEvent[] events) : IEventSource
{
    public IReadOnlyList<SystemEvent> Query(DateTimeOffset from, DateTimeOffset to) =>
        events.Where(e => e.Time >= from && e.Time <= to).ToList();
}

internal sealed class NoDumps : IDumpLocator
{
    public IReadOnlyList<CrashDump> Find(DateTimeOffset from, DateTimeOffset to) => Array.Empty<CrashDump>();
}

internal sealed class ManualTime(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
}
