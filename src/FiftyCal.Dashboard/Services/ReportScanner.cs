using System.Text.Json;

namespace FiftyCal.Dashboard.Services;

/// <summary>Краткие сведения об отчёте чёрного ящика (из report.json).</summary>
public sealed record ReportInfo(
    string Directory,
    string MarkdownPath,
    string Type,
    DateTimeOffset IncidentTime,
    string Summary,
    string Reason,
    int Facts,
    int Hypotheses,
    string? Culprit = null)
{
    public string TypeTitle => ReportScanner.TypeTitle(Type);
    public Level Level => ReportScanner.TypeLevel(Type);
}

/// <summary>
/// Ищет отчёты чёрного ящика: служба пишет в %ProgramData%\FiftyCal\blackbox\reports (пользователям только чтение),
/// запуск без прав админа пишет в %LocalAppData%\FiftyCal\blackbox\reports.
/// Читает только report.json, сам проект BlackBox окну не нужен.
/// </summary>
public sealed class ReportScanner
{
    public const int MaxReports = 100;

    public ReportScanner(IEnumerable<string>? reportDirectories = null)
    {
        Directories = reportDirectories?.ToList() ??
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FiftyCal", "blackbox", "reports"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FiftyCal", "blackbox", "reports"),
        ];
    }

    public IReadOnlyList<string> Directories { get; }

    /// <summary>Папка, которую открывать по кнопке: первая существующая.</summary>
    public string PrimaryDirectory => Directories.FirstOrDefault(System.IO.Directory.Exists) ?? Directories[0];

    public List<ReportInfo> Scan()
    {
        var list = new List<ReportInfo>();
        foreach (var root in Directories)
        {
            if (!System.IO.Directory.Exists(root)) continue;
            IEnumerable<string> dirs;
            try { dirs = System.IO.Directory.EnumerateDirectories(root).ToList(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }

            foreach (var dir in dirs)
                if (TryRead(dir) is { } r)
                    list.Add(r);
        }
        list.Sort((a, b) => b.IncidentTime.CompareTo(a.IncidentTime));
        if (list.Count > MaxReports) list.RemoveRange(MaxReports, list.Count - MaxReports);
        return list;
    }

    public static ReportInfo? TryRead(string dir)
    {
        var json = Path.Combine(dir, "report.json");
        if (!File.Exists(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(json));
            var root = doc.RootElement;
            var time = root.TryGetProperty("incidentTime", out var t) && t.TryGetDateTimeOffset(out var dto)
                ? dto
                : new DateTimeOffset(File.GetLastWriteTimeUtc(json), TimeSpan.Zero);
            return new ReportInfo(
                dir,
                Path.Combine(dir, "report.md"),
                Str(root, "type") ?? "Unknown",
                time,
                Str(root, "summary") ?? "",
                Str(root, "reason") ?? "",
                Count(root, "facts"),
                Count(root, "hypotheses"),
                Culprit(root));
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// «Код 0x000000D1 DRIVER_IRQL_NOT_LESS_OR_EQUAL · виновник: rtwlane.sys (Realtek Wi-Fi driver)» из разбора minidump (схема 1.1+).
    /// Драйвер берётся из адреса в коде остановки; если его нет, из стека (тогда «под подозрением»).
    /// </summary>
    internal static string? Culprit(JsonElement root)
    {
        if (!root.TryGetProperty("dumps", out var dumps) || dumps.ValueKind != JsonValueKind.Array) return null;
        foreach (var d in dumps.EnumerateArray())
        {
            if (Str(d, "kind") is not ("KernelMinidump" or "KernelFullDump")) continue;
            if (!d.TryGetProperty("analysis", out var a) || a.ValueKind != JsonValueKind.Object) continue;
            var code = $"Код {Str(a, "bugCheckCodeText")} {Str(a, "bugCheckName")}";
            if (a.TryGetProperty("faultingModule", out var f) && f.ValueKind == JsonValueKind.Object
                && !(f.TryGetProperty("isWindowsComponent", out var w) && w.ValueKind == JsonValueKind.True))
                return $"{code} · виновник: {Module(f)}";
            if (a.TryGetProperty("stackDrivers", out var st) && st.ValueKind == JsonValueKind.Array && st.GetArrayLength() > 0)
                return $"{code} · под подозрением: {Module(st[0])}";
            return code;
        }
        return null;
    }

    private static string Module(JsonElement m) =>
        Str(m, "description") is { } desc ? $"{Str(m, "module")} ({desc})" : Str(m, "module") ?? "?";

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int Count(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.GetArrayLength() : 0;

    public static string TypeTitle(string type) => type switch
    {
        "Bsod" => "Синий экран (BSOD)",
        "PowerLossOrHardReset" => "Внезапное выключение",
        "FreezeThenPowerButton" => "Зависание, выключение кнопкой",
        "HardwareError" => "Аппаратная ошибка (WHEA)",
        "GpuDriverTimeout" => "Сброс драйвера видеокарты",
        "AppCrash" => "Падение программы",
        "AppHang" => "Программа зависла",
        "MonitorStoppedOnly" => "Мониторинг был остановлен",
        "PlannedShutdown" => "Плановое выключение",
        "ManualSnapshot" => "Снимок вручную",
        _ => "Неизвестный сбой",
    };

    public static Level TypeLevel(string type) => type switch
    {
        "Bsod" or "PowerLossOrHardReset" or "FreezeThenPowerButton" or "HardwareError" or "GpuDriverTimeout" => Level.Critical,
        "AppCrash" or "AppHang" or "Unknown" => Level.Warning,
        _ => Level.Offline,
    };
}
