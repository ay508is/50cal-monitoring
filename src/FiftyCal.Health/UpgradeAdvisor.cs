using System.Globalization;
using System.Text;
using FiftyCal.Core.Localization;
using FiftyCal.Sessions;

namespace FiftyCal.Health;

/// <summary>How one game runs on this PC over the last months.</summary>
public sealed record GameProfile(string Game, int Sessions, double Hours, double? AvgFps, double? Low1Fps, double? GpuBoundShare, double? CpuBoundShare)
{
    /// <summary>"gpu" | "cpu" | "other" | null (not enough frame data).</summary>
    public string? Bound => GpuBoundShare >= 0.5 ? "gpu" : CpuBoundShare >= 0.4 ? "cpu" : GpuBoundShare is null && CpuBoundShare is null ? null : "other";
}

/// <summary>One upgrade (or "fix first") suggestion. Lower <see cref="Priority"/> = more useful.</summary>
public sealed record UpgradeAdvice(string Code, int Priority, string Text, LocText Loc);

public sealed record UpgradeReport
{
    public DateTimeOffset Time { get; init; }
    public List<GameProfile> Games { get; init; } = [];
    public List<UpgradeAdvice> Advice { get; init; } = [];
    /// <summary>Share of game time limited by the GPU / CPU (time-weighted over sessions with frame data).</summary>
    public double? GpuBoundShare { get; init; }
    public double? CpuBoundShare { get; init; }
    public double Hours { get; init; }
    public bool Laptop { get; init; }
    public FiftyCal.Core.Inventory.SystemInventory? Inventory { get; init; }
}

/// <summary>
/// Hardware Upgrade Advisor: what limits the games actually played here (from session logs, no FPS predictions):
/// GPU vs CPU time share, video memory / RAM running out, heat. Laptops get "what you can still change" instead.
/// </summary>
public static class UpgradeAdvisor
{
    public static readonly TimeSpan Window = TimeSpan.FromDays(90);

    private static double? Gpu(GameSession s) => s.FramePacing?.GpuLimitedShare ?? (s.Hardware.GpuLoad?.Avg is { } l ? (l >= 90 ? 1 : l >= 75 ? 0.5 : 0) : null);
    private static double? Cpu(GameSession s) => s.FramePacing?.CpuLimitedShare;
    private static int Causes(GameSession s, string code) => s.Hitches?.AnyCauses.FirstOrDefault(c => c.Code == code)?.Count ?? 0;

    private static double? Weighted(IEnumerable<GameSession> sessions, Func<GameSession, double?> f)
    {
        double sum = 0, w = 0;
        foreach (var s in sessions)
            if (f(s) is { } v) { sum += v * s.DurationSeconds; w += s.DurationSeconds; }
        return w > 0 ? Math.Round(sum / w, 2) : null;
    }

