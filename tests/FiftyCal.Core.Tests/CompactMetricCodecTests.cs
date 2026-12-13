using FiftyCal.Core.Logging;
using FiftyCal.Core.Models;

namespace FiftyCal.Core.Tests;

public sealed class CompactMetricCodecTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 13, 21, 0, 0, TimeSpan.FromHours(1));

    private static MetricSample Sample(int s, float temp, float? load, float volts = 1.234f) => new(T0.AddSeconds(s),
    [
        new("GpuNvidia", "RTX 5070 Laptop", "Temperature", "GPU Core", "/gpu-nvidia/0/temperature/0", temp, "°C"),
        new("GpuNvidia", "RTX 5070 Laptop", "Load", "GPU Bus", "/gpu-nvidia/0/load/3", load, "%"),
        new("GpuNvidia", "RTX 5070 Laptop", "Load", "GPU Memory", "/gpu-nvidia/0/load/3", 40, "%"),
        new("Cpu", "Ryzen 9 8940HX", "Voltage", "Core", "/amdcpu/0/voltage/0", volts, "V"),
    ]);

    private static List<MetricSample> RoundTrip(IEnumerable<MetricSample> samples, out string text, int keyframeInterval = 60)
    {
        var encoder = new CompactMetricEncoder(keyframeInterval: keyframeInterval);
        using var ms = new MemoryStream();
        foreach (var s in samples) encoder.Encode(s, ms);
        text = System.Text.Encoding.UTF8.GetString(ms.ToArray());
        var decoder = new CompactMetricDecoder();
        return text.Split('\n').Select(decoder.Feed).OfType<MetricSample>().ToList();
    }

    [Fact]
    public void RoundTripsWithDeltasAndUtcTimes()
    {
        var input = new[] { Sample(0, 61.04f, 5), Sample(1, 61.04f, 5), Sample(2, 62.5f, null) };
        var output = RoundTrip(input, out var text);

        Assert.Equal(3, output.Count);
        Assert.Contains("2026-12-13T20:00:00.000Z", text); // stored in UTC
        Assert.Equal(T0.AddSeconds(2), output[2].Timestamp);
        Assert.Equal(61f, output[1].Readings.Single(r => r.SensorName == "GPU Core").Value);
        Assert.Equal(62.5f, output[2].Readings.Single(r => r.SensorName == "GPU Core").Value);
        Assert.DoesNotContain(output[2].Readings, r => r.SensorName == "GPU Bus"); // became null
        Assert.Equal(1.234f, output[0].Readings.Single(r => r.SensorType == "Voltage").Value);
        // Unchanged second sample writes an empty delta.
        Assert.Contains("\"v\":[]", text);
    }

    [Fact]
    public void DuplicateIdsBecomeUnique()
    {
        var output = RoundTrip(new[] { Sample(0, 60, 5) }, out _);
        var ids = output[0].Readings.Select(r => r.Identifier).ToList();
        Assert.Contains("/gpu-nvidia/0/load/3", ids);
        Assert.Contains("/gpu-nvidia/0/load/3#2", ids);
        Assert.Equal(40f, output[0].Readings.Single(r => r.Identifier == "/gpu-nvidia/0/load/3#2").Value);
    }

    [Fact]
    public void RecoversAfterDamagedLineAtNextKeyframe()
    {
        var encoder = new CompactMetricEncoder(keyframeInterval: 3);
        using var ms = new MemoryStream();
        for (var i = 0; i < 7; i++) encoder.Encode(Sample(i, 60 + i, 5), ms);
        var lines = System.Text.Encoding.UTF8.GetString(ms.ToArray()).Split('\n').ToList();
        var firstDelta = lines.FindIndex(l => l.StartsWith("{\"k\":\"m\"") && !l.Contains("\"f\":1"));
        lines[firstDelta] = lines[firstDelta][..10]; // torn

        var decoder = new CompactMetricDecoder();
        var output = lines.Select(decoder.Feed).OfType<MetricSample>().ToList();
        Assert.Equal(66f, output[^1].Readings.Single(r => r.SensorName == "GPU Core").Value);
    }

    [Fact]
    public void IsMuchSmallerThanFullJson()
    {
        var readings = Enumerable.Range(0, 180).Select(i =>
            new SensorReading("Cpu", "Ryzen 9 8940HX", "Load", $"CPU Core #{i}", $"/amdcpu/0/load/{i}", i % 7, "%")).ToList();
        var samples = Enumerable.Range(0, 60).Select(s => new MetricSample(T0.AddSeconds(s),
            readings.Select((r, i) => i < 10 ? r with { Value = s + i } : r).ToList())).ToList();

        RoundTrip(samples, out var text);
        var full = System.Text.Json.JsonSerializer.Serialize(samples).Length;
        Assert.True(text.Length * 10 < full, $"compact {text.Length} vs full {full}");
    }
}
