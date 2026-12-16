using FiftyCal.Core.Localization;
namespace FiftyCal.Stress;

public enum StressStageKind
{
    /// <summary>Все логические ядра: векторные FMA + целочисленный хеш, результат сверяется с эталоном.</summary>
    Cpu,
    /// <summary>Большая часть свободной RAM: запись шаблонов и проверка каждого слова.</summary>
    Memory,
    /// <summary>Видеокарта: вычислительный шейдер (ALU) + запись/проверка видеопамяти.</summary>
    Gpu,
    /// <summary>CPU и GPU одновременно: максимальная мощность, общий теплоотвод и питание ноутбука.</summary>
    Combined,
}

public sealed record StressStage(StressStageKind Kind, TimeSpan Duration);

/// <summary>Набор этапов. Этапы идут по очереди, каждый со своей длительностью.</summary>
public sealed record StressPlan(string Id, string Title, IReadOnlyList<StressStage> Stages)
{
    public TimeSpan TotalDuration => Stages.Aggregate(TimeSpan.Zero, (a, s) => a + s.Duration);

    /// <summary>Быстрый: около 5 минут. Ловит грубую нестабильность и перегрев.</summary>
    public static StressPlan Quick { get; } = new("quick", L.T("Быстрый, 5 мин"),
    [
        new(StressStageKind.Cpu, TimeSpan.FromSeconds(90)),
        new(StressStageKind.Memory, TimeSpan.FromSeconds(60)),
        new(StressStageKind.Gpu, TimeSpan.FromSeconds(90)),
        new(StressStageKind.Combined, TimeSpan.FromSeconds(60)),
    ]);

    /// <summary>Стандартный: около 15 минут. Успевает прогреть систему до установившейся температуры.</summary>
    public static StressPlan Standard { get; } = new("standard", L.T("Стандартный, 15 мин"),
    [
        new(StressStageKind.Cpu, TimeSpan.FromMinutes(4)),
        new(StressStageKind.Memory, TimeSpan.FromMinutes(3)),
        new(StressStageKind.Gpu, TimeSpan.FromMinutes(4)),
        new(StressStageKind.Combined, TimeSpan.FromMinutes(4)),
    ]);

    public static IReadOnlyList<StressPlan> Presets { get; } = [Quick, Standard];

    /// <summary>Тот же план без выключенных этапов.</summary>
    public StressPlan Only(Func<StressStageKind, bool> include) =>
        this with { Stages = Stages.Where(s => include(s.Kind)).ToList() };

    /// <summary>Название этапа на языке интерфейса.</summary>
    public static string StageTitle(StressStageKind k) => L.T(StageTitleRu(k));

    /// <summary>Название этапа по-русски (ключ перевода).</summary>
    public static string StageTitleRu(StressStageKind k) => k switch
    {
        StressStageKind.Cpu => "Процессор",
        StressStageKind.Memory => "Оперативная память",
        StressStageKind.Gpu => "Видеокарта",
        StressStageKind.Combined => "CPU + GPU вместе",
        _ => k.ToString(),
    };
}

/// <summary>
/// Пределы авто-стопа. Температура выше предела, державшаяся <see cref="HoldSeconds"/> секунд, останавливает тест;
/// выше предела на <see cref="HardMarginC"/> градусов — сразу.
/// </summary>
public sealed record StressLimits
{
    /// <summary>Ryzen/Intel для ноутбуков штатно греются до 95–100 °C, поэтому предел чуть ниже TjMax.</summary>
    public float CpuMaxC { get; init; } = 98;
    public float GpuMaxC { get; init; } = 88;
    public float GpuHotSpotMaxC { get; init; } = 105;
    public float HoldSeconds { get; init; } = 10;
    public float HardMarginC { get; init; } = 5;
    /// <summary>Без новых показаний от службы дольше этого тест останавливается: защищать нечем.</summary>
    public float SensorTimeoutSeconds { get; init; } = 15;
    /// <summary>На батарее ниже этого заряда тест останавливается.</summary>
    public float MinBatteryPercent { get; init; } = 20;
}