    public static UpgradeReport Analyze(IReadOnlyList<GameSession> all, DateTimeOffset now)
    {
        var sessions = all.Where(s => s.Start >= now - Window && s.DurationSeconds >= 300 && s.EndReason != EndReasons.InProgress).ToList();
        var inv = all.Where(s => s.Inventory is not null).MaxBy(s => s.Start)?.Inventory;
        var laptop = sessions.Any(s => s.Hardware.OnBatteryShare is not null);
        var games = sessions.GroupBy(s => s.Game, StringComparer.OrdinalIgnoreCase)
            .Select(g => new GameProfile(Path.GetFileNameWithoutExtension(g.Key), g.Count(), Math.Round(g.Sum(s => s.DurationSeconds) / 3600, 1),
                Weighted(g, s => s.Frames.AvgFps), Weighted(g, s => s.Frames.Low1Fps), Weighted(g, Gpu), Weighted(g, Cpu)))
            .OrderByDescending(g => g.Hours).ToList();
        var report = new UpgradeReport
        {
            Time = now, Games = games, GpuBoundShare = Weighted(sessions, Gpu), CpuBoundShare = Weighted(sessions, Cpu),
            Hours = Math.Round(sessions.Sum(s => s.DurationSeconds) / 3600, 1), Laptop = laptop, Inventory = inv,
        };
        if (sessions.Count < 3) return report;

        var advice = report.Advice;
        void Add(string code, int prio, string en, LocText loc) => advice.Add(new UpgradeAdvice(code, prio, en, loc));
        string P(double? v) => v is { } x ? (x * 100).ToString("0", CultureInfo.InvariantCulture) : "?";

        // Heat first: buying parts does not help a PC that throttles.
        var hotShare = sessions.Sum(s => (double)s.Hardware.CpuHotSeconds) / Math.Max(1, sessions.Sum(s => s.DurationSeconds));
        if (hotShare >= 0.2)
            Add("cooling-first", 0,
                $"The CPU spent {P(hotShare)}% of game time at its temperature limit and lost clock speed. Fix cooling first (cleaning, paste{(laptop ? ", a laptop stand" : "")}): it is free performance, and a faster CPU would throttle the same way.",
                LocText.Of(laptop
                        ? "Процессор {0}% игрового времени упирался в температуру и сбрасывал частоту. Сначала охлаждение (чистка, термопаста, подставка): это бесплатная производительность, а более быстрый процессор троттлил бы так же."
                        : "Процессор {0}% игрового времени упирался в температуру и сбрасывал частоту. Сначала охлаждение (чистка, термопаста): это бесплатная производительность, а более быстрый процессор троттлил бы так же.", P(hotShare)));

        var vramFull = sessions.Count(s => Causes(s, HitchCodes.VramFull) >= 3 || (s.Hardware.VramUsedMb?.Max is { } vm && s.Hardware.VramTotalMb is > 0 && vm >= s.Hardware.VramTotalMb.Value * 0.95));
        var vramGb = all.Select(s => s.Hardware.VramTotalMb).FirstOrDefault(v => v is > 0) is { } vt ? Math.Round(vt / 1024) : (double?)null;
        var ramFull = sessions.Count(s => Causes(s, HitchCodes.RamFull) + Causes(s, HitchCodes.Paging) >= 3 || (s.Hardware.RamUsedGb?.Max is { } rm && s.Hardware.RamTotalGb is > 0 && rm >= s.Hardware.RamTotalGb.Value * 0.92));
        var ramGb = inv?.RamGb ?? all.Select(s => s.Hardware.RamTotalGb).FirstOrDefault(v => v is > 0);

        if (report.GpuBoundShare >= 0.6)
            Add("gpu", 1, laptop
                    ? $"The GPU limits FPS in {P(report.GpuBoundShare)}% of game time. A laptop GPU can't be replaced: upscaling (DLSS/FSR), lower shadows/ray tracing and the laptop's performance mode give the most."
                    : $"The GPU limits FPS in {P(report.GpuBoundShare)}% of game time: a faster graphics card is the upgrade that helps here; the CPU is not holding it back.",
                LocText.Of(laptop
                        ? "Видеокарта ограничивает FPS {0}% игрового времени. На ноутбуке её не заменить: больше всего дадут DLSS/FSR, тени и трассировка пониже и режим производительности ноутбука."
                        : "Видеокарта ограничивает FPS {0}% игрового времени: здесь поможет более быстрая видеокарта, процессор её не сдерживает.", P(report.GpuBoundShare)));
        if (report.CpuBoundShare >= 0.4)
            Add("cpu", 1, laptop
                    ? $"The CPU limits FPS in {P(report.CpuBoundShare)}% of game time. On a laptop: performance power mode, frame generation, lower view distance/crowds."
                    : $"The CPU limits FPS in {P(report.CpuBoundShare)}% of game time: a faster CPU (more cache and per-core speed) is the upgrade that helps; a faster GPU would not.",
                LocText.Of(laptop
                        ? "Процессор ограничивает FPS {0}% игрового времени. На ноутбуке: режим максимальной производительности, генерация кадров, дальность прорисовки и толпы пониже."
                        : "Процессор ограничивает FPS {0}% игрового времени: поможет более быстрый процессор (больше кэша и скорость ядра), а новая видеокарта — нет.", P(report.CpuBoundShare)));
        if (vramFull >= 2)
            Add("vram", 2, $"Video memory ran out in {vramFull} sessions{(vramGb is { } g ? $" ({g:0} GB)" : "")}: textures stream in with stutter. {(laptop ? "Use one step lower textures." : "If you change the GPU, take one with more VRAM; until then, one step lower textures.")}",
                laptop ? LocText.Of("Видеопамять заканчивалась в {0} сессиях: текстуры подгружаются со статтерами. Ставьте текстуры на ступень ниже.", vramFull)
                    : LocText.Of("Видеопамять заканчивалась в {0} сессиях: текстуры подгружаются со статтерами. Если менять видеокарту — с большим объёмом памяти; пока — текстуры на ступень ниже.", vramFull));
        if (ramFull >= 2)
            Add("ram", 2, $"RAM ran out in {ramFull} sessions{(ramGb is { } r ? $" ({r:0} GB)" : "")}: Windows pages to disk and the game hitches. More RAM (32 GB for current games) is a cheap, effective upgrade; close browsers while playing.",
                LocText.Of("Оперативная память заканчивалась в {0} сессиях{1}: Windows сбрасывает её на диск, игра дёргается. Добавить память (для современных игр — 32 ГБ) — дешёвый и действенный апгрейд; на время игры закрывайте браузер.",
                    ramFull, ramGb is { } r2 ? $" ({r2:0} ГБ)" : ""));
        if (advice.Count == 0)
            Add("balanced", 3, $"Neither the GPU nor the CPU clearly limits your games (GPU {P(report.GpuBoundShare)}%, CPU {P(report.CpuBoundShare)}% of time), memory did not run out: no single upgrade stands out. FPS is mostly set by caps/V-Sync or the games themselves.",
                LocText.Of("Ни видеокарта, ни процессор явно не ограничивают ваши игры (GPU {0}%, CPU {1}% времени), памяти хватало: какого-то одного апгрейда, который явно поможет, нет. FPS в основном задают ограничители, V-Sync или сами игры.",
                    P(report.GpuBoundShare), P(report.CpuBoundShare)));
        advice.Sort((a, b) => a.Priority.CompareTo(b.Priority));
        return report;
    }
}

