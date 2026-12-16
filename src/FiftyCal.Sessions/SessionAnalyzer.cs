using System.Globalization;

namespace FiftyCal.Sessions;

/// <summary>
/// Adds the comparison with previous runs and plain-language findings to a session.
/// Findings are rules over the numbers in the report, each one states its evidence; thresholds are GUESSES for typical gaming laptops/PCs.
/// </summary>
public static class SessionAnalyzer
{
    public static GameSession Analyze(GameSession s, IReadOnlyList<GameSession> previous, SessionOptions o)
    {
        var prev = previous
            .Where(p => p.Id != s.Id && p.Start < s.Start && !p.IsInProgress && p.Frames.AvgFps is > 0 && p.DurationSeconds >= o.MinDuration.TotalSeconds)
            .OrderByDescending(p => p.Start)
            .Take(Math.Max(1, o.CompareWith))
            .ToList();
        var cmp = prev.Count == 0 ? null : Compare(s, prev);
        s = s with { Comparison = cmp };
        return s with { Findings = Findings(s, o) };
    }

    private static SessionComparison Compare(GameSession s, List<GameSession> prev)
    {
        var avg = Median(prev.Select(p => p.Frames.AvgFps));
        var low = Median(prev.Select(p => p.Frames.Low1Fps));
        return new SessionComparison
        {
            PreviousRuns = prev.Count,
            PreviousIds = prev.Select(p => p.Id).ToList(),
            AvgFps = avg,
            Low1Fps = low,
            StuttersPerMinute = Median(prev.Select(p => p.Frames.StuttersPerMinute)),
            CpuTempMax = Median(prev.Select(p => p.Hardware.CpuTemp?.Max)),
            GpuTempMax = Median(prev.Select(p => p.Hardware.GpuTemp?.Max)),
            CpuClockAvg = Median(prev.Select(p => p.Hardware.CpuClockMhz?.Avg)),
            GpuClockAvg = Median(prev.Select(p => p.Hardware.GpuClockMhz?.Avg)),
            VramMaxMb = Median(prev.Select(p => p.Hardware.VramUsedMb?.Max)),
            OnBatteryShare = Median(prev.Select(p => p.Hardware.OnBatteryShare)),
            AvgFpsChangePercent = Change(s.Frames.AvgFps, avg),
            Low1FpsChangePercent = Change(s.Frames.Low1Fps, low),
        };
    }

