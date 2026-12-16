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
    /// <summary>FPS на экране вместе со сгенерированными кадрами (DLSS/FSR Frame Generation). Fps — родной FPS игры.</summary>
    public float? DisplayedFps { get; init; }
    /// <summary>Включена генерация кадров: на экран приходит заметно больше кадров, чем рисует игра.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool FrameGeneration => DisplayedFps is { } d && Fps is { } f && f > 0 && d > f * 1.25f;
    public float? FrameTimeMs { get; init; }
    public float? Low1Fps { get; init; }
    public float? Low01Fps { get; init; }
    public int? Stutters { get; init; }

    // CPU
    public string? CpuName { get; init; }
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
    /// <summary>Мощность заряда, Вт. null, если не заряжается или датчика нет.</summary>
    public float? BatteryChargeW { get; init; }

    // Поля ниже добавлены для главного окна (Bullet Monitor); оверлей их не использует.
    // Добавление полей совместимо: старые клиенты их пропускают, поэтому версия протокола не меняется.

    /// <summary>Частота видеопамяти, МГц.</summary>
    public float? GpuMemClockMhz { get; init; }
    /// <summary>Самое горячее ядро CPU, °C (если датчик есть отдельно от общего).</summary>
    public float? CpuCoreMaxTemp { get; init; }
    /// <summary>Накопители: температура, заполненность, активность.</summary>
    public IReadOnlyList<DiskSnapshot>? Disks { get; init; }
    /// <summary>Вентиляторы, которые видит LibreHardwareMonitor (на ноутбуках часто пусто).</summary>
    public IReadOnlyList<FanSnapshot>? Fans { get; init; }

    /// <summary>
    /// Свежие системные события, которые предвещают сбой: WHEA (аппаратные ошибки), сброс драйвера GPU (TDR),
    /// ошибки диска, нехватка памяти. Агент держит последние ~15 минут, клиенты сами отбрасывают уже виденные по времени.
    /// </summary>
    public IReadOnlyList<SystemEventSnapshot>? Events { get; init; }
}

/// <summary>Системное событие Windows в живом канале. Kind: WheaCorrected, WheaFatal, GpuTdr, GpuDriverError, StorageError, LowMemory.</summary>
public sealed record SystemEventSnapshot
{
    public DateTimeOffset Time { get; init; }
    public string Kind { get; init; } = "";
    /// <summary>Источник (провайдер журнала) и код события, например "Microsoft-Windows-WHEA-Logger 19".</summary>
    public string? Source { get; init; }
    /// <summary>Первая строка текста события, обрезанная.</summary>
    public string? Text { get; init; }
}

/// <summary>Один накопитель. Любое поле может быть null.</summary>
public sealed record DiskSnapshot
{
    public string Name { get; init; } = "";
    public float? TempC { get; init; }
    /// <summary>Заполненность, %.</summary>
    public float? UsedPercent { get; init; }
    /// <summary>Активность (доля времени, когда диск занят), %.</summary>
    public float? ActivityPercent { get; init; }
    /// <summary>Износ/остаток ресурса SSD, % (100 = новый), если диск сообщает.</summary>
    public float? LifePercent { get; init; }
}

public sealed record FanSnapshot
{
    public string Name { get; init; } = "";
    public float? Rpm { get; init; }
}
