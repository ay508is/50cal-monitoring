namespace FiftyCal.Core.Options;

/// <summary>Настройки мониторинга, секция "Monitoring" в appsettings.json.</summary>
public sealed class MonitoringOptions
{
    public const string SectionName = "Monitoring";

    /// <summary>Интервал опроса сенсоров, мс. Меньше 250 не даём, чтобы не грузить систему.</summary>
    public int SampleIntervalMs { get; set; } = 1000;

    /// <summary>Источник сенсоров: "LibreHardwareMonitor" или "Fake".</summary>
    public string SensorSource { get; set; } = "LibreHardwareMonitor";

    /// <summary>
    /// Папка для логов. Переменные окружения раскрываются (%ProgramData% и т.п.),
    /// относительный путь считается от папки с exe (у службы рабочая папка System32).
    /// </summary>
    public string LogDirectory { get; set; } = @"%ProgramData%\FiftyCal\logs";

    /// <summary>Максимальный размер одного файла метрик, МБ. При превышении начинается новый файл.</summary>
    public int MaxLogFileSizeMb { get; set; } = 50;

    /// <summary>Сколько дней хранить старые файлы метрик.</summary>
    public int RetentionDays { get; set; } = 7;

    /// <summary>Какие группы железа опрашивать.</summary>
    public HardwareSelection Hardware { get; set; } = new();

    /// <summary>
    /// Какие типы сенсоров писать в лог (Load, Temperature, Clock, Power, Fan, Data...).
    /// Пустой список = все.
    /// </summary>
    public List<string> SensorTypes { get; set; } = [];

    public int EffectiveIntervalMs => Math.Max(250, SampleIntervalMs);

    public string ResolvedLogDirectory =>
        Path.GetFullPath(Environment.ExpandEnvironmentVariables(LogDirectory), AppContext.BaseDirectory);
}

public sealed class HardwareSelection
{
    public bool Cpu { get; set; } = true;
    public bool Gpu { get; set; } = true;
    public bool Memory { get; set; } = true;
    public bool Motherboard { get; set; } = true;
    public bool Storage { get; set; } = true;
    public bool Network { get; set; }
    public bool Controller { get; set; }
    public bool Psu { get; set; }
    public bool Battery { get; set; } = true;
}
