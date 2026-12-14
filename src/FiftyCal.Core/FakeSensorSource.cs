using FiftyCal.Core.Abstractions;
using FiftyCal.Core.Models;

namespace FiftyCal.Core;

/// <summary>
/// Синтетический источник для разработки без Windows/админ-прав и для тестов.
/// Включается настройкой Monitoring:SensorSource = "Fake".
/// </summary>
public sealed class FakeSensorSource : ISensorSource
{
    private readonly Random _random = new(42);
    private readonly Func<DateTimeOffset> _clock;
    private int _tick;

    public FakeSensorSource(Func<DateTimeOffset>? clock = null) => _clock = clock ?? (() => DateTimeOffset.UtcNow);

    public void Open() { }

    public MetricSample Read()
    {
        _tick++;
        var wave = (float)(Math.Sin(_tick / 10.0) + 1) / 2; // 0..1
        float Jitter(float scale) => (float)(_random.NextDouble() - 0.5) * scale;

        return new MetricSample(_clock(),
        [
            new("Cpu", "Fake CPU", "Load", "CPU Total", "/fakecpu/0/load/0", 20 + 60 * wave + Jitter(5), "%"),
            new("Cpu", "Fake CPU", "Temperature", "CPU Package", "/fakecpu/0/temperature/0", 45 + 35 * wave + Jitter(2), "°C"),
            new("Cpu", "Fake CPU", "Clock", "Core #1", "/fakecpu/0/clock/1", 3600 + 1000 * wave, "MHz"),
            new("GpuNvidia", "Fake GPU", "Load", "GPU Core", "/fakegpu/0/load/0", 30 + 65 * wave + Jitter(5), "%"),
            new("GpuNvidia", "Fake GPU", "Temperature", "GPU Core", "/fakegpu/0/temperature/0", 40 + 40 * wave + Jitter(2), "°C"),
            new("GpuNvidia", "Fake GPU", "Clock", "GPU Core", "/fakegpu/0/clock/0", 1500 + 500 * wave, "MHz"),
            new("Memory", "Fake RAM", "Load", "Memory", "/fakeram/load/0", 55 + 10 * wave, "%"),
        ]);
    }

    public void Dispose() { }
}
