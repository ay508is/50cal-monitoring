using System.Text.Json;
using FiftyCal.BlackBox.Events;
using FiftyCal.Sessions;
using FiftyCal.Stress;

namespace FiftyCal.Health;

/// <summary>
/// Brings the index up to date: new or changed session reports and stress reports (by file time), and hardware events
/// from the Windows log since the last sync (first time: 90 days). Cheap to call on every page open.
/// </summary>
public sealed class HistoryIndexer(HistoryDb db)
{
    public static readonly TimeSpan EventsLookBack = TimeSpan.FromDays(90);

    public sealed record Result(int Sessions, int Stress, int Events);

    public Result Sync(IEnumerable<string> sessionRoots, string? stressRoot, IEventSource? events, DateTimeOffset now)
    {
        int s = 0, st = 0, ev = 0;
        db.Transaction(() =>
        {
            foreach (var root in sessionRoots.Where(Directory.Exists))
                foreach (var dir in SafeDirs(root).Where(d => !Path.GetFileName(d).StartsWith('_')))
                    foreach (var file in SafeFiles(dir, "*.json"))
                        if (Index(file, f => JsonSerializer.Deserialize<GameSession>(File.ReadAllText(f), GameSession.Json) is { IsInProgress: false } g
                                ? Do(() => db.Upsert(ToRow(g))) : false)) s++;

            if (stressRoot is not null && Directory.Exists(stressRoot))
                foreach (var dir in SafeDirs(stressRoot))
                {
                    var file = Path.Combine(dir, "report.json");
                    if (File.Exists(file) && Index(file, f => StressReportWriter.ReadJson(f) is { } r ? Do(() => db.Upsert(ToRow(Path.GetFileName(dir), r))) : false)) st++;
                }

            if (events is not null)
            {
                var from = db.Meta("events-synced") is { } m && DateTimeOffset.TryParse(m, out var t) ? t.AddMinutes(-5) : now - EventsLookBack;
                foreach (var e in events.Query(from, now))
                    if (ToRow(e) is { } row) { db.Add(row); ev++; }
                db.SetMeta("events-synced", now.ToString("O"));
            }
        });
        return new Result(s, st, ev);
    }

    private static bool Do(Action a) { a(); return true; }

    private bool Index(string file, Func<string, bool> load)
    {
        DateTime mtime;
        try { mtime = File.GetLastWriteTimeUtc(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        if (db.IsIndexed(file, mtime)) return false;
        bool ok;
        try { ok = load(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { ok = false; }
        db.MarkIndexed(file, mtime);
        return ok;
    }

    public static SessionRow ToRow(GameSession g) => new()
    {
        Id = g.Id, Game = g.Game, Start = g.Start, DurationSeconds = g.DurationSeconds, AvgFps = g.Frames.AvgFps, Low1Fps = g.Frames.Low1Fps,
        CpuTempAvg = g.Hardware.CpuTemp?.Avg, CpuTempMax = g.Hardware.CpuTemp?.Max, GpuTempAvg = g.Hardware.GpuTemp?.Avg, GpuTempMax = g.Hardware.GpuTemp?.Max,
        CpuPowerAvg = g.Hardware.CpuPowerW?.Avg, GpuPowerAvg = g.Hardware.GpuPowerW?.Avg,
        CpuClockAvg = g.Hardware.CpuClockMhz?.Avg, GpuClockAvg = g.Hardware.GpuClockMhz?.Avg,
        OnBatteryShare = g.Hardware.OnBatteryShare, PowerPlan = g.Inventory?.PowerPlan, EndReason = g.EndReason,
    };

    public static StressRow ToRow(string id, StressResult r)
    {
        var load = r.Samples.Where(x => x.Stage is not null).ToList();
        static double? Max(IEnumerable<float?> v) => v.Where(x => x is not null).Select(x => (double)x!.Value).DefaultIfEmpty(double.NaN).Max() is var m && double.IsNaN(m) ? null : Math.Round(m, 1);
        static double? Avg(IEnumerable<float?> v) => v.Where(x => x is > 0).Select(x => (double)x!.Value).DefaultIfEmpty(double.NaN).Average() is var m && double.IsNaN(m) ? null : Math.Round(m, 1);
        return new StressRow
        {
            Id = id, Start = r.StartedUtc, Plan = r.PlanTitle, Verdict = r.Verdict.ToString(),
            CpuTempMax = Max(r.Samples.Select(x => x.CpuTemp)), GpuTempMax = Max(r.Samples.Select(x => x.GpuTemp)),
            CpuPowerAvg = Avg(load.Select(x => x.CpuPower)), GpuPowerAvg = Avg(load.Select(x => x.GpuPower)),
            Errors = r.Stages.SelectMany(x => x.Workloads).Sum(w => w.Errors),
        };
    }

    /// <summary>Only what PC Health needs: hardware errors, driver resets, crashes of Windows, storage errors.</summary>
    public static EventRow? ToRow(SystemEvent e)
    {
        var kind = e.Kind switch
        {
            EventKind.WheaCorrected => HealthEvents.WheaCorrected,
            EventKind.WheaFatal => HealthEvents.WheaFatal,
            EventKind.GpuTdr => HealthEvents.GpuTdr,
            EventKind.BugCheck => HealthEvents.Bsod,
            EventKind.KernelPowerUnexpected => HealthEvents.UnexpectedShutdown,
            EventKind.StorageError => HealthEvents.StorageError,
            EventKind.AppCrash => HealthEvents.AppCrash,
            _ => null,
        };
        if (kind is null) return null;
        var detail = kind switch
        {
            HealthEvents.Bsod => FirstWord(e.Get("param1")) ?? e.Get("BugcheckCode") ?? FirstWord(e.Message),
            HealthEvents.AppCrash => e.Get("AppName") ?? e.Get("param1"),
            HealthEvents.WheaCorrected or HealthEvents.WheaFatal => Join(e.Get("ErrorSource"), e.Get("ErrorType"), e.Get("ApicId") is { } apic ? "APIC " + apic : null)
                ?? "event " + e.EventId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            _ => e.Provider,
        };
        return new EventRow(e.Time, kind, detail);
    }

    private static string? Join(params string?[] parts) =>
        parts.Where(p => !string.IsNullOrWhiteSpace(p)).ToList() is { Count: > 0 } l ? string.Join(", ", l) : null;

    private static string? FirstWord(string? s) => s?.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();

    private static IEnumerable<string> SafeDirs(string root)
    {
        try { return Directory.EnumerateDirectories(root).ToList(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    private static IEnumerable<string> SafeFiles(string dir, string pattern)
    {
        try { return Directory.EnumerateFiles(dir, pattern).ToList(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }
}

public static class HealthEvents
{
    public const string WheaCorrected = "whea-corrected";
    public const string WheaFatal = "whea-fatal";
    public const string GpuTdr = "gpu-tdr";
    public const string Bsod = "bsod";
    public const string UnexpectedShutdown = "unexpected-shutdown";
    public const string StorageError = "storage-error";
    public const string AppCrash = "app-crash";
}
