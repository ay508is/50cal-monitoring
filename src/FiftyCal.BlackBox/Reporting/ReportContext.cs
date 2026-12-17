using System.Globalization;
using System.Text.Json;

namespace FiftyCal.BlackBox.Reporting;

/// <summary>What other parts of the monitor recorded around the incident. Absolute times; the builder makes them relative to T0.</summary>
public sealed record ReportContext
{
    public static readonly ReportContext Empty = new();

    public IReadOnlyList<AlertRecord> Alerts { get; init; } = [];
    public GameSessionRecord? GameSession { get; init; }
    public StressRecord? LastStressTest { get; init; }
    /// <summary>Earlier incident reports: (time, v2 type).</summary>
    public IReadOnlyList<(DateTimeOffset Time, string Type)> PreviousReports { get; init; } = [];
    public string? CpuName { get; init; }
    public string? GpuName { get; init; }
    /// <summary>System changes noticed before T0 (inventory history), oldest first.</summary>
    public IReadOnlyList<FiftyCal.Core.Inventory.InventoryHistoryEntry> RecentChanges { get; init; } = [];
    /// <summary>Things the loader could not read (folder not accessible...), go to data_gaps.</summary>
    public IReadOnlyList<string> Problems { get; init; } = [];
}

public sealed record AlertRecord(DateTimeOffset Time, string Rule, string Level, string Title, string Message, string? Game);

public sealed record GameSessionRecord(
    string Game, string Id, DateTimeOffset Start, DateTimeOffset? End, string? EndReason,
    double? AvgFps, double? Low1Fps, long? Stutters, int? FreezeSeconds, IReadOnlyList<FindingRef> Findings, string Path,
    FiftyCal.Core.Games.GameGraphics? Graphics = null);

public sealed record StressRecord(
    DateTimeOffset Started, string Plan, string Verdict, string? VerdictTitle, string? StopReason, IReadOnlyList<FindingRef> Findings, string Path);

/// <summary>
/// Reads the files of the other features (alerts log, game sessions, stress tests, earlier reports) with
/// <see cref="JsonDocument"/>, so the black box does not depend on those projects. Every reader is best effort:
/// a missing or broken file is skipped, never an exception.
/// </summary>
public static class ReportContextLoader
{
    public static ReportContext Load(BlackBoxOptions o, DateTimeOffset t0, string? reportsDirectory)
    {
        var problems = new List<string>();
        var alerts = o.AlertsDirectory is { Length: > 0 } a
            ? ReadAlerts(Resolve(a), t0 - o.AlertsLookBefore, t0 + TimeSpan.FromMinutes(1))
            : [];
        var session = FindGameSession(o.SessionDirectories.Select(Resolve), t0);
        var stress = FindLastStressTest(StressRoots(o), t0, o.StressLookBack);
        var previous = reportsDirectory is null ? [] : ReadPreviousReports(reportsDirectory, t0, TimeSpan.FromDays(30));
        var changes = o.InventoryDirectory is { Length: > 0 } inv
            ? new FiftyCal.Core.Inventory.InventoryHistory(Resolve(inv)).Read(t0 - o.ChangesLookBack, t0)
            : [];
        return new ReportContext
        {
            Alerts = alerts,
            GameSession = session.Session,
            CpuName = session.Cpu,
            GpuName = session.Gpu,
            LastStressTest = stress,
            PreviousReports = previous,
            RecentChanges = changes,
            Problems = problems,
        };
    }

    // ---------------- alerts-YYYY-MM-DD.jsonl: {"t", "rule", "level", "title", "message", "game"} ----------------

