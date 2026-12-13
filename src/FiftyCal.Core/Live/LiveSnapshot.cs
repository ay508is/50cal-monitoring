namespace FiftyCal.Core.Live;

/// <summary>
/// Короткая выжимка одного тика для оверлея: только то, что показывается поверх игры.
/// Летит от агента к оверлею по named pipe строкой JSON (см. <see cref="LiveFeedProtocol"/>).
/// Любое поле может быть null: сенсора нет, нет прав, нет игры.
/// </summary>
public sealed record LiveSnapshot
{
    /// <summary>Версия протокола; оверлей игнорирует снимки с большей мажорной версией.</summary>
    public int V { get; init; } = LiveFeedProtocol.Version;

    /// <summary>Время снимка, UTC.</summary>
    public DateTimeOffset T { get; init; }

    // Кадры (от IFrameStatsSource)
    public string? Game { get; init; }
    public float? Fps { get; init; }
    public float? FrameTimeMs { get; init; }
    public float? Low1Fps { get; init; }
    public float? Low01Fps { get; init; }
    public int? Stutters { get; init; }

    // CPU
    public float? CpuLoad { get; init; }
    public float? CpuTemp { get; init; }
    public float? CpuPowerW { get; init; }
    public float? CpuClockMhz { get; init; }

    // GPU (дискретная, если есть)
    public string? GpuName { get; init; }
    public float? GpuLoad { get; init; }
    public float? GpuTemp { get; init; }
    public float? GpuHotSpot { get; init; }
    public float? GpuPowerW { get; init; }
    public float? GpuClockMhz { get; init; }
    public float? VramUsedMb { get; init; }
    public float? VramTotalMb { get; init; }

    // RAM
    public float? RamUsedGb { get; init; }
    public float? RamTotalGb { get; init; }

    // Батарея (ноутбук)
    public float? BatteryPercent { get; init; }
    /// <summary>Мощность разряда, Вт (положительная = от батареи). null на зарядке или без батареи.</summary>
    public float? BatteryDischargeW { get; init; }
}
