using FiftyCal.Core.Localization;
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
        var changes = prev.Count == 0 ? null
            : FiftyCal.Core.Inventory.InventoryDiff.Compare(prev[0].Inventory, s.Inventory)
                .Concat(FiftyCal.Core.Inventory.InventoryDiff.Compare(prev[0].GameVersion, s.GameVersion)).ToList();
        s = s with { Comparison = cmp, ChangesSincePrevious = changes };
        var findings = Findings(s, o);
        if (prev.Count > 0 && GraphicsChanges(prev[0].Graphics, s.Graphics) is { Count: > 0 } graphicsChanges)
        {
            var text = string.Join("; ", graphicsChanges.Take(8));
            findings.Add(new SessionFinding
            {
                Severity = "info", Code = "graphics-settings-changed",
                Text = $"Graphics settings changed since the previous run ({prev[0].Id}): {text}. Compare FPS and 1% low with that run to see the effect.",
                TextRu = L.Format(L.Russian, "С прошлого запуска изменились настройки графики: {0}. Сравните FPS и 1% low с прошлым запуском.", text),
                TextUk = L.Format(L.Ukrainian, "С прошлого запуска изменились настройки графики: {0}. Сравните FPS и 1% low с прошлым запуском.", text),
            });
        }
        if (prev.Count > 0 && changes is { Count: > 0 })
            findings.Add(SystemChanged(s, prev[0], changes));
        return s with { Findings = findings };
    }

    /// <summary>Localized label of what changed.</summary>
    public static LocText KindLabel(string kind) => kind switch
    {
        FiftyCal.Core.Inventory.InventoryKinds.Windows => LocText.Of("Windows"),
        FiftyCal.Core.Inventory.InventoryKinds.GpuDriver => LocText.Of("драйвер видеокарты"),
        FiftyCal.Core.Inventory.InventoryKinds.Bios => LocText.Of("BIOS"),
        FiftyCal.Core.Inventory.InventoryKinds.PowerPlan => LocText.Of("план электропитания"),
        FiftyCal.Core.Inventory.InventoryKinds.Display => LocText.Of("монитор"),
        FiftyCal.Core.Inventory.InventoryKinds.Ram => LocText.Of("оперативная память"),
        FiftyCal.Core.Inventory.InventoryKinds.Cpu => LocText.Of("процессор"),
        FiftyCal.Core.Inventory.InventoryKinds.Gpu => LocText.Of("видеокарта"),
        FiftyCal.Core.Inventory.InventoryKinds.Game => LocText.Of("версия игры"),
        _ => new LocText(kind, kind),
    };

    private static SessionFinding SystemChanged(GameSession s, GameSession prev, List<FiftyCal.Core.Inventory.InventoryChange> changes)
    {
        string Item(FiftyCal.Core.Inventory.InventoryChange c, string label) => $"{label}: {c.Before ?? "—"} → {c.After ?? "—"}";
        var en = string.Join("; ", changes.Select(c => c.Text));
        var ru = string.Join("; ", changes.Select(c => Item(c, KindLabel(c.Kind).Ru)));
        var uk = string.Join("; ", changes.Select(c => Item(c, KindLabel(c.Kind).Uk)));
        var fps = Change(s.Frames.AvgFps, prev.Frames.AvgFps);
        var low = Change(s.Frames.Low1Fps, prev.Frames.Low1Fps);
        var game = changes.Any(c => c.Kind == FiftyCal.Core.Inventory.InventoryKinds.Game);
        return new SessionFinding
        {
            Severity = fps is <= -10 || low is <= -15 ? "warning" : "info",
            Code = game ? "game-updated" : "system-changed",
            Text = $"Changed since the previous run ({prev.Id}): {en}. Average FPS {N(prev.Frames.AvgFps)} → {N(s.Frames.AvgFps)} ({Signed(fps)}%), 1% low {N(prev.Frames.Low1Fps)} → {N(s.Frames.Low1Fps)} ({Signed(low)}%). One run each can differ by scene; compare a few runs before blaming the change.",
            TextRu = L.Format(L.Russian, "С прошлого запуска изменилось: {0}. Средний FPS {1} → {2} ({3}%), 1% low {4} → {5} ({6}%). Один запуск мог отличаться сценой: сравните несколько запусков, прежде чем винить изменение.",
                ru, N(prev.Frames.AvgFps), N(s.Frames.AvgFps), Signed(fps), N(prev.Frames.Low1Fps), N(s.Frames.Low1Fps), Signed(low)),
            TextUk = L.Format(L.Ukrainian, "С прошлого запуска изменилось: {0}. Средний FPS {1} → {2} ({3}%), 1% low {4} → {5} ({6}%). Один запуск мог отличаться сценой: сравните несколько запусков, прежде чем винить изменение.",
                uk, N(prev.Frames.AvgFps), N(s.Frames.AvgFps), Signed(fps), N(prev.Frames.Low1Fps), N(s.Frames.Low1Fps), Signed(low)),
        };
    }

    /// <summary>"Shadows: 3 (Epic) → 1 (Medium)" for every setting that differs between two runs.</summary>
    public static List<string> GraphicsChanges(FiftyCal.Core.Games.GameGraphics? before, FiftyCal.Core.Games.GameGraphics? now)
    {
        var list = new List<string>();
        if (before is null || now is null) return list;
        static Dictionary<string, string> Map(FiftyCal.Core.Games.GameGraphics g) =>
            g.Settings.Concat(g.DriverSettings.Select(d => d with { Name = "Driver: " + d.Name, Value = StripSource(d.Value) }))
                .GroupBy(x => x.Name).ToDictionary(x => x.Key, x => x.Last().Value);
        var a = Map(before);
        var b = Map(now);
        foreach (var (k, v) in b)
        {
            if (!a.TryGetValue(k, out var old)) { if (k.StartsWith("Driver: ", StringComparison.Ordinal)) list.Add($"{k}: default → {v}"); }
            else if (old != v) list.Add($"{k}: {old} → {v}");
        }
        foreach (var (k, v) in a)
            if (!b.ContainsKey(k) && k.StartsWith("Driver: ", StringComparison.Ordinal)) list.Add($"{k}: {v} → default");
        return list;
    }

    /// <summary>Driver values carry "(game profile, set by 50cal)": compare the values only.</summary>
    private static string StripSource(string v)
    {
        var i = v.LastIndexOf(" (", StringComparison.Ordinal);
        return i > 0 ? v[..i] : v;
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

        // Русский и украинский пишем сразу: служба не знает, на каком языке откроют Bullet Monitor.
        void Add(string sev, string code, string en, LocText loc) => list.Add(new SessionFinding { Severity = sev, Code = code, Text = en, TextRu = loc.Ru, TextUk = loc.Uk });

        if (s.EndedBadly)
            Add("critical", "ended-unexpectedly",
                $"The session was cut off: monitoring stopped during the game without finishing it (BSOD, freeze with a forced restart, or power loss) at about {T(s.End)}. Check the crash report for this time.",
                LocText.Of("Сессия оборвалась: мониторинг остановился посреди игры (синий экран, зависание с перезагрузкой или пропало питание) около {0:dd.MM HH:mm}. Смотрите отчёт о сбое на это время.", s.End.ToLocalTime()));

        // CPU heat and throttling
        if (h.CpuTemp is { } ct && ct.Max >= o.CpuHotC)
        {
            var share = Pct(h.CpuHotSeconds, s.DurationSeconds);
            var drop = Drop(h.CpuClockWhenHotMhz, h.CpuClockWhenCoolMhz);
            // Near the limit at a light load: cooling (dust, dried paste, quiet fan profile) or boost settings, not heavy work.
            var light = h.CpuLoad is { } cl && cl.Avg < 30
                ? ($" This was at a light average CPU load ({N(cl.Avg)}%): points to weak cooling (dust, dried thermal paste, a quiet fan profile) or aggressive boost settings, not to heavy work.",
                   LocText.Of(" И это при небольшой средней загрузке CPU ({0}%): похоже на слабое охлаждение (пыль, высохшая термопаста, тихий профиль вентиляторов) или агрессивный буст, а не на тяжёлую работу.", N(cl.Avg)))
                : ("", new LocText("", ""));
            var noClock = h.CpuClockWhenHotMhz is null && h.CpuClockWhenCoolMhz is null
                ? (" CPU clock was not recorded, so throttling could not be checked.", LocText.Of(" Частота CPU не записывалась, поэтому троттлинг проверить нельзя."))
                : ("", new LocText("", ""));
            if (drop is >= 7)
                Add("warning", "cpu-thermal-throttling",
                    $"CPU thermal throttling: CPU reached {N(ct.Max)} °C and was at or above {N(o.CpuHotC)} °C for {h.CpuHotSeconds} s ({share}% of the session); while hot its average clock was {N(h.CpuClockWhenHotMhz)} MHz vs {N(h.CpuClockWhenCoolMhz)} MHz when cooler (-{drop}%).{light.Item1}",
                    LocText.Of("Троттлинг CPU от перегрева: CPU нагревался до {0} °C, {1} с ({2}% сессии) было {3} °C и выше; в это время частота в среднем {4} МГц против {5} МГц, когда холоднее (−{6}%).{7}", N(ct.Max), h.CpuHotSeconds, share, N(o.CpuHotC), N(h.CpuClockWhenHotMhz), N(h.CpuClockWhenCoolMhz), drop, light.Item2));
            else
                Add(ct.Max >= 100 ? "warning" : "info", "cpu-hot",
                    $"CPU ran hot: up to {N(ct.Max)} °C, {h.CpuHotSeconds} s ({share}% of the session) at or above {N(o.CpuHotC)} °C.{(drop is null ? "" : $" No clear clock drop while hot ({N(h.CpuClockWhenHotMhz)} vs {N(h.CpuClockWhenCoolMhz)} MHz).")}{light.Item1}{noClock.Item1}",
                    LocText.Of("CPU горячий: до {0} °C, {1} с ({2}% сессии) {3} °C и выше.{4}{5}{6}", N(ct.Max), h.CpuHotSeconds, share, N(o.CpuHotC),
                        drop is null ? new LocText("", "") : LocText.Of(" Заметного падения частоты нет ({0} против {1} МГц).", N(h.CpuClockWhenHotMhz), N(h.CpuClockWhenCoolMhz)),
                        light.Item2, noClock.Item2));
        }

        // GPU heat and throttling
        if (h.GpuTemp is { } gt && gt.Max >= o.GpuHotC)
        {
            var share = Pct(h.GpuHotSeconds, s.DurationSeconds);
            var drop = Drop(h.GpuClockWhenHotMhz, h.GpuClockWhenCoolMhz);
            if (drop is >= 7)
                Add("warning", "gpu-thermal-throttling",
                    $"GPU thermal throttling: GPU reached {N(gt.Max)} °C, {h.GpuHotSeconds} s ({share}%) at or above {N(o.GpuHotC)} °C; clock while hot {N(h.GpuClockWhenHotMhz)} MHz vs {N(h.GpuClockWhenCoolMhz)} MHz when cooler (-{drop}%).",
                    LocText.Of("Троттлинг видеокарты от перегрева: до {0} °C, {1} с ({2}%) {3} °C и выше; частота в это время {4} МГц против {5} МГц (−{6}%).", N(gt.Max), h.GpuHotSeconds, share, N(o.GpuHotC), N(h.GpuClockWhenHotMhz), N(h.GpuClockWhenCoolMhz), drop));
            else
                Add("info", "gpu-hot",
                    $"GPU ran hot: up to {N(gt.Max)} °C, {h.GpuHotSeconds} s ({share}%) at or above {N(o.GpuHotC)} °C.",
                    LocText.Of("Видеокарта горячая: до {0} °C, {1} с ({2}%) {3} °C и выше.", N(gt.Max), h.GpuHotSeconds, share, N(o.GpuHotC)));
        }
        if (h.GpuHotSpot is { } hs && hs.Max >= 105)
            Add("warning", "gpu-hotspot", $"GPU hot spot reached {N(hs.Max)} °C (GUESS: above ~105 °C clocks drop; check thermal paste/pads).",
                LocText.Of("Hot spot видеокарты дошёл до {0} °C (выше ~105 °C частоты снижаются; стоит проверить термопасту/прокладки).", N(hs.Max)));

        // Memory
        if (h.VramUsedMb is { } vu && h.VramTotalMb is > 0 && vu.Max >= h.VramTotalMb * 0.95)
            Add("warning", "vram-full",
                $"Video memory was full: up to {N(vu.Max / 1024, 1)} of {N(h.VramTotalMb / 1024, 1)} GB. Full VRAM causes stutters and texture pop-in; lower texture quality or resolution.",
                LocText.Of("Видеопамять заполнялась: до {0} из {1} ГБ. Из-за этого бывают статтеры и подгрузка текстур; снизьте качество текстур или разрешение.", N(vu.Max / 1024, 1), N(h.VramTotalMb / 1024, 1)));
        if (h.RamUsedGb is { } ru && h.RamTotalGb is > 0 && ru.Max >= h.RamTotalGb * 0.9)
            Add("warning", "ram-full",
                $"System RAM nearly full: up to {N(ru.Max, 1)} of {N(h.RamTotalGb, 1)} GB. Close background apps; paging to disk causes hitches.",
                LocText.Of("Оперативная память почти заполнена: до {0} из {1} ГБ. Закройте фоновые программы, иначе Windows сбрасывает память на диск и игра подтормаживает.", N(ru.Max, 1), N(h.RamTotalGb, 1)));

        // Frame pacing
        if (f.StuttersPerMinute is >= 6)
            Add("warning", "stutters",
                $"Frequent stutters: {f.Stutters} frames ({N(f.StuttersPerMinute, 1)} per minute) took more than twice the usual frame time; {f.Hitches100Ms} hitches of 100 ms or more.",
                LocText.Of("Частые статтеры: {0} кадров ({1} в минуту) шли вдвое дольше обычного; рывков от 100 мс: {2}.", f.Stutters, N(f.StuttersPerMinute, 1), f.Hitches100Ms));
        else if (f.Hitches100Ms >= 5)
            Add("info", "hitches", $"{f.Hitches100Ms} hitches of 100 ms or more (max frame {N(f.MaxFrameTimeMs)} ms).",
                LocText.Of("Рывков от 100 мс: {0} (самый долгий кадр {1} мс).", f.Hitches100Ms, N(f.MaxFrameTimeMs)));
        if (f.AvgFps is > 0 && f.Low1Fps is { } l1 && l1 < f.AvgFps * 0.5)
            Add("warning", "uneven-frametimes",
                $"Uneven frame times: 1% low {N(l1)} FPS is less than half of the average {N(f.AvgFps)} FPS. Usually CPU limits, shader compilation, VRAM or background tasks.",
                LocText.Of("Неровные кадры: 1% low {0} FPS меньше половины среднего {1} FPS. Обычно это упор в CPU, компиляция шейдеров, нехватка видеопамяти или фоновые задачи.", N(l1), N(f.AvgFps)));
        if (f.LongestFreezeSeconds >= 5)
            Add("warning", "freeze",
                $"The game froze: no frames for up to {f.LongestFreezeSeconds} s while the process was running ({f.FreezeSeconds} s in total).",
                LocText.Of("Игра замирала: до {0} с без кадров при работающем процессе (всего {1} с).", f.LongestFreezeSeconds, f.FreezeSeconds));

        // Bottleneck by GPU load; per-frame CPU/GPU busy times (PacingFindings) are more precise when PresentMon gives them
        if (s.FramePacing?.GpuLimitedShare is null && h.GpuLoad is { } gl && f.AvgFps is > 0)
        {
            if (gl.Avg >= 90)
                Add("info", "gpu-bound", $"GPU-bound: average GPU load {N(gl.Avg)}%. FPS is limited by the graphics card (normal for demanding games).",
                    LocText.Of("Упор в видеокарту: средняя загрузка GPU {0}%. FPS ограничивает видеокарта, для тяжёлых игр это нормально.", N(gl.Avg)));
            else if (gl.Avg < 70 && f.FreezeSeconds < s.DurationSeconds / 2)
                Add("info", "gpu-underused",
                    $"GPU underused: average load {N(gl.Avg)}%. FPS is limited by something else: CPU (one busy thread does not show in total CPU load {N(h.CpuLoad?.Avg)}%), an FPS cap / V-Sync, or the game engine.",
                    LocText.Of("Видеокарта недогружена: в среднем {0}%. FPS ограничивает что-то другое: процессор (одно занятое ядро не видно в общей загрузке {1}%), ограничитель FPS / V-Sync или движок игры.", N(gl.Avg), N(h.CpuLoad?.Avg)));
        }

        if (h.OnBatteryShare is >= 0.5)
            Add("info", "on-battery", $"Played on battery for {N(h.OnBatteryShare * 100)}% of the session: laptops cut CPU/GPU power on battery.",
                LocText.Of("{0}% сессии ноутбук работал от батареи: в этом режиме мощность CPU и GPU урезается.", N(h.OnBatteryShare * 100)));

        HitchFindings(s, Add);
        PacingFindings(s, Add);
        NetworkFindings(s, Add);

        // Against previous runs
        if (s.Comparison is { } c)
        {
            var reasons = new List<(string En, LocText Loc)>();
            if (s.Hardware.CpuTemp?.Max is { } ctm && c.CpuTempMax is { } pct && ctm - pct >= 5)
                reasons.Add(($"CPU max temperature {N(ctm)} °C vs {N(pct)} °C", LocText.Of("CPU нагревался до {0} °C против {1} °C", N(ctm), N(pct))));
            if (s.Hardware.GpuTemp?.Max is { } gtm && c.GpuTempMax is { } pgt && gtm - pgt >= 5)
                reasons.Add(($"GPU max temperature {N(gtm)} °C vs {N(pgt)} °C", LocText.Of("видеокарта до {0} °C против {1} °C", N(gtm), N(pgt))));
            if (Drop(s.Hardware.CpuClockMhz?.Avg, c.CpuClockAvg) is >= 5 and var cd)
                reasons.Add(($"CPU clock {cd}% lower ({N(s.Hardware.CpuClockMhz?.Avg)} vs {N(c.CpuClockAvg)} MHz)", LocText.Of("частота CPU ниже на {0}% ({1} против {2} МГц)", cd, N(s.Hardware.CpuClockMhz?.Avg), N(c.CpuClockAvg))));
            if (Drop(s.Hardware.GpuClockMhz?.Avg, c.GpuClockAvg) is >= 5 and var gd)
                reasons.Add(($"GPU clock {gd}% lower ({N(s.Hardware.GpuClockMhz?.Avg)} vs {N(c.GpuClockAvg)} MHz)", LocText.Of("частота GPU ниже на {0}% ({1} против {2} МГц)", gd, N(s.Hardware.GpuClockMhz?.Avg), N(c.GpuClockAvg))));
            if (s.Hardware.OnBatteryShare is >= 0.5 && c.OnBatteryShare is < 0.5)
                reasons.Add(("this run was on battery", LocText.Of("эта игра шла от батареи")));
            foreach (var ch in s.ChangesSincePrevious ?? [])
                reasons.Add((ch.Text, LocText.Of("{0}: {1} → {2}", KindLabel(ch.Kind), ch.Before ?? "—", ch.After ?? "—")));
            if (s.Hardware.VramUsedMb?.Max is { } vm && c.VramMaxMb is { } pvm && vm - pvm >= 1024)
                reasons.Add(($"VRAM use up to {N(vm / 1024, 1)} GB vs {N(pvm / 1024, 1)} GB", LocText.Of("видеопамяти занято до {0} ГБ против {1} ГБ", N(vm / 1024, 1), N(pvm / 1024, 1))));
            var why = reasons.Count == 0
                ? ("", new LocText("", ""))
                : (" Differences: " + string.Join("; ", reasons.Select(r => r.En)) + ".",
                   new LocText(L.Get(L.Russian, " Отличия: ") + string.Join("; ", reasons.Select(r => r.Loc.Ru)) + ".",
                               L.Get(L.Ukrainian, " Отличия: ") + string.Join("; ", reasons.Select(r => r.Loc.Uk)) + "."));
            var runs = c.PreviousRuns;

            if (c.AvgFpsChangePercent is <= -10 || c.Low1FpsChangePercent is <= -15)
                Add("warning", "slower-than-before",
                    $"Slower than previous runs of this game: average {N(s.Frames.AvgFps)} FPS vs {N(c.AvgFps)} ({Signed(c.AvgFpsChangePercent)}%), 1% low {N(s.Frames.Low1Fps)} vs {N(c.Low1Fps)} ({Signed(c.Low1FpsChangePercent)}%), median of {runs} run(s).{why.Item1} Settings, game version, drivers or the scene can also differ.",
                    LocText.Of("Медленнее, чем раньше в этой игре: средний FPS {0} против {1} ({2}%), 1% low {3} против {4} ({5}%), медиана {6} прошлых запусков.{7} Ещё могли отличаться настройки, версия игры, драйвер или сцена.", N(s.Frames.AvgFps), N(c.AvgFps), Signed(c.AvgFpsChangePercent), N(s.Frames.Low1Fps), N(c.Low1Fps), Signed(c.Low1FpsChangePercent), runs, why.Item2));
            else if (c.AvgFpsChangePercent is >= 10)
                Add("info", "faster-than-before",
                    $"Faster than previous runs: average {N(s.Frames.AvgFps)} FPS vs {N(c.AvgFps)} ({Signed(c.AvgFpsChangePercent)}%).",
                    LocText.Of("Быстрее, чем раньше: средний FPS {0} против {1} ({2}%).", N(s.Frames.AvgFps), N(c.AvgFps), Signed(c.AvgFpsChangePercent)));
        }

        // Most severe first, stable within a level.
        return list.Select((x, i) => (x, i)).OrderBy(p => Rank(p.x.Severity)).ThenBy(p => p.i).Select(p => p.x).ToList();
    }

    /// <summary>Russian/Ukrainian name and advice per hitch cause (English is in the Markdown report).</summary>
    private static (string En, LocText Name, string EnAdvice, LocText Advice) Cause(string code, string? process) => code switch
    {
        HitchCodes.VramFull => ("VRAM full", LocText.Of("переполнение видеопамяти"),
            "lower texture quality or resolution", LocText.Of("снизьте качество текстур или разрешение")),
        HitchCodes.DriverLatency => ("driver latency (DPC/ISR)", LocText.Of("задержка драйвера (DPC/ISR)"),
            "run the driver latency test on the PC Health page; update or disable the named driver (often network, Wi-Fi, audio or ACPI)",
            LocText.Of("запустите проверку задержек драйверов на странице «Здоровье ПК»; обновите или отключите найденный драйвер (часто сеть, Wi-Fi, звук или ACPI)")),
        HitchCodes.Paging => ("paging (RAM swapped to disk)", LocText.Of("подкачка (память сбрасывалась на диск)"),
            "close background programs; if RAM is often full, the game needs more memory", LocText.Of("закройте фоновые программы; если память часто заполнена, игре её не хватает")),
        HitchCodes.RamFull => ("RAM nearly full", LocText.Of("оперативная память почти заполнена"),
            "close background programs", LocText.Of("закройте фоновые программы")),
        HitchCodes.AssetStreaming => ("loading from disk", LocText.Of("подгрузка с диска"),
            "keep the game on an SSD/NVMe drive, not on a hard disk", LocText.Of("держите игру на SSD/NVMe, а не на жёстком диске")),
        HitchCodes.GameCpuSpike => ("CPU spike in the game (often shader compilation)", LocText.Of("всплеск работы CPU в игре (часто компиляция шейдеров)"),
            "shader stutter fades after the first run of a scene; after a driver update shaders are compiled again",
            LocText.Of("статтеры шейдеров проходят после первого прохождения места; после обновления драйвера шейдеры собираются заново")),
        HitchCodes.CpuThreadLimit => ("main-thread limit", LocText.Of("упор в главный поток CPU"),
            "cap FPS a bit below the average and lower CPU-heavy settings (view distance, crowds, physics)",
            LocText.Of("ограничьте FPS чуть ниже среднего и снизьте настройки, нагружающие CPU (дальность, толпы, физика)")),
        HitchCodes.BackgroundProcess => ($"background program {process}", LocText.Of("фоновая программа {0}", process ?? "?"),
            $"close {process} or pause its work while playing", LocText.Of("закройте {0} или отложите его работу на время игры", process ?? "?")),
        HitchCodes.CpuThrottling or HitchCodes.GpuThrottling => ("thermal throttling", LocText.Of("троттлинг от перегрева"),
            "improve cooling (clean dust, cooling pad, fan profile)", LocText.Of("улучшите охлаждение (чистка от пыли, подставка, профиль вентиляторов)")),
        HitchCodes.ClockDrop => ("clock drop without heat (power limit)", LocText.Of("падение частот без перегрева (лимит питания)"),
            "check the power plan and the laptop's performance mode", LocText.Of("проверьте план электропитания и режим производительности ноутбука")),
        HitchCodes.PowerSource => ("switch to battery", LocText.Of("переход на батарею"),
            "play plugged in", LocText.Of("играйте от сети")),
        _ => ("not measured", LocText.Of("причина не измерена"),
            "the cause is outside what 50cal measures yet (driver latency, network, the game itself)",
            LocText.Of("причина вне того, что 50cal пока измеряет (задержки драйверов, сеть, сама игра)")),
    };

    /// <summary>Frame budget (CPU vs GPU), FPS above the refresh rate, V-Sync judder, latency and uneven pacing.</summary>
    /// <summary>
    /// Where the network breaks: router (Wi-Fi/cable) vs the provider vs the game server, by comparing loss and jitter
    /// along the path. Plus programs that loaded the connection during the game.
    /// </summary>
    private static void NetworkFindings(GameSession s, Action<string, string, string, LocText> add)
    {
        if (s.Network is not { Seconds: >= 60 } n) return;
        var gw = n.Ping(FiftyCal.Core.Network.PingTargets.Gateway);
        var isp = n.Ping(FiftyCal.Core.Network.PingTargets.Isp);
        var srv = n.Ping(FiftyCal.Core.Network.PingTargets.GameServer);
        static bool Bad(FiftyCal.Core.Network.PingSummary? p, double loss, double jitter) =>
            p is { Sent: >= 30 } && (p.LossPercent >= loss || p.JitterMs >= jitter || p.LossBursts >= 2);
        var wifi = n.Connection == "wifi";

        if (Bad(gw, 1, 10))
            add("warning", "network-local",
                $"The connection to the router itself is unstable: loss {N(gw!.LossPercent, 1)}%, jitter {N(gw.JitterMs, 1)} ms, ping up to {N(gw.MaxMs)} ms{(wifi ? " over Wi-Fi" : "")}. The problem is at home, not at the provider or the game: " +
                (wifi ? "move closer to the router, use 5 GHz, or connect by cable." : "check the cable and the router (reboot, firmware)."),
                LocText.Of(wifi
                        ? "Нестабильна уже связь с роутером: потери {0}%, джиттер {1} мс, пинг до {2} мс по Wi-Fi. Проблема дома, а не у провайдера или игры: сядьте ближе к роутеру, включите 5 ГГц или подключите кабель."
                        : "Нестабильна уже связь с роутером: потери {0}%, джиттер {1} мс, пинг до {2} мс. Проблема дома, а не у провайдера или игры: проверьте кабель и роутер (перезагрузка, прошивка).",
                    N(gw.LossPercent, 1), N(gw.JitterMs, 1), N(gw.MaxMs)));
        else if (gw is { Sent: >= 30 } && Bad(isp, 1, 15))
            add("warning", "network-isp",
                $"Home network is fine (router: loss {N(gw.LossPercent, 1)}%, jitter {N(gw.JitterMs, 1)} ms), but the provider's first node loses {N(isp!.LossPercent, 1)}% with jitter {N(isp.JitterMs, 1)} ms. The problem is on the provider's side: send them these numbers and the time of the game.",
                LocText.Of("Домашняя сеть в порядке (роутер: потери {0}%, джиттер {1} мс), а первый узел провайдера теряет {2}% с джиттером {3} мс. Проблема у провайдера: отправьте ему эти цифры и время игры.",
                    N(gw.LossPercent, 1), N(gw.JitterMs, 1), N(isp.LossPercent, 1), N(isp.JitterMs, 1)));
        else if (srv is { Sent: >= 30 } && !Bad(gw, 1, 10) && !Bad(isp, 1, 15) && (srv.LossPercent >= 2 || srv.AvgMs >= 120))
            add("info", "network-server",
                $"Up to the provider everything is fine, but the game server ({n.GameServer}) answers with {N(srv.AvgMs)} ms on average and {N(srv.LossPercent, 1)}% loss. The server is far away or overloaded: pick a closer region in the game if it allows.",
                LocText.Of("До провайдера всё в порядке, а сервер игры ({0}) отвечает в среднем за {1} мс с потерями {2}%. Сервер далеко или перегружен: если игра позволяет, выберите регион ближе.",
                    n.GameServer, N(srv.AvgMs), N(srv.LossPercent, 1)));

        var busy = n.Others.Where(o => o.AvgDownMbps >= 5 || o.AvgUpMbps >= 2 || o.BusySeconds >= n.Seconds / 3).Take(3).ToList();
        if (busy.Count > 0)
        {
            var list = string.Join(", ", busy.Select(b => $"{b.Name} ({N(b.AvgDownMbps, 1)}↓/{N(b.AvgUpMbps, 1)}↑ Mbit/s, max {N(b.MaxDownMbps)})"));
            var listLoc = string.Join(", ", busy.Select(b => $"{b.Name} ({N(b.AvgDownMbps, 1)}↓/{N(b.AvgUpMbps, 1)}↑, max {N(b.MaxDownMbps)})"));
            add(Bad(gw, 1, 10) || Bad(isp, 1, 15) ? "warning" : "info", "network-busy",
                $"Other programs used the connection during the game: {list}. Downloads and uploads (updates, torrents, cloud sync, streaming) raise ping and jitter; pause them while playing.",
                LocText.Of("Во время игры сеть занимали другие программы (Мбит/с): {0}. Загрузки и отдача (обновления, торренты, облачная синхронизация, стримы) поднимают пинг и джиттер: ставьте их на паузу на время игры.", listLoc));
        }
    }

    private static void PacingFindings(GameSession s, Action<string, string, string, LocText> add)
    {
        if (s.FramePacing is not { } p) return;
        var fps = s.Frames.AvgFps;

        if (p.CpuLimitedShare is >= 0.6)
            add("info", "frame-budget-cpu",
                $"CPU-bound: in {N(p.CpuLimitedShare * 100)}% of frames the game's CPU work took almost the whole frame (CPU {N(p.AvgCpuBusyMs, 1)} ms vs GPU {N(p.AvgGpuBusyMs, 1)} ms per frame). Lowering resolution or upscaling will not add FPS; lower CPU-heavy settings (view distance, crowds, physics, shadows distance) or enable frame generation.",
                LocText.Of("Упор в процессор: в {0}% кадров процессор был занят почти весь кадр (CPU {1} мс против GPU {2} мс на кадр). Снижение разрешения и DLSS/FSR FPS не прибавят; снижайте то, что грузит процессор: дальность прорисовки, толпы, физику, дальность теней, или включите генерацию кадров.",
                    N(p.CpuLimitedShare * 100), N(p.AvgCpuBusyMs, 1), N(p.AvgGpuBusyMs, 1)));
        else if (p.GpuLimitedShare is >= 0.6)
            add("info", "frame-budget-gpu",
                $"GPU-bound: in {N(p.GpuLimitedShare * 100)}% of frames the GPU was busy almost the whole frame (GPU {N(p.AvgGpuBusyMs, 1)} ms vs CPU {N(p.AvgCpuBusyMs, 1)} ms per frame). Resolution, upscaling (DLSS/FSR quality mode), shadows and ray tracing change FPS the most.",
                LocText.Of("Упор в видеокарту: в {0}% кадров видеокарта была занята почти весь кадр (GPU {1} мс против CPU {2} мс на кадр). Сильнее всего на FPS влияют разрешение, DLSS/FSR, тени и трассировка лучей.",
                    N(p.GpuLimitedShare * 100), N(p.AvgGpuBusyMs, 1), N(p.AvgCpuBusyMs, 1)));
        else if (p.OtherLimitedShare is >= 0.6)
            add("info", "frame-budget-other",
                $"Neither CPU nor GPU is the limit: in {N(p.OtherLimitedShare * 100)}% of frames both had spare time (CPU {N(p.AvgCpuBusyMs, 1)} ms, GPU {N(p.AvgGpuBusyMs, 1)} ms per frame). FPS is set by an FPS cap, V-Sync, or the game waiting on something (one engine thread, loading, network). If you did not cap FPS, check the in-game limiter, V-Sync and the driver's Max Frame Rate.",
                LocText.Of("Ни процессор, ни видеокарта не упираются: в {0}% кадров у обоих оставалось свободное время (CPU {1} мс, GPU {2} мс на кадр). FPS задаёт ограничитель FPS, V-Sync или ожидание внутри игры (один поток движка, подгрузка, сеть). Если вы FPS не ограничивали, проверьте ограничитель в игре, V-Sync и «Макс. частоту кадров» в драйвере.",
                    N(p.OtherLimitedShare * 100), N(p.AvgCpuBusyMs, 1), N(p.AvgGpuBusyMs, 1)));

        if (p.RefreshHz is > 0 and var hz && fps is { } avg && avg > hz * 1.15 && p.VSyncShare is not >= 0.5)
            add("info", "fps-above-refresh",
                $"Average {N(avg)} FPS on a {hz} Hz display without V-Sync: frames above {hz} are never fully shown, they only add heat, power and tearing. Cap FPS at about {hz - 3} (in the game or the driver's Max Frame Rate) for lower temperatures and steadier frame times; in competitive shooters an uncapped FPS still lowers input latency a little.",
                LocText.Of("Средний FPS {0} на экране {1} Гц без V-Sync: кадры сверх {1} целиком не показываются, а только греют и дают разрывы картинки. Ограничьте FPS на уровне около {2} (в игре или «Макс. частота кадров» в драйвере): будет холоднее и ровнее. В соревновательных шутерах FPS без ограничения всё же чуть снижает задержку ввода.",
                    N(avg), hz, hz - 3));

        if (p.RefreshHz is > 0 and var hz2 && fps is { } avg2 && p.VSyncShare is >= 0.5 && avg2 < hz2 * 0.9 && avg2 > hz2 * 0.4)
            add("warning", "vsync-judder",
                $"V-Sync is on but the game runs at {N(avg2)} FPS on a {hz2} Hz display: frames alternate between one and two refreshes, which looks like judder and adds latency. Use G-SYNC/FreeSync if the display supports it, or cap FPS at {hz2 / 2} for even motion, or lower settings to hold {hz2}.",
                LocText.Of("V-Sync включён, а игра выдаёт {0} FPS на экране {1} Гц: кадры показываются то один, то два обновления экрана, отсюда подёргивания и лишняя задержка. Включите G-SYNC/FreeSync, если монитор умеет, или ограничьте FPS на {2} для ровной картинки, или снизьте настройки, чтобы держать {1}.",
                    N(avg2), hz2, hz2 / 2));

        if (p.AvgLatencyMs is >= 60)
            add(p.AvgLatencyMs >= 90 ? "warning" : "info", "high-latency",
                $"Average latency from the frame's start to the screen is {N(p.AvgLatencyMs)} ms (95% of frames under {N(p.P95LatencyMs)} ms). Usual causes: V-Sync with a full render queue, GPU at 100% without a frame cap, frame generation. Turn on NVIDIA Reflex / AMD Anti-Lag or Low Latency Mode in the driver, or cap FPS a little below what the GPU can do.",
                LocText.Of("Задержка от начала кадра до экрана в среднем {0} мс (у 95% кадров до {1} мс). Обычно виноваты V-Sync с полной очередью кадров, видеокарта на 100% без ограничения FPS или генерация кадров. Включите NVIDIA Reflex / AMD Anti-Lag или «Режим низкой задержки» в драйвере, либо ограничьте FPS чуть ниже того, что выдаёт видеокарта.",
                    N(p.AvgLatencyMs), N(p.P95LatencyMs)));

        if (p.PacingErrorShare is >= 0.1)
            add(p.PacingErrorShare >= 0.25 ? "warning" : "info", "pacing-uneven",
                $"Uneven pacing: in {N(p.PacingErrorShare * 100)}% of frames the moment shown on screen was off the game's animation time by more than {N(FramePacingAccumulator.PacingErrorMs)} ms. Motion looks jerky even when FPS is fine. A frame cap that the game always reaches (in-game limiter or RTSS) and VRR usually fix it.",
                LocText.Of("Неровная подача кадров: в {0}% кадров момент показа на экране расходился со временем анимации игры больше чем на {1} мс. Движение выглядит рваным даже при хорошем FPS. Обычно помогает ограничение FPS, которое игра всегда держит (в игре или через RTSS), и G-SYNC/FreeSync.",
                    N(p.PacingErrorShare * 100), N(FramePacingAccumulator.PacingErrorMs)));
    }

    private static void HitchFindings(GameSession s, Action<string, string, string, LocText> add)
    {
        if (s.Hitches is { Episodes: >= 3 } hr)
        {
            var top = hr.PrimaryCauses.Take(3).ToList();
            var procOf = hr.Events.SelectMany(e => e.Causes).Where(c => c.Code == HitchCodes.BackgroundProcess && c.Process is not null)
                .GroupBy(c => c.Process!).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
            var parts = top.Select(c => (Cause(c.Code, procOf), c.Count)).ToList();
            var en = string.Join(", ", parts.Select(p => $"{p.Item1.En} ×{p.Count}"));
            var ru = string.Join(", ", parts.Select(p => $"{p.Item1.Name.Ru} ×{p.Count}"));
            var uk = string.Join(", ", parts.Select(p => $"{p.Item1.Name.Uk} ×{p.Count}"));
            var main = Cause(top[0].Code, procOf);
            var known = hr.PrimaryCauses.Where(c => c.Code != HitchCodes.Unknown).Sum(c => c.Count);
            var sev = hr.Episodes >= 5 && known * 2 >= hr.Episodes ? "warning" : "info";
            add(sev, "hitch-causes",
                $"{hr.Episodes} hitches analyzed (frame ≥ {N(hr.ThresholdMs)} ms or no frames). Most likely causes: {en}. First step: {main.EnAdvice}. Each hitch with its evidence is in the Hitches section.",
                LocText.Of("Разобрано рывков: {0} (кадр от {1} мс или кадров нет). Чаще всего причина: {2}. Что сделать сначала: {3}.",
                    hr.Episodes, N(hr.ThresholdMs), new LocText(ru, uk), main.Advice));
        }

        if (s.BackgroundProcesses is { Count: > 0 } bg
            && bg.OrderByDescending(p => p.Hitches).ThenByDescending(p => p.AvgCpuPercent).First() is var p0
            && (p0.Hitches >= 2 || p0.AvgCpuPercent >= 15 || p0.AvgGpuPercent >= 15))
        {
            add(p0.Hitches >= 3 ? "warning" : "info", "background-process",
                $"Background program {p0.Name}: {N(p0.AvgCpuPercent, 1)}% CPU on average (max {N(p0.MaxCpuPercent)}%)" +
                (p0.AvgGpuPercent is { } g ? $", GPU {N(g, 1)}%" : "") + $", I/O {N(p0.AvgIoMBps, 1)} MB/s; became active during {p0.Hitches} hitch(es). Close it or pause its work while playing.",
                LocText.Of("Фоновая программа {0}: в среднем {1}% CPU (максимум {2}%), диск {3} МБ/с; активизировалась во время рывков: {4}. Закройте её или отложите её работу на время игры.",
                    p0.Name, N(p0.AvgCpuPercent, 1), N(p0.MaxCpuPercent), N(p0.AvgIoMBps, 1), p0.Hitches));
        }

        if (s.GameProcess is { PrivateGrowthMbPerHour: >= 1024, PrivateGrowthR2: >= 0.7 } gp
            && s.DurationSeconds >= 20 * 60 && gp.PrivateMbEnd - gp.PrivateMbStart >= 1024)
        {
            add("warning", "memory-growth",
                $"The game's memory kept growing: {N(gp.PrivateMbStart / 1024, 1)} → {N(gp.PrivateMbEnd / 1024, 1)} GB, about {N(gp.PrivateGrowthMbPerHour / 1024, 1)} GB per hour (steady, R² {N(gp.PrivateGrowthR2, 2)}). Looks like a memory leak: stutters and crashes get likelier the longer you play; restarting the game helps, a game update may fix it.",
                LocText.Of("Память игры всё время росла: {0} → {1} ГБ, около {2} ГБ в час. Похоже на утечку памяти: чем дольше игра, тем вероятнее статтеры и вылет; помогает перезапуск игры, исправить может обновление игры.",
                    N(gp.PrivateMbStart / 1024, 1), N(gp.PrivateMbEnd / 1024, 1), N(gp.PrivateGrowthMbPerHour / 1024, 1)));
        }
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
