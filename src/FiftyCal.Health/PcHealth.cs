using System.Globalization;
using FiftyCal.Core.Localization;
using FiftyCal.Sessions;

namespace FiftyCal.Health;

/// <summary>Cooling now vs weeks ago at comparable power (median of up to 5 sessions each).</summary>
public sealed record CoolingTrend(string Part, DateTimeOffset EarlyFrom, DateTimeOffset LateTo, double EarlyTempC, double LateTempC,
    double EarlyPowerW, double LatePowerW, int EarlyRuns, int LateRuns)
{
    public double DeltaC => Math.Round(LateTempC - EarlyTempC, 1);
}

/// <summary>One week of history: how much was played and what went wrong.</summary>
public sealed record HealthWeek(DateTimeOffset Start, int Sessions, double? CpuTempAvg, double? GpuTempAvg, int WheaCorrected, int WheaFatal, int GpuTdr, int Bsod, int UnexpectedShutdowns);

public sealed record DiskHealth(string Name, double? LifePercent, double? LifeMonthAgo, double? TempMaxC);

/// <summary>Average results of one game in one power mode (laptop: charger/battery and Windows power plan).</summary>
public sealed record PowerModeResult(string Game, string Mode, int Runs, double? AvgFps, double? Low1Fps, double? CpuTempMax, double? GpuPowerW);

public sealed record PcHealthReport
{
    public DateTimeOffset Time { get; init; }
    public List<SessionFinding> Findings { get; init; } = [];
    public List<HealthWeek> Weeks { get; init; } = [];
    public CoolingTrend? CpuCooling { get; init; }
    public CoolingTrend? GpuCooling { get; init; }
    public List<StressRow> Stress { get; init; } = [];
    public List<DiskHealth> Disks { get; init; } = [];
    public List<PowerModeResult> PowerModes { get; init; } = [];
    public int SessionCount { get; init; }
}

/// <summary>
/// PC Health over the history index. Only comparable conditions are compared (same power band); thresholds are
/// heuristics, and room temperature is unknown, so findings say "check", not "broken".
/// </summary>
public static class PcHealthAnalyzer
{
    public const double CpuHotC = 95, GpuHotC = 87;
    public const double CoolingWorseC = 6;
    public static readonly TimeSpan MinTrendSpan = TimeSpan.FromDays(21);

