using FiftyCal.Core.Localization;
using System.Text.Json.Serialization;

namespace FiftyCal.Stress;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum StopReason
{
    Completed,
    UserCancelled,
    CpuOverheat,
    GpuOverheat,
    NoSensorData,
    BatteryLow,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum StressVerdict
{
    /// <summary>Ни одной ошибки, температура в пределах, тест дошёл до конца.</summary>
    Stable,
    /// <summary>Стабильно, но с оговорками: троттлинг, неполная нагрузка, нет датчиков.</summary>
    StableWithWarnings,
    /// <summary>Ошибки вычислений, памяти, сброс драйвера или WHEA: система нестабильна.</summary>
    Unstable,
    /// <summary>Тест остановлен по температуре.</summary>
    Overheating,
    /// <summary>Остановлен пользователем раньше времени: выводы неполные.</summary>
    Incomplete,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum FindingLevel
{
    Info,
    Warning,
    Critical,
}

/// <summary>Одна находка: короткий код для ИИ/сравнения, текст по-русски для окна и по-английски для отчёта.</summary>
public sealed record StressFinding
{
    [System.Text.Json.Serialization.JsonConstructor]
    public StressFinding(FindingLevel level, string code, string textRu, string textEn, string? textUk = null)
    {
        Level = level;
        Code = code;
        TextRu = textRu;
        TextEn = textEn;
        TextUk = textUk;
    }

    public StressFinding(FindingLevel level, string code, LocText text, string en) : this(level, code, text.Ru, en, text.Uk) { }

    public FindingLevel Level { get; init; }
    public string Code { get; init; }
    public string TextRu { get; init; }
    public string TextEn { get; init; }
    /// <summary>Украинский; в результатах до 0.3 его нет (тогда показывается английский).</summary>
    public string? TextUk { get; init; }

    /// <summary>Текст на языке интерфейса.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Text => L.Pick(TextRu, TextEn, TextUk);
}


/// <summary>Одна точка телеметрии во время теста (снимок службы раз в секунду).</summary>
public sealed record StressSample
{
    /// <summary>Секунды от начала теста.</summary>
    public double S { get; init; }
    public StressStageKind? Stage { get; init; }
    public float? CpuLoad { get; init; }
    public float? CpuTemp { get; init; }
    public float? CpuClock { get; init; }
    public float? CpuPower { get; init; }
    public float? GpuLoad { get; init; }
    public float? GpuTemp { get; init; }
    public float? GpuHotSpot { get; init; }
    public float? GpuClock { get; init; }
    public float? GpuPower { get; init; }
    public float? RamUsedGb { get; init; }
    public float? VramUsedMb { get; init; }
    public float? BatteryPercent { get; init; }
    public float? BatteryDischargeW { get; init; }
}

/// <summary>Сводка одного показателя за этап.</summary>
public sealed record SeriesStats(float Min, float Avg, float Max, float First, float Last, int Count)
{
    /// <summary>Среднее за первые 15 с этапа и за последние 30 с: по разнице видно троттлинг.</summary>
    public float? Early { get; init; }
    public float? Late { get; init; }
}

public sealed record StageResult
{
    public StressStageKind Kind { get; init; }
    public double PlannedSeconds { get; init; }
    public double ActualSeconds { get; init; }
    public bool Completed { get; init; }
    public IReadOnlyList<WorkloadResult> Workloads { get; init; } = [];
    public Dictionary<string, SeriesStats> Sensors { get; init; } = [];
}

public sealed record WorkloadResult
{
    public string Name { get; init; } = "";
    public string Device { get; init; } = "";
    public long Checks { get; init; }
    public long Errors { get; init; }
    public string? FirstError { get; init; }
    public string? Failure { get; init; }
    public bool DeviceLost { get; init; }
    /// <summary>Дополнительно: проходы памяти, ошибки ALU/VRAM, итерации шейдера.</summary>
    public Dictionary<string, string> Details { get; init; } = [];
}

/// <summary>Событие Windows во время теста (WHEA, сброс видеодрайвера).</summary>
public sealed record StressEvent(DateTimeOffset Time, string Log, string Provider, int Id, string Level, string Message);

public sealed record StressResult
{
    public string SchemaVersion { get; init; } = "1.0";
    public string Tool { get; init; } = "50cal stress test";
    public string PlanId { get; init; } = "";
    public string PlanTitle { get; init; } = "";
    public DateTimeOffset StartedUtc { get; init; }
    public DateTimeOffset EndedUtc { get; init; }
    public StopReason StopReason { get; init; }
    public string? StopDetail { get; init; }
    public StressLimits Limits { get; init; } = new();
    public SystemInfo System { get; init; } = new();
    public IReadOnlyList<StageResult> Stages { get; init; } = [];
    public IReadOnlyList<StressSample> Samples { get; init; } = [];
    public IReadOnlyList<StressEvent> WindowsEvents { get; init; } = [];
    /// <summary>Не удалось прочитать журнал Windows (не Windows, нет прав) — тогда отсутствие событий ничего не значит.</summary>
    public string? WindowsEventsUnavailable { get; init; }

    // Заполняет StressAnalyzer.
    public StressVerdict Verdict { get; set; }
    public string VerdictTitleRu { get; set; } = "";
    public string VerdictTitleEn { get; set; } = "";
    public List<StressFinding> Findings { get; set; } = [];
}

public sealed record SystemInfo
{
    public string? Cpu { get; init; }
    public string? Gpu { get; init; }
    public int LogicalCores { get; init; } = Environment.ProcessorCount;
    public float? RamTotalGb { get; init; }
    public string Os { get; init; } = System.Runtime.InteropServices.RuntimeInformation.OSDescription;
    public bool OnBattery { get; init; }
    public bool CpuTempAvailable { get; init; }
    public bool GpuTempAvailable { get; init; }
}