    public static List<AlertRecord> ReadAlerts(string dir, DateTimeOffset from, DateTimeOffset to)
    {
        var list = new List<AlertRecord>();
        for (var day = from.UtcDateTime.Date; day <= to.UtcDateTime.Date; day = day.AddDays(1))
        {
            var file = Path.Combine(dir, $"alerts-{day:yyyy-MM-dd}.jsonl");
            foreach (var line in ReadLines(file))
            {
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var r = doc.RootElement;
                    if (Time(r, "t") is not { } t || t < from || t > to) continue;
                    list.Add(new AlertRecord(t, Str(r, "rule") ?? "", Str(r, "level") ?? "", Str(r, "title") ?? "", Str(r, "message") ?? "", Str(r, "game")));
                }
                catch (JsonException) { }
            }
        }
        return list.OrderBy(x => x.Time).ToList();
    }

    // ---------------- game sessions: {root}\{game}\{id}.json and {root}\_active\{id}.json ----------------

    public static (GameSessionRecord? Session, string? Cpu, string? Gpu) FindGameSession(IEnumerable<string> roots, DateTimeOffset t0)
    {
        GameSessionRecord? best = null;
        string? cpu = null, gpu = null;
        foreach (var root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            foreach (var dir in Dirs(root))
            {
                // Session ids start with the start time (yyyyMMdd-HHmmss, UTC): skip files of other days quickly.
                foreach (var file in Files(dir, "*.json"))
                {
                    var name = Path.GetFileNameWithoutExtension(file);
                    if (name.Length >= 8 && DateTime.TryParseExact(name[..8], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var day)
                        && (day.Date > t0.UtcDateTime.Date || day.Date < t0.UtcDateTime.Date.AddDays(-2)))
                        continue;
                    if (ReadSession(file) is not { } s) continue;
                    // The checkpoint of a crashed run ends up to a minute before T0; a finished run may end a bit after it.
                    var end = s.End ?? t0;
                    if (s.Start > t0 || end < t0 - TimeSpan.FromMinutes(3)) continue;
                    if (best is null || s.Start > best.Start) best = s;
                }
            }
        }
        if (best is not null)
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllBytes(best.Path));
                cpu = Str(doc.RootElement, "cpuName");
                gpu = Str(doc.RootElement, "gpuName");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        }
        return (best, cpu, gpu);
    }

    private static GameSessionRecord? ReadSession(string file)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(file));
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object || !(Str(r, "schema") ?? "").StartsWith("fiftycal.game-session/", StringComparison.Ordinal)) return null;
            if (Time(r, "start") is not { } start) return null;
            var reason = Str(r, "endReason");
            var end = reason == "in-progress" ? null : Time(r, "end");
            if (reason == "in-progress" && Time(r, "end") is { } checkpoint) end = checkpoint;
            double? avg = null, low = null; long? stutters = null; int? freeze = null;
            if (r.TryGetProperty("frames", out var f) && f.ValueKind == JsonValueKind.Object)
            {
                avg = Num(f, "avgFps");
                low = Num(f, "low1Fps");
                stutters = (long?)Num(f, "stutters");
                freeze = (int?)Num(f, "freezeSeconds");
            }
            var findings = new List<FindingRef>();
            if (r.TryGetProperty("findings", out var fs) && fs.ValueKind == JsonValueKind.Array)
                foreach (var x in fs.EnumerateArray())
                    findings.Add(new FindingRef { Level = Str(x, "severity") ?? "info", Code = Str(x, "code") ?? "", Text = Str(x, "text") ?? "" });
            FiftyCal.Core.Games.GameGraphics? graphics = null;
            if (r.TryGetProperty("graphics", out var g) && g.ValueKind == JsonValueKind.Object)
                graphics = g.Deserialize<FiftyCal.Core.Games.GameGraphics>(new JsonSerializerOptions(JsonSerializerDefaults.Web));
            return new GameSessionRecord(Str(r, "game") ?? "", Str(r, "id") ?? Path.GetFileNameWithoutExtension(file), start, end, reason,
                avg, low, stutters, freeze, findings, file, graphics);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    // ---------------- stress tests: {root}\stress-yyyyMMdd-HHmmss\report.json (snake_case) ----------------

    private static IEnumerable<string> StressRoots(BlackBoxOptions o)
    {
        foreach (var d in o.StressDirectories) yield return Resolve(d);
        // The service runs as SYSTEM, but stress tests are written by Bullet Monitor into the user's own profile.
        if (!o.ScanUserProfilesForStressTests || !OperatingSystem.IsWindows()) yield break;
        var users = Path.Combine(Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\", "Users");
        foreach (var profile in Dirs(users))
            yield return Path.Combine(profile, "AppData", "Local", "FiftyCal", "stress");
    }

    public static StressRecord? FindLastStressTest(IEnumerable<string> roots, DateTimeOffset t0, TimeSpan lookBack)
    {
        StressRecord? best = null;
        foreach (var root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            foreach (var dir in Dirs(root))
            {
                var file = Path.Combine(dir, "report.json");
                if (!File.Exists(file)) continue;
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllBytes(file));
                    var r = doc.RootElement;
                    if (Time(r, "started_utc") is not { } started || started > t0 || started < t0 - lookBack) continue;
                    if (best is not null && best.Started >= started) continue;
                    var findings = new List<FindingRef>();
                    if (r.TryGetProperty("findings", out var fs) && fs.ValueKind == JsonValueKind.Array)
                        foreach (var x in fs.EnumerateArray())
                            findings.Add(new FindingRef { Level = (Str(x, "level") ?? "info").ToLowerInvariant(), Code = Str(x, "code") ?? "", Text = Str(x, "text_en") ?? "" });
                    best = new StressRecord(started, Str(r, "plan_id") ?? "", Str(r, "verdict") ?? "", Str(r, "verdict_title_en"), Str(r, "stop_reason"), findings, file);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
            }
        }
        return best;
    }

    // ---------------- earlier incident reports (v1 camelCase or v2 snake_case) ----------------

    public static List<(DateTimeOffset, string)> ReadPreviousReports(string reportsDirectory, DateTimeOffset t0, TimeSpan lookBack)
    {
        var list = new List<(DateTimeOffset, string)>();
        foreach (var dir in Dirs(reportsDirectory))
        {
            var file = Path.Combine(dir, "report.json");
            if (!File.Exists(file)) continue;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllBytes(file));
                var r = doc.RootElement;
                DateTimeOffset? time; string? type;
                if (r.TryGetProperty("incident", out var inc) && inc.ValueKind == JsonValueKind.Object)
                {
                    time = Time(inc, "t0");
                    type = Str(inc, "type");
                }
                else
                {
                    time = Time(r, "incidentTime");
                    type = Str(r, "type") is { } v1 ? ReportDocumentBuilder.TypeFromV1(v1) : null;
                }
                if (time is { } t && type is not null && t < t0 && t >= t0 - lookBack) list.Add((t, type));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        }
        return list;
    }

    // ---------------- helpers ----------------

    private static string Resolve(string path) =>
        Path.GetFullPath(Environment.ExpandEnvironmentVariables(path), AppContext.BaseDirectory);

    private static IEnumerable<string> ReadLines(string file)
    {
        if (!File.Exists(file)) return [];
        try
        {
            // The agent may be appending to today's file: open with FileShare.ReadWrite.
            using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(s);
            var lines = new List<string>();
            while (reader.ReadLine() is { } line)
                if (line.Length > 0) lines.Add(line);
            return lines;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    private static List<string> Dirs(string root)
    {
        try { return Directory.Exists(root) ? Directory.EnumerateDirectories(root).ToList() : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    private static List<string> Files(string dir, string pattern)
    {
        try { return Directory.EnumerateFiles(dir, pattern).ToList(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static double? Num(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    private static DateTimeOffset? Time(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.TryGetDateTimeOffset(out var t) ? t : null;
}