    private static List<SessionFinding> Findings(GameSession s, SessionOptions o)
    {
        var list = new List<SessionFinding>();
        var f = s.Frames;
        var h = s.Hardware;
        var minutes = Math.Max(s.DurationSeconds / 60, 1 / 60.0);

        void Add(string sev, string code, string en, string ru) => list.Add(new SessionFinding { Severity = sev, Code = code, Text = en, TextRu = ru });

        if (s.EndedBadly)
            Add("critical", "ended-unexpectedly",
                $"The session was cut off: monitoring stopped during the game without finishing it (BSOD, freeze with a forced restart, or power loss) at about {T(s.End)}. Check the crash report for this time.",
                $"Сессия оборвалась: мониторинг остановился посреди игры (синий экран, зависание с перезагрузкой или пропало питание) около {s.End.ToLocalTime():dd.MM HH:mm}. Смотрите отчёт о сбое на это время.");

        // CPU heat and throttling
        if (h.CpuTemp is { } ct && ct.Max >= o.CpuHotC)
        {
            var share = Pct(h.CpuHotSeconds, s.DurationSeconds);
            var drop = Drop(h.CpuClockWhenHotMhz, h.CpuClockWhenCoolMhz);
            // Near the limit at a light load: cooling (dust, dried paste, quiet fan profile) or boost settings, not heavy work.
            var light = h.CpuLoad is { } cl && cl.Avg < 30
                ? ($" This was at a light average CPU load ({N(cl.Avg)}%): points to weak cooling (dust, dried thermal paste, a quiet fan profile) or aggressive boost settings, not to heavy work.",
                   $" И это при небольшой средней загрузке CPU ({N(cl.Avg)}%): похоже на слабое охлаждение (пыль, высохшая термопаста, тихий профиль вентиляторов) или агрессивный буст, а не на тяжёлую работу.")
                : ("", "");
            var noClock = h.CpuClockWhenHotMhz is null && h.CpuClockWhenCoolMhz is null
                ? (" CPU clock was not recorded, so throttling could not be checked.", " Частота CPU не записывалась, поэтому троттлинг проверить нельзя.")
                : ("", "");
            if (drop is >= 7)
                Add("warning", "cpu-thermal-throttling",
                    $"CPU thermal throttling: CPU reached {N(ct.Max)} °C and was at or above {N(o.CpuHotC)} °C for {h.CpuHotSeconds} s ({share}% of the session); while hot its average clock was {N(h.CpuClockWhenHotMhz)} MHz vs {N(h.CpuClockWhenCoolMhz)} MHz when cooler (-{drop}%).{light.Item1}",
                    $"Троттлинг CPU от перегрева: CPU нагревался до {N(ct.Max)} °C, {h.CpuHotSeconds} с ({share}% сессии) было {N(o.CpuHotC)} °C и выше; в это время частота в среднем {N(h.CpuClockWhenHotMhz)} МГц против {N(h.CpuClockWhenCoolMhz)} МГц, когда холоднее (−{drop}%).{light.Item2}");
            else
                Add(ct.Max >= 100 ? "warning" : "info", "cpu-hot",
                    $"CPU ran hot: up to {N(ct.Max)} °C, {h.CpuHotSeconds} s ({share}% of the session) at or above {N(o.CpuHotC)} °C.{(drop is null ? "" : $" No clear clock drop while hot ({N(h.CpuClockWhenHotMhz)} vs {N(h.CpuClockWhenCoolMhz)} MHz).")}{light.Item1}{noClock.Item1}",
                    $"CPU горячий: до {N(ct.Max)} °C, {h.CpuHotSeconds} с ({share}% сессии) {N(o.CpuHotC)} °C и выше.{(drop is null ? "" : $" Заметного падения частоты нет ({N(h.CpuClockWhenHotMhz)} против {N(h.CpuClockWhenCoolMhz)} МГц).")}{light.Item2}{noClock.Item2}");
        }

        // GPU heat and throttling
        if (h.GpuTemp is { } gt && gt.Max >= o.GpuHotC)
        {
            var share = Pct(h.GpuHotSeconds, s.DurationSeconds);
            var drop = Drop(h.GpuClockWhenHotMhz, h.GpuClockWhenCoolMhz);
            if (drop is >= 7)
                Add("warning", "gpu-thermal-throttling",
                    $"GPU thermal throttling: GPU reached {N(gt.Max)} °C, {h.GpuHotSeconds} s ({share}%) at or above {N(o.GpuHotC)} °C; clock while hot {N(h.GpuClockWhenHotMhz)} MHz vs {N(h.GpuClockWhenCoolMhz)} MHz when cooler (-{drop}%).",
                    $"Троттлинг видеокарты от перегрева: до {N(gt.Max)} °C, {h.GpuHotSeconds} с ({share}%) {N(o.GpuHotC)} °C и выше; частота в это время {N(h.GpuClockWhenHotMhz)} МГц против {N(h.GpuClockWhenCoolMhz)} МГц (−{drop}%).");
            else
                Add("info", "gpu-hot",
                    $"GPU ran hot: up to {N(gt.Max)} °C, {h.GpuHotSeconds} s ({share}%) at or above {N(o.GpuHotC)} °C.",
                    $"Видеокарта горячая: до {N(gt.Max)} °C, {h.GpuHotSeconds} с ({share}%) {N(o.GpuHotC)} °C и выше.");
        }
        if (h.GpuHotSpot is { } hs && hs.Max >= 105)
            Add("warning", "gpu-hotspot", $"GPU hot spot reached {N(hs.Max)} °C (GUESS: above ~105 °C clocks drop; check thermal paste/pads).",
                $"Hot spot видеокарты дошёл до {N(hs.Max)} °C (выше ~105 °C частоты снижаются; стоит проверить термопасту/прокладки).");

        // Memory
        if (h.VramUsedMb is { } vu && h.VramTotalMb is > 0 && vu.Max >= h.VramTotalMb * 0.95)
            Add("warning", "vram-full",
                $"Video memory was full: up to {N(vu.Max / 1024, 1)} of {N(h.VramTotalMb / 1024, 1)} GB. Full VRAM causes stutters and texture pop-in; lower texture quality or resolution.",
                $"Видеопамять заполнялась: до {N(vu.Max / 1024, 1)} из {N(h.VramTotalMb / 1024, 1)} ГБ. Из-за этого бывают статтеры и подгрузка текстур; снизьте качество текстур или разрешение.");
        if (h.RamUsedGb is { } ru && h.RamTotalGb is > 0 && ru.Max >= h.RamTotalGb * 0.9)
            Add("warning", "ram-full",
                $"System RAM nearly full: up to {N(ru.Max, 1)} of {N(h.RamTotalGb, 1)} GB. Close background apps; paging to disk causes hitches.",
                $"Оперативная память почти заполнена: до {N(ru.Max, 1)} из {N(h.RamTotalGb, 1)} ГБ. Закройте фоновые программы, иначе Windows сбрасывает память на диск и игра подтормаживает.");

        // Frame pacing
        if (f.StuttersPerMinute is >= 6)
            Add("warning", "stutters",
                $"Frequent stutters: {f.Stutters} frames ({N(f.StuttersPerMinute, 1)} per minute) took more than twice the usual frame time; {f.Hitches100Ms} hitches of 100 ms or more.",
                $"Частые статтеры: {f.Stutters} кадров ({N(f.StuttersPerMinute, 1)} в минуту) шли вдвое дольше обычного; рывков от 100 мс: {f.Hitches100Ms}.");
        else if (f.Hitches100Ms >= 5)
            Add("info", "hitches", $"{f.Hitches100Ms} hitches of 100 ms or more (max frame {N(f.MaxFrameTimeMs)} ms).",
                $"Рывков от 100 мс: {f.Hitches100Ms} (самый долгий кадр {N(f.MaxFrameTimeMs)} мс).");
        if (f.AvgFps is > 0 && f.Low1Fps is { } l1 && l1 < f.AvgFps * 0.5)
            Add("warning", "uneven-frametimes",
                $"Uneven frame times: 1% low {N(l1)} FPS is less than half of the average {N(f.AvgFps)} FPS. Usually CPU limits, shader compilation, VRAM or background tasks.",
                $"Неровные кадры: 1% low {N(l1)} FPS меньше половины среднего {N(f.AvgFps)} FPS. Обычно это упор в CPU, компиляция шейдеров, нехватка видеопамяти или фоновые задачи.");
        if (f.LongestFreezeSeconds >= 5)
            Add("warning", "freeze",
                $"The game froze: no frames for up to {f.LongestFreezeSeconds} s while the process was running ({f.FreezeSeconds} s in total).",
                $"Игра замирала: до {f.LongestFreezeSeconds} с без кадров при работающем процессе (всего {f.FreezeSeconds} с).");

        // Bottleneck
        if (h.GpuLoad is { } gl && f.AvgFps is > 0)
        {
            if (gl.Avg >= 90)
                Add("info", "gpu-bound", $"GPU-bound: average GPU load {N(gl.Avg)}%. FPS is limited by the graphics card (normal for demanding games).",
                    $"Упор в видеокарту: средняя загрузка GPU {N(gl.Avg)}%. FPS ограничивает видеокарта, для тяжёлых игр это нормально.");
            else if (gl.Avg < 70 && f.FreezeSeconds < s.DurationSeconds / 2)
                Add("info", "gpu-underused",
                    $"GPU underused: average load {N(gl.Avg)}%. FPS is limited by something else: CPU (one busy thread does not show in total CPU load {N(h.CpuLoad?.Avg)}%), an FPS cap / V-Sync, or the game engine.",
                    $"Видеокарта недогружена: в среднем {N(gl.Avg)}%. FPS ограничивает что-то другое: процессор (одно занятое ядро не видно в общей загрузке {N(h.CpuLoad?.Avg)}%), ограничитель FPS / V-Sync или движок игры.");
        }

        if (h.OnBatteryShare is >= 0.5)
            Add("info", "on-battery", $"Played on battery for {N(h.OnBatteryShare * 100)}% of the session: laptops cut CPU/GPU power on battery.",
                $"{N(h.OnBatteryShare * 100)}% сессии ноутбук работал от батареи: в этом режиме мощность CPU и GPU урезается.");

        // Against previous runs
        if (s.Comparison is { } c)
        {
            var reasons = new List<(string En, string Ru)>();
            if (s.Hardware.CpuTemp?.Max is { } ctm && c.CpuTempMax is { } pct && ctm - pct >= 5)
                reasons.Add(($"CPU max temperature {N(ctm)} °C vs {N(pct)} °C", $"CPU нагревался до {N(ctm)} °C против {N(pct)} °C"));
            if (s.Hardware.GpuTemp?.Max is { } gtm && c.GpuTempMax is { } pgt && gtm - pgt >= 5)
                reasons.Add(($"GPU max temperature {N(gtm)} °C vs {N(pgt)} °C", $"видеокарта до {N(gtm)} °C против {N(pgt)} °C"));
            if (Drop(s.Hardware.CpuClockMhz?.Avg, c.CpuClockAvg) is >= 5 and var cd)
                reasons.Add(($"CPU clock {cd}% lower ({N(s.Hardware.CpuClockMhz?.Avg)} vs {N(c.CpuClockAvg)} MHz)", $"частота CPU ниже на {cd}% ({N(s.Hardware.CpuClockMhz?.Avg)} против {N(c.CpuClockAvg)} МГц)"));
            if (Drop(s.Hardware.GpuClockMhz?.Avg, c.GpuClockAvg) is >= 5 and var gd)
                reasons.Add(($"GPU clock {gd}% lower ({N(s.Hardware.GpuClockMhz?.Avg)} vs {N(c.GpuClockAvg)} MHz)", $"частота GPU ниже на {gd}% ({N(s.Hardware.GpuClockMhz?.Avg)} против {N(c.GpuClockAvg)} МГц)"));
            if (s.Hardware.OnBatteryShare is >= 0.5 && c.OnBatteryShare is < 0.5)
                reasons.Add(("this run was on battery", "эта игра шла от батареи"));
            if (s.Hardware.VramUsedMb?.Max is { } vm && c.VramMaxMb is { } pvm && vm - pvm >= 1024)
                reasons.Add(($"VRAM use up to {N(vm / 1024, 1)} GB vs {N(pvm / 1024, 1)} GB", $"видеопамяти занято до {N(vm / 1024, 1)} ГБ против {N(pvm / 1024, 1)} ГБ"));
            var why = reasons.Count == 0 ? ("", "") : (" Differences: " + string.Join("; ", reasons.Select(r => r.En)) + ".", " Отличия: " + string.Join("; ", reasons.Select(r => r.Ru)) + ".");
            var runs = c.PreviousRuns;

            if (c.AvgFpsChangePercent is <= -10 || c.Low1FpsChangePercent is <= -15)
                Add("warning", "slower-than-before",
                    $"Slower than previous runs of this game: average {N(s.Frames.AvgFps)} FPS vs {N(c.AvgFps)} ({Signed(c.AvgFpsChangePercent)}%), 1% low {N(s.Frames.Low1Fps)} vs {N(c.Low1Fps)} ({Signed(c.Low1FpsChangePercent)}%), median of {runs} run(s).{why.Item1} Settings, game version, drivers or the scene can also differ.",
                    $"Медленнее, чем раньше в этой игре: средний FPS {N(s.Frames.AvgFps)} против {N(c.AvgFps)} ({Signed(c.AvgFpsChangePercent)}%), 1% low {N(s.Frames.Low1Fps)} против {N(c.Low1Fps)} ({Signed(c.Low1FpsChangePercent)}%), медиана {runs} прошлых запусков.{why.Item2} Ещё могли отличаться настройки, версия игры, драйвер или сцена.");
            else if (c.AvgFpsChangePercent is >= 10)
                Add("info", "faster-than-before",
                    $"Faster than previous runs: average {N(s.Frames.AvgFps)} FPS vs {N(c.AvgFps)} ({Signed(c.AvgFpsChangePercent)}%).",
                    $"Быстрее, чем раньше: средний FPS {N(s.Frames.AvgFps)} против {N(c.AvgFps)} ({Signed(c.AvgFpsChangePercent)}%).");
        }

        // Most severe first, stable within a level.
        return list.Select((x, i) => (x, i)).OrderBy(p => Rank(p.x.Severity)).ThenBy(p => p.i).Select(p => p.x).ToList();
    }

