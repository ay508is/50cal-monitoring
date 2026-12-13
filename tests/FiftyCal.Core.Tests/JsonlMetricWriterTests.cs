using System.Text.Json;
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
        using var writer = new JsonlMetricWriter(new MonitoringOptions { LogDirectory = _dir });

        await writer.WriteAsync(source.Read(), CancellationToken.None);
        await writer.WriteAsync(source.Read(), CancellationToken.None);

        var lines = ReadShared(writer.CurrentFilePath!);
        Assert.Equal(2, lines.Length);

        var sample = JsonSerializer.Deserialize<MetricSample>(lines[0], JsonlMetricWriter.JsonOptions)!;
        Assert.Contains(sample.Readings, r => r.HardwareType == "Cpu" && r.SensorType == "Temperature" && r.Unit == "°C");
        Assert.Contains("\"sensorType\":\"Load\"", lines[0]);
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
        await writer.WriteAsync(sample, CancellationToken.None);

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