    public static PcHealthReport Analyze(HistoryDb db, DateTimeOffset now)
    {
        var sessions = db.Sessions(now.AddDays(-180));
        var events = db.Events(now.AddDays(-90));
        var stress = db.Stress();
        var disks = db.Disks();
        var findings = new List<SessionFinding>();
        void Add(string sev, string code, string en, LocText loc) => findings.Add(new SessionFinding { Severity = sev, Code = code, Text = en, TextRu = loc.Ru, TextUk = loc.Uk });

        // ---- hardware errors and stability ----
        var month = events.Where(e => e.Time >= now.AddDays(-30)).ToList();
        int Count(string kind) => month.Count(e => e.Kind == kind);
        var wheaFatal = Count(HealthEvents.WheaFatal);
        var wheaCorrected = Count(HealthEvents.WheaCorrected);
        var bsods = month.Where(e => e.Kind == HealthEvents.Bsod).ToList();
        var tdr = Count(HealthEvents.GpuTdr);
        var lastStress = stress.LastOrDefault();
        if (wheaFatal > 0)
            Add("critical", "whea-fatal", $"{wheaFatal} uncorrectable hardware error(s) (WHEA) in 30 days: CPU, memory or PCIe failed. Undo overclock/undervolt/XMP first, then run the stress test.",
                LocText.Of("Неисправимых аппаратных ошибок (WHEA) за 30 дней: {0}. Сбоил процессор, память или шина PCIe. Сначала уберите разгон, андервольт и XMP, затем запустите стресс-тест.", wheaFatal));
        if (wheaCorrected > 0)
            Add(wheaCorrected >= 5 ? "warning" : "info", "whea-corrected",
                $"{wheaCorrected} corrected hardware error(s) (WHEA) in 30 days. Windows fixed them, but on a healthy PC there are none: a typical sign of an unstable overclock, undervolt or memory profile (XMP/EXPO).",
                LocText.Of("Исправленных аппаратных ошибок (WHEA) за 30 дней: {0}. Windows их исправила, но на исправном ПК их нет: обычно это признак нестабильного разгона, андервольта или профиля памяти XMP/EXPO.", wheaCorrected));
        var codes = bsods.Select(b => b.Detail ?? "?").Distinct().Count();
        if (bsods.Count >= 2)
            Add("warning", "bsod-repeated",
                $"{bsods.Count} blue screens in 30 days ({codes} different code(s)). Different codes point at hardware instability (RAM, overclock, undervolt) rather than one driver.",
                LocText.Of("Синих экранов за 30 дней: {0} (разных кодов: {1}). Разные коды скорее говорят о нестабильности железа (память, разгон, андервольт), чем об одном драйвере.", bsods.Count, codes));
        if (tdr >= 2)
            Add("warning", "gpu-resets", $"The video driver was reset {tdr} times in 30 days (TDR). Check GPU overclock/undervolt, driver version and GPU temperature.",
                LocText.Of("Драйвер видеокарты перезапускался {0} раз за 30 дней (TDR). Проверьте разгон или андервольт видеокарты, версию драйвера и её температуру.", tdr));
        var crashApps = events.Where(e => e.Kind == HealthEvents.AppCrash && e.Time >= now.AddDays(-7)).Select(e => e.Detail ?? "?").Distinct(StringComparer.OrdinalIgnoreCase).Count();
        if (crashApps >= 4)
            Add("warning", "many-apps-crash", $"{crashApps} different programs crashed in 7 days. When unrelated programs crash, memory or an unstable overclock is the usual cause: run the stress test (RAM stage).",
                LocText.Of("За 7 дней падали {0} разных программ. Когда падают не связанные между собой программы, обычно виновата память или нестабильный разгон: запустите стресс-тест (этап памяти).", crashApps));
        if (lastStress is { Verdict: "Unstable" })
            Add("critical", "stress-unstable", $"The last stress test ({lastStress.Start:yyyy-MM-dd}) found errors: the PC is not stable under load.",
                LocText.Of("Последний стресс-тест ({0:dd.MM.yyyy}) нашёл ошибки: под нагрузкой ПК работает нестабильно.", lastStress.Start.ToLocalTime()));

        // ---- cooling at comparable power ----
        var cpuCooling = Cooling("CPU", sessions, s => s.CpuTempAvg, s => s.CpuPowerAvg);
        var gpuCooling = Cooling("GPU", sessions, s => s.GpuTempAvg, s => s.GpuPowerAvg);
        foreach (var c in new[] { cpuCooling, gpuCooling })
            if (c is { DeltaC: >= CoolingWorseC })
                Add("warning", c.Part == "CPU" ? "cooling-worse-cpu" : "cooling-worse-gpu",
                    $"{c.Part} runs {c.DeltaC:0} °C hotter than in {c.EarlyFrom:MMMM} at the same power ({c.EarlyPowerW:0} → {c.LatePowerW:0} W, {c.EarlyTempC:0} → {c.LateTempC:0} °C on average). Dust in the cooler or dried thermal paste; a warmer room also adds a few degrees.",
                    LocText.Of("{0} греется на {1} °C сильнее, чем {2:dd.MM}, при той же мощности ({3} → {4} Вт, в среднем {5} → {6} °C). Пыль в системе охлаждения или высохшая термопаста; несколько градусов может добавить и тёплая комната.",
                        c.Part, N(c.DeltaC), c.EarlyFrom.ToLocalTime(), N(c.EarlyPowerW), N(c.LatePowerW), N(c.EarlyTempC), N(c.LateTempC)));

        // ---- thermal headroom ----
        var recent = sessions.Where(s => s.DurationSeconds >= 600).TakeLast(5).ToList();
        if (Median(recent.Select(s => s.CpuTempMax)) is { } cpuMax && cpuMax >= CpuHotC - 3)
            Add("info", "cpu-no-headroom", $"In recent games the CPU peaks at {cpuMax:0} °C: almost no thermal headroom, clocks drop at the limit. A laptop stand, cleaning or a lower CPU power limit help.",
                LocText.Of("В последних играх процессор доходит до {0} °C: запаса по температуре почти нет, у предела частоты сбрасываются. Помогут подставка для ноутбука, чистка или меньший лимит мощности CPU.", N(cpuMax)));
        if (Median(recent.Select(s => s.GpuTempMax)) is { } gpuMax && gpuMax >= GpuHotC - 3)
            Add("info", "gpu-no-headroom", $"In recent games the GPU peaks at {gpuMax:0} °C: little thermal headroom.",
                LocText.Of("В последних играх видеокарта доходит до {0} °C: запас по температуре небольшой.", N(gpuMax)));

        // ---- SSD ----
        var diskHealth = new List<DiskHealth>();
        foreach (var g in disks.GroupBy(d => d.Name))
        {
            var last = g.Last();
            var monthAgo = g.LastOrDefault(d => d.Time <= last.Time.AddDays(-28))?.LifePercent;
            var h = new DiskHealth(g.Key, last.LifePercent, monthAgo, g.Where(d => d.Time >= now.AddDays(-30)).Max(d => d.TempC));
            diskHealth.Add(h);
            if (h.LifePercent is { } life && life <= 30)
                Add(life <= 10 ? "critical" : "warning", "ssd-worn", $"SSD {h.Name}: {life:0}% of its rated life left. Keep backups; plan a replacement.",
                    LocText.Of("SSD {0}: осталось {1}% ресурса. Держите резервные копии и планируйте замену.", h.Name, N(life)));
            else if (h.LifePercent is { } l2 && monthAgo is { } m && m - l2 >= 5)
                Add("warning", "ssd-wearing-fast", $"SSD {h.Name} lost {m - l2:0}% of its life in a month: something writes a lot (swap, downloads, recording).",
                    LocText.Of("SSD {0} потерял {1}% ресурса за месяц: что-то очень много пишет на него (подкачка, загрузки, запись видео).", h.Name, N(m - l2)));
            if (h.TempMaxC is >= 70)
                Add("info", "ssd-hot", $"SSD {h.Name} reached {h.TempMaxC:0} °C: hot NVMe drives slow down. A heatsink or airflow helps.",
                    LocText.Of("SSD {0} нагревался до {1} °C: горячий NVMe сбрасывает скорость. Поможет радиатор или обдув.", h.Name, N(h.TempMaxC)));
        }
        var storage = Count(HealthEvents.StorageError);
        if (storage > 0)
            Add("warning", "storage-errors", $"{storage} disk/file system error(s) in the Windows log in 30 days. Check the drive's SMART and cables; back up.",
                LocText.Of("Ошибок диска или файловой системы в журнале Windows за 30 дней: {0}. Проверьте SMART и подключение диска, сделайте резервную копию.", storage));

        // ---- laptop: power source and plan ----
        var modes = PowerModes(sessions);
        foreach (var game in modes.GroupBy(m => m.Game))
        {
            var best = game.Where(m => m.Runs >= 2 && m.AvgFps is > 0).OrderByDescending(m => m.AvgFps).ToList();
            if (best.Count < 2) continue;
            var (top, low) = (best[0], best[^1]);
            var pct = Math.Round((top.AvgFps!.Value / low.AvgFps!.Value - 1) * 100);
            if (pct < 8) continue;
            var name = Path.GetFileNameWithoutExtension(game.Key);
            Add("info", "power-mode-fps", $"{name}: {top.Mode} gives {pct:0}% more FPS than {low.Mode} ({top.AvgFps:0} vs {low.AvgFps:0}, {top.Runs} and {low.Runs} runs).",
                new LocText(
                    L.Format(L.Russian, PowerModeKey, name, ModeText(top.Mode, L.Russian), N(pct), ModeText(low.Mode, L.Russian), N(top.AvgFps), N(low.AvgFps), top.Runs, low.Runs),
                    L.Format(L.Ukrainian, PowerModeKey, name, ModeText(top.Mode, L.Ukrainian), N(pct), ModeText(low.Mode, L.Ukrainian), N(top.AvgFps), N(low.AvgFps), top.Runs, low.Runs)));
        }

        return new PcHealthReport
        {
            Time = now, Findings = findings.OrderBy(f => f.Severity switch { "critical" => 0, "warning" => 1, _ => 2 }).ToList(),
            Weeks = Weeks(sessions, events, now), CpuCooling = cpuCooling, GpuCooling = gpuCooling, Stress = stress.TakeLast(10).Reverse().ToList(),
            Disks = diskHealth, PowerModes = modes, SessionCount = sessions.Count,
        };
    }