/// <summary>Which stress test to run for what the history shows (Smart Benchmark).</summary>
public sealed record SmartTest(string PlanId, bool Cpu, bool Memory, bool Gpu, bool Combined, string Text, LocText Loc);

public static class SmartTests
{
    public static SmartTest? Recommend(PcHealthReport h)
    {
        var codes = h.Findings.Select(f => f.Code).ToHashSet();
        if (codes.Contains("whea-fatal") || codes.Contains("whea-corrected") || codes.Contains("bsod-repeated") || codes.Contains("many-apps-crash"))
            return new SmartTest("standard", true, true, false, true,
                "Hardware errors / crashes of unrelated programs: the 15-minute CPU + RAM test with error checking shows whether an overclock, undervolt or XMP/EXPO profile is unstable.",
                LocText.Of("Аппаратные ошибки или падения разных программ: 15-минутный тест процессора и памяти с проверкой ошибок покажет, нестабилен ли разгон, андервольт или профиль XMP/EXPO."));
        if (codes.Contains("gpu-resets"))
            return new SmartTest("standard", false, false, true, true,
                "Repeated GPU driver resets: the GPU test with result checking (and the combined stage for power) shows whether the card is stable under load.",
                LocText.Of("Повторяющиеся сбросы драйвера видеокарты: тест видеокарты с проверкой результатов (и совместный этап на питание) покажет, стабильна ли она под нагрузкой."));
        if (codes.Contains("stress-unstable"))
            return new SmartTest("standard", true, true, true, true,
                "The last stress test found errors: after changing settings, repeat the full test to confirm the fix.",
                LocText.Of("Прошлый стресс-тест нашёл ошибки: после изменений повторите полный тест, чтобы убедиться, что всё исправлено."));
        if (codes.Contains("cooling-worse-cpu") || codes.Contains("cooling-worse-gpu") || codes.Contains("cpu-no-headroom") || codes.Contains("gpu-no-headroom"))
            return new SmartTest("quick", false, false, false, true,
                "Cooling looks worse than before: the 5-minute combined load shows current temperatures and throttling; repeat after cleaning to compare.",
                LocText.Of("Охлаждение хуже, чем раньше: 5 минут совместной нагрузки покажут текущие температуры и троттлинг; повторите после чистки, чтобы сравнить."));
        return null;
    }
}

/// <summary>Performance Passport: one English Markdown page about this PC for the AI or a forum (no FPS predictions).</summary>
public static class PerformancePassport
{
    private static string N(double? v, int d = 0) => v is { } x ? Math.Round(x, d).ToString(CultureInfo.InvariantCulture) : "n/a";

