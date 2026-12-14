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

    /// <summary>
    /// Как часто писать снимок в долгий лог метрик, мс (не чаще SampleIntervalMs).
    /// Чёрный ящик всё равно хранит каждый снимок за последние минуты, так что подробности сбоя не теряются.
    /// </summary>
    public int LogIntervalMs { get; set; } = 5000;

    /// <summary>
    /// Сенсоры, которые не писать в долгий лог. Шаблоны с * сравниваются с именем сенсора, именем устройства/сенсора
    /// и id, например "*Thread #*" (загрузка каждого потока CPU) или "/nvme/*".
    /// </summary>
    public List<string> LogExcludeSensors { get; set; } = ["*Thread #*"];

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