    /// <summary>Early vs late sessions in the same power band (±15% of the median power of the last 180 days).</summary>
    internal static CoolingTrend? Cooling(string part, List<SessionRow> sessions, Func<SessionRow, double?> temp, Func<SessionRow, double?> power)
    {
        var usable = sessions.Where(s => s.DurationSeconds >= 600 && temp(s) is > 0 && power(s) is > 3).ToList();
        if (usable.Count < 6) return null;
        var median = Median(usable.Select(power))!.Value;
        var band = usable.Where(s => Math.Abs(power(s)!.Value - median) <= median * 0.15).OrderBy(s => s.Start).ToList();
        if (band.Count < 6) return null;
        var early = band.Take(Math.Min(5, band.Count / 2)).ToList();
        var late = band.TakeLast(Math.Min(5, band.Count / 2)).ToList();
        if (late[0].Start - early[^1].Start < MinTrendSpan) return null;
        return new CoolingTrend(part, early[0].Start, late[^1].Start, Median(early.Select(temp))!.Value, Median(late.Select(temp))!.Value,
            Median(early.Select(power))!.Value, Median(late.Select(power))!.Value, early.Count, late.Count);
    }

    internal static List<PowerModeResult> PowerModes(List<SessionRow> sessions)
    {
        static string? Mode(SessionRow s)
        {
            var source = s.OnBatteryShare switch { null => null, < 0.1 => "AC", > 0.5 => "battery", _ => null };
            if (source is null) return null;
            return s.PowerPlan is { Length: > 0 } p ? $"{source} · {p}" : source;
        }
        return sessions.Where(s => s.DurationSeconds >= 300 && Mode(s) is not null)
            .GroupBy(s => (s.Game, Mode: Mode(s)!))
            .Select(g => new PowerModeResult(g.Key.Game, g.Key.Mode, g.Count(), Median(g.Select(s => s.AvgFps)), Median(g.Select(s => s.Low1Fps)),
                Median(g.Select(s => s.CpuTempMax)), Median(g.Select(s => s.GpuPowerAvg))))
            .Where(m => m.Runs >= 1)
            .OrderBy(m => m.Game, StringComparer.OrdinalIgnoreCase).ThenByDescending(m => m.AvgFps)
            .ToList();
    }