    private static int Rank(string sev) => sev switch { "critical" => 0, "warning" => 1, _ => 2 };

    internal static double? Median(IEnumerable<double?> values)
    {
        var v = values.Where(x => x is not null && double.IsFinite(x.Value)).Select(x => x!.Value).OrderBy(x => x).ToList();
        if (v.Count == 0) return null;
        var m = v.Count % 2 == 1 ? v[v.Count / 2] : (v[v.Count / 2 - 1] + v[v.Count / 2]) / 2;
        return Math.Round(m, 1);
    }

    private static double? Change(double? now, double? before) =>
        now is { } a && before is > 0 ? Math.Round((a - before.Value) / before.Value * 100, 1) : null;

    /// <summary>How much lower <paramref name="now"/> is than <paramref name="reference"/>, whole %; null if unknown.</summary>
    private static int? Drop(double? now, double? reference) =>
        now is { } a && reference is > 0 ? (int)Math.Round((reference.Value - a) / reference.Value * 100) : null;

    private static int Pct(int seconds, double total) => total > 0 ? (int)Math.Round(seconds / total * 100) : 0;
    internal static string N(double? v, int digits = 0) =>
        v is { } x ? Math.Round(x, digits).ToString(digits == 0 ? "0" : "0." + new string('#', digits), CultureInfo.InvariantCulture) : "?";
    private static string Signed(double? v) => v is { } x ? (x > 0 ? "+" : "") + N(x, 1) : "?";
    private static string T(DateTimeOffset t) => t.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);
}
