using FiftyCal.Core.Localization;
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
            var fileTime = new DateTimeOffset(File.GetLastWriteTimeUtc(json), TimeSpan.Zero);

            // Формат v2 (snake_case, docs/report-format.md): всё про сбой в "incident".
            if (root.TryGetProperty("incident", out var inc) && inc.ValueKind == JsonValueKind.Object)
            {
                return new ReportInfo(
                    dir,
                    Path.Combine(dir, "report.md"),
                    Str(inc, "type") ?? "unknown",
                    inc.TryGetProperty("t0", out var t0) && t0.TryGetDateTimeOffset(out var t0v) ? t0v : fileTime,
                    Str(inc, "summary") ?? "",
                    Str(inc, "reason") ?? "",
                    CountKind(root, "evidence", "fact"),
                    Count(root, "suspected_causes"),
                    Culprit(root));
            }

            // Отчёты схемы 1.x (camelCase), написанные до перехода на v2.
            var time = root.TryGetProperty("incidentTime", out var t) && t.TryGetDateTimeOffset(out var dto) ? dto : fileTime;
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
            if (Str(d, "kind") is not ("KernelMinidump" or "KernelFullDump" or "kernel_minidump" or "kernel_full_dump")) continue;
            if (!d.TryGetProperty("analysis", out var a) || a.ValueKind != JsonValueKind.Object) continue;
            var code = L.F("Код {0} {1}", Str(a, "bug_check_code_text", "bugCheckCodeText"), Str(a, "bug_check_name", "bugCheckName"));
            if (Obj(a, "faulting_module", "faultingModule") is { } f
                && !(Prop(f, "is_windows_component", "isWindowsComponent") is { ValueKind: JsonValueKind.True }))
                return L.F("{0} · виновник: {1}", code, Module(f));
            if (Prop(a, "stack_drivers", "stackDrivers") is { ValueKind: JsonValueKind.Array } st && st.GetArrayLength() > 0)
                return L.F("{0} · под подозрением: {1}", code, Module(st[0]));
            return code;
        }
        return null;
    }

    /// <summary>Поле в v2 (snake_case) или в 1.x (camelCase).</summary>
    private static JsonElement? Prop(JsonElement e, string v2, string v1) =>
        e.TryGetProperty(v2, out var v) ? v : e.TryGetProperty(v1, out v) ? v : null;

    private static JsonElement? Obj(JsonElement e, string v2, string v1) =>
        Prop(e, v2, v1) is { ValueKind: JsonValueKind.Object } o ? o : null;

    private static string? Str(JsonElement e, string v2, string v1) =>
        Prop(e, v2, v1) is { ValueKind: JsonValueKind.String } s ? s.GetString() : null;

    private static int CountKind(JsonElement e, string name, string kind) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().Count(x => Str(x, "kind") == kind)
            : 0;

    private static string Module(JsonElement m) =>
        Str(m, "description") is { } desc ? $"{Str(m, "module")} ({desc})" : Str(m, "module") ?? "?";

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int Count(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.GetArrayLength() : 0;

    /// <summary>Тип сбоя: v2 (bsod, gpu_tdr...) или 1.x (Bsod, GpuDriverTimeout...).</summary>
    public static string TypeTitle(string type) => Normalize(type) switch
    {
        "bsod" => L.T("Синий экран (BSOD)"),
        "unexpected_shutdown" => L.T("Внезапное выключение"),
        "system_freeze" => L.T("Зависание, выключение кнопкой"),
        "hw_error" => L.T("Аппаратная ошибка (WHEA)"),
        "gpu_tdr" => L.T("Сброс драйвера видеокарты"),
        "app_crash" => L.T("Падение программы"),
        "app_hang" => L.T("Программа зависла"),
        "monitor_stopped" => L.T("Мониторинг был остановлен"),
        "planned_shutdown" => L.T("Плановое выключение"),
        "user_marked" => L.T("Снимок вручную"),
        _ => L.T("Неизвестный сбой"),
    };

    public static Level TypeLevel(string type) => Normalize(type) switch
    {
        "bsod" or "unexpected_shutdown" or "system_freeze" or "hw_error" or "gpu_tdr" => Level.Critical,
        "app_crash" or "app_hang" or "unknown" => Level.Warning,
        _ => Level.Offline,
    };

    /// <summary>Имена типов схемы 1.x переводит в имена v2.</summary>
    public static string Normalize(string type) => type switch
    {
        "Bsod" => "bsod",
        "PowerLossOrHardReset" => "unexpected_shutdown",
        "FreezeThenPowerButton" => "system_freeze",
        "HardwareError" => "hw_error",
        "GpuDriverTimeout" => "gpu_tdr",
        "AppCrash" => "app_crash",
        "AppHang" => "app_hang",
        "MonitorStoppedOnly" => "monitor_stopped",
        "PlannedShutdown" => "planned_shutdown",
        "ManualSnapshot" => "user_marked",
        "Unknown" => "unknown",
        _ => type,
    };
}
