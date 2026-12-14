using FiftyCal.Core;
using FiftyCal.Core.Logging;
using FiftyCal.Core.Models;
using FiftyCal.Core.Options;

namespace FiftyCal.Core.Tests;

public sealed class JsonlMetricWriterTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fiftycal-tests-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task WritesOneJsonLinePerSample()
    {
        var source = new FakeSensorSource();
        using var writer = new JsonlMetricWriter(new MonitoringOptions { LogDirectory = _dir, LogIntervalMs = 0 });

        await writer.WriteAsync(source.Read(), CancellationToken.None);
        await writer.WriteAsync(source.Read(), CancellationToken.None);

        var lines = ReadShared(writer.CurrentFilePath!);
        Assert.Contains("fiftycal-metrics", lines[0]);
        Assert.Equal(2, lines.Count(l => l.Contains("\"k\":\"m\"")));

        var samples = CompactMetricDecoder.ReadFile(writer.CurrentFilePath!);
        Assert.Equal(2, samples.Count);
        Assert.Contains(samples[1].Readings, r => r.HardwareType == "Cpu" && r.SensorType == "Temperature" && r.Unit == "°C");
    }

    [Fact]
    public async Task StartsNewFileWhenDayChanges()
    {
        var now = new DateTimeOffset(2026, 12, 13, 23, 59, 59, TimeSpan.Zero);
        using var writer = new JsonlMetricWriter(new MonitoringOptions { LogDirectory = _dir }, clock: () => now);
        var sample = new MetricSample(now, []);

        await writer.WriteAsync(sample, CancellationToken.None);
        var first = writer.CurrentFilePath;
        now = now.AddDays(1);
        await writer.WriteAsync(new MetricSample(now, []), CancellationToken.None);

        Assert.NotEqual(first, writer.CurrentFilePath);
        Assert.Equal(2, Directory.GetFiles(_dir, "metrics-*.jsonl").Length);
    }

    [Fact]
    public async Task DeletesFilesOlderThanRetention()
    {
        Directory.CreateDirectory(_dir);
        var old = Path.Combine(_dir, "metrics-20200101-000000.jsonl");
        File.WriteAllText(old, "{}\n");
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-30));

        using var writer = new JsonlMetricWriter(new MonitoringOptions { LogDirectory = _dir, RetentionDays = 7 });
        await writer.WriteAsync(new MetricSample(DateTimeOffset.Now, []), CancellationToken.None);

        Assert.False(File.Exists(old));
    }

    [Fact]
    public async Task ThinsOutByIntervalAndExcludesSensors()
    {
        var t0 = new DateTimeOffset(2026, 12, 13, 21, 0, 0, TimeSpan.Zero);
        var options = new MonitoringOptions { LogDirectory = _dir, LogIntervalMs = 5000, LogExcludeSensors = ["*Thread #*"] };
        using var writer = new JsonlMetricWriter(options, clock: () => t0);
        for (var i = 0; i < 12; i++)
            await writer.WriteAsync(new MetricSample(t0.AddSeconds(i),
            [
                new("Cpu", "CPU", "Load", "CPU Total", "/cpu/0/load/0", i, "%"),
                new("Cpu", "CPU", "Load", "CPU Core #1 Thread #1", "/cpu/0/load/1", i, "%"),
            ]), CancellationToken.None);

        var samples = CompactMetricDecoder.ReadFile(writer.CurrentFilePath!);
        Assert.Equal(new[] { 0.0, 5, 10 }, samples.Select(s => (s.Timestamp - t0).TotalSeconds));
        Assert.All(samples, s => Assert.DoesNotContain(s.Readings, r => r.SensorName.Contains("Thread")));
    }

    private static string[] ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }
}