    private static List<HealthWeek> Weeks(List<SessionRow> sessions, List<EventRow> events, DateTimeOffset now)
    {
        var list = new List<HealthWeek>();
        var start = now.UtcDateTime.Date.AddDays(-7 * 11 - (((int)now.UtcDateTime.DayOfWeek + 6) % 7));
        for (var w = 0; w < 12; w++)
        {
            var from = new DateTimeOffset(start.AddDays(7 * w), TimeSpan.Zero);
            var to = from.AddDays(7);
            var ss = sessions.Where(s => s.Start >= from && s.Start < to).ToList();
            var ev = events.Where(e => e.Time >= from && e.Time < to).ToList();
            int C(string k) => ev.Count(e => e.Kind == k);
            list.Add(new HealthWeek(from, ss.Count, Median(ss.Select(s => s.CpuTempAvg)), Median(ss.Select(s => s.GpuTempAvg)),
                C(HealthEvents.WheaCorrected), C(HealthEvents.WheaFatal), C(HealthEvents.GpuTdr), C(HealthEvents.Bsod), C(HealthEvents.UnexpectedShutdown)));
        }
        return list;
    }

    private const string PowerModeKey = "{0}: в режиме «{1}» FPS на {2}% выше, чем в режиме «{3}» ({4} против {5}, запусков {6} и {7}).";

    /// <summary>"AC · Balanced" → «от сети · Balanced» in the given language.</summary>
    public static string ModeText(string mode, string language) =>
        mode.Replace("battery", L.Format(language, "от батареи"), StringComparison.Ordinal)
            .Replace("AC", L.Format(language, "от сети"), StringComparison.Ordinal);

    internal static double? Median(IEnumerable<double?> values)
    {
        var v = values.Where(x => x is not null && double.IsFinite(x.Value)).Select(x => x!.Value).OrderBy(x => x).ToList();
        if (v.Count == 0) return null;
        return Math.Round(v.Count % 2 == 1 ? v[v.Count / 2] : (v[v.Count / 2 - 1] + v[v.Count / 2]) / 2, 1);
    }

    private static string N(double? v) => v is { } x ? x.ToString("0", CultureInfo.InvariantCulture) : "?";
}