    public static string Markdown(UpgradeReport u, PcHealthReport? h)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Performance passport (Bullet Monitor)");
        sb.AppendLine($"Generated {u.Time:yyyy-MM-dd} from {u.Hours} h of logged games over the last {UpgradeAdvisor.Window.TotalDays:0} days.");
        sb.AppendLine();
        sb.AppendLine("## Hardware");
        var i = u.Inventory;
        sb.AppendLine($"- Type: {(u.Laptop ? "laptop" : "desktop")}{(i?.Model is { } m ? $" ({m})" : "")}");
        sb.AppendLine($"- CPU: {i?.Cpu ?? "n/a"}; RAM: {N(i?.RamGb)} GB");
        foreach (var g in i?.Gpus ?? []) sb.AppendLine($"- GPU: {g.Name}, driver {g.Version}{(g.Date is { } d ? $" ({d})" : "")}");
        sb.AppendLine($"- Windows: {i?.Windows ?? "n/a"} {i?.WindowsBuild}; power plan: {i?.PowerPlan ?? "n/a"}");
        foreach (var d in i?.Displays ?? []) sb.AppendLine($"- Display: {d.Width}x{d.Height} @ {d.RefreshHz} Hz{(d.Primary ? " (primary)" : "")}");
        sb.AppendLine();
        sb.AppendLine("## Games");
        sb.AppendLine("| Game | Sessions | Hours | Avg FPS | 1% low | GPU-bound | CPU-bound |");
        sb.AppendLine("|---|---|---|---|---|---|---|");
        foreach (var g in u.Games.Take(15))
            sb.AppendLine($"| {g.Game} | {g.Sessions} | {N(g.Hours, 1)} | {N(g.AvgFps)} | {N(g.Low1Fps)} | {(g.GpuBoundShare is { } gs ? N(gs * 100) + "%" : "n/a")} | {(g.CpuBoundShare is { } cs ? N(cs * 100) + "%" : "n/a")} |");
        sb.AppendLine();
        sb.AppendLine($"Overall: GPU-bound {(u.GpuBoundShare is { } a ? N(a * 100) + "%" : "n/a")}, CPU-bound {(u.CpuBoundShare is { } b ? N(b * 100) + "%" : "n/a")} of game time.");
        sb.AppendLine();
        if (h is not null)
        {
            var month = h.Weeks.Where(w => w.Start >= h.Time.AddDays(-35)).ToList();
            sb.AppendLine("## Health (last 30 days)");
            sb.AppendLine($"- WHEA errors: {month.Sum(w => w.WheaCorrected + w.WheaFatal)}; GPU driver resets: {month.Sum(w => w.GpuTdr)}; BSOD: {month.Sum(w => w.Bsod)}; unexpected shutdowns: {month.Sum(w => w.UnexpectedShutdowns)}");
            if (h.CpuCooling is { } cc) sb.AppendLine($"- CPU cooling trend: {N(cc.DeltaC, 1)} °C at the same power since {cc.EarlyFrom:yyyy-MM-dd}");
            if (h.GpuCooling is { } gc) sb.AppendLine($"- GPU cooling trend: {N(gc.DeltaC, 1)} °C at the same power since {gc.EarlyFrom:yyyy-MM-dd}");
            if (h.Stress.FirstOrDefault() is { } st) sb.AppendLine($"- Last stress test {st.Start:yyyy-MM-dd}: {st.Verdict} (CPU max {N(st.CpuTempMax)} °C, GPU max {N(st.GpuTempMax)} °C)");
            foreach (var d in h.Disks) sb.AppendLine($"- SSD {d.Name}: life {N(d.LifePercent)}%, max {N(d.TempMaxC)} °C");
            foreach (var f in h.Findings) sb.AppendLine($"- [{f.Severity}] {f.Text}");
            sb.AppendLine();
        }
        sb.AppendLine("## What limits this PC");
        foreach (var adv in u.Advice) sb.AppendLine($"- {adv.Text}");
        if (u.Advice.Count == 0) sb.AppendLine("- Not enough game sessions yet (need at least 3 of 5+ minutes).");
        return sb.ToString();
    }
}
