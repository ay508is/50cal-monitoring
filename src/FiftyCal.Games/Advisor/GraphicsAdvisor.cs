using System.Globalization;
using FiftyCal.Core.Games;
using FiftyCal.Games.Driver;
using FiftyCal.Sessions;
using C = FiftyCal.Games.Driver.DriverSettingCatalog;

namespace FiftyCal.Games.Advisor;

/// <summary>Where the advice is applied: the game's own menu, the NVIDIA driver profile (one click), or nothing to change.</summary>
public enum AdviceArea { Game, Driver, Info }

/// <summary>
/// One piece of advice. For <see cref="AdviceArea.Game"/>: <see cref="Setting"/> (English name as in the config reader),
/// current and suggested value if the config is known. For <see cref="AdviceArea.Driver"/>: setting id and value to apply.
/// </summary>
public sealed record Advice
{
    public AdviceArea Area { get; init; }
    public Loc Title { get; init; }
    public Loc Why { get; init; }
    public string? Setting { get; init; }
    public string? Current { get; init; }
    public string? Suggested { get; init; }
    public uint? DriverSettingId { get; init; }
    public uint? DriverValue { get; init; }
}

/// <summary>What the logs say: the measured numbers and what limits the frame rate.</summary>
public sealed record AdvisorVerdict
{
    public required GameGoal Goal { get; init; }
    /// <summary>Sessions used (newest first): the latest and the earlier ones played with the same settings.</summary>
    public List<string> SessionIds { get; init; } = [];
    public double Minutes { get; init; }
    public double AvgFps { get; init; }
    public double Low1Fps { get; init; }
    public double StuttersPerMinute { get; init; }
    public double? GpuLoad { get; init; }
    public double? GpuBusyShare { get; init; }
    public double? VramShare { get; init; }
    public bool Capped { get; init; }
    public bool GpuBound { get; init; }
    public bool CpuBound { get; init; }
    public bool Unstable { get; init; }
    public bool VramFull { get; init; }
    public bool Hot { get; init; }
    public bool OnBattery { get; init; }
    public bool BelowTarget { get; init; }
    public bool Headroom { get; init; }
    public Loc Summary { get; init; }
    public List<Advice> Advice { get; init; } = [];
}

/// <summary>
/// Advice from the game's own session logs, not from a hardware table: which setting to lower (or raise) for this game
/// on this PC. Competitive: the most and the most even frames, image quality second. Story: a steady frame rate at the
/// goal with the best picture that allows. Rules are heuristics with thresholds in one place, so they can be tuned.
/// </summary>
public static class GraphicsAdvisor
{
    public const double GpuBoundLoad = 90;      // average GPU load, %
    public const double CpuBoundLoad = 75;      // GPU waits for the CPU below this
    public const double UnstableLowRatio = 0.65; // 1% low / average
    public const double UnstableStutters = 10;  // per minute
    public const double VramFullShare = 0.95;
    public const double HotShare = 0.10;        // share of the session at the hot limit
    public const double MinMinutes = 3;

    private static readonly uint[] FpsSteps = [30, 40, 45, 50, 60, 72, 75, 90, 100, 117, 120, 138, 141, 144, 160, 165, 170, 180, 200, 237, 240];

    public static AdvisorVerdict? Analyze(IReadOnlyList<GameSession> sessions, GameGoal goal, DriverProfileState? driver = null)
    {
        var finished = sessions.Where(s => !s.IsInProgress && s.Frames.AvgFps is > 0).OrderByDescending(s => s.Start).ToList();
        if (finished.Count == 0) return null;
        var latest = finished[0];
        // Only runs with the same settings as the latest one: older runs describe settings that are gone.
        var runs = finished.Take(5).Where(s => s == latest || SessionAnalyzer.GraphicsChanges(s.Graphics, latest.Graphics).Count == 0).Take(3).ToList();
        var minutes = runs.Sum(s => s.DurationSeconds) / 60;

        double W(Func<GameSession, double?> f)
        {
            double sum = 0, w = 0;
            foreach (var s in runs)
                if (f(s) is { } v && double.IsFinite(v)) { sum += v * s.DurationSeconds; w += s.DurationSeconds; }
            return w > 0 ? sum / w : double.NaN;
        }
        var avg = W(s => s.Frames.AvgFps);
        var low = W(s => s.Frames.Low1Fps);
        var stutters = W(s => s.Frames.StuttersPerMinute);
        var gpu = W(s => s.Hardware.GpuLoad?.Avg);
        List<TimelinePoint> points = runs.SelectMany(s => s.Timeline).Where(p => p.GpuLoad is not null).ToList();
        double? busy = points.Count > 0 ? points.Count(p => p.GpuLoad >= 95) / (double)points.Count : null;
        var vram = W(s => s.Hardware.VramUsedMb?.Max is { } m && s.Hardware.VramTotalMb is > 0 ? m / s.Hardware.VramTotalMb : null);
        var hot = runs.Any(s => s.DurationSeconds > 0 && (s.Hardware.CpuHotSeconds + s.Hardware.GpuHotSeconds) / s.DurationSeconds >= HotShare);
        var battery = W(s => s.Hardware.OnBatteryShare) >= 0.5;
        var maxFps = runs.Max(s => s.Frames.MaxFps1s ?? 0);
        var driverCap = driver?.Settings.FirstOrDefault(s => s.Id == C.FrameRateLimit)?.Value ?? 0;
        // A frame cap (game, V-Sync or driver) holds FPS flat with the GPU not fully loaded: that is a choice, not a limit.
        var capped = (driverCap > 0 && avg >= driverCap * 0.93) || (maxFps > 0 && maxFps <= avg * 1.06 && gpu < GpuBoundLoad);

        // Per-frame CPU/GPU busy times (PresentMon) beat average load when the runs have them.
        var gpuShare = W(s => s.FramePacing?.GpuLimitedShare);
        var cpuShare = W(s => s.FramePacing?.CpuLimitedShare);
        bool gpuBound, cpuBound;
        if (!double.IsNaN(gpuShare) && !double.IsNaN(cpuShare))
        {
            gpuBound = gpuShare >= 0.6;
            cpuBound = !gpuBound && cpuShare >= 0.6;
        }
        else
        {
            gpuBound = gpu >= GpuBoundLoad || busy >= 0.6;
            cpuBound = !gpuBound && !capped && gpu < CpuBoundLoad;
        }
        var unstable = low / avg < UnstableLowRatio || stutters > UnstableStutters;
        var vramFull = vram >= VramFullShare;
        var target = goal.TargetFps;
        var below = avg < target * 0.97 || (goal.Style == PlayStyle.Story && low < target * 0.8);
        var headroom = goal.Style == PlayStyle.Story && !unstable && !vramFull && !hot && low >= target && avg >= target * 1.35 && gpu < 80;

        var v = new AdvisorVerdict
        {
            Goal = goal, SessionIds = runs.Select(s => s.Id).ToList(), Minutes = Math.Round(minutes), AvgFps = Math.Round(avg), Low1Fps = Math.Round(low),
            StuttersPerMinute = Math.Round(double.IsNaN(stutters) ? 0 : stutters, 1), GpuLoad = double.IsNaN(gpu) ? null : Math.Round(gpu),
            GpuBusyShare = busy, VramShare = double.IsNaN(vram) ? null : vram, Capped = capped, GpuBound = gpuBound, CpuBound = cpuBound,
            Unstable = unstable, VramFull = vramFull, Hot = hot, OnBattery = battery, BelowTarget = below, Headroom = headroom,
        };
        return v with { Summary = Summarize(v), Advice = Rules(v, latest.Graphics, driver, minutes) };
    }

    private static Loc Summarize(AdvisorVerdict v)
    {
        var limit = v.Capped ? Loc.Of("FPS упирается в ограничение кадров (лимит или V-Sync), а не в железо.")
            : v.GpuBound ? Loc.Of("Упор в видеокарту: она загружена в среднем на {0}%.", v.GpuLoad)
            : v.CpuBound ? Loc.Of("Упор в процессор: видеокарта ждёт его и загружена только на {0}%.", v.GpuLoad)
            : Loc.Of("Явного упора нет: видеокарта загружена на {0}%.", v.GpuLoad?.ToString(CultureInfo.InvariantCulture) ?? "?");
        var goal = v.Goal.Style == PlayStyle.Competitive
            ? Loc.Of("Цель (соревновательная): {0} FPS и ровный 1% low.", v.Goal.TargetFps)
            : Loc.Of("Цель (сюжетная): стабильные {0} FPS и лучшая картинка.", v.Goal.TargetFps);
        var facts = Loc.Of("По {0} мин игры ({1} сесс.): в среднем {2} FPS, 1% low {3}, статтеров {4} в минуту.",
            v.Minutes, v.SessionIds.Count, v.AvgFps, v.Low1Fps, v.StuttersPerMinute);
        return new Loc($"{facts.Ru} {limit.Ru} {goal.Ru}", $"{facts.Uk} {limit.Uk} {goal.Uk}", $"{facts.En} {limit.En} {goal.En}");
    }

    private static List<Advice> Rules(AdvisorVerdict v, GameGraphics? g, DriverProfileState? driver, double minutes)
    {
        var list = new List<Advice>();
        var competitive = v.Goal.Style == PlayStyle.Competitive;
        if (minutes < MinMinutes)
            list.Add(Info(Loc.Of("Мало данных"), Loc.Of("Сыграно меньше {0} минут с текущими настройками: советы приблизительные.", MinMinutes)));

        if (v.VramFull)
            list.Add(GameStep(g, "Textures", -1, Loc.Of("Видеопамять заполнена на {0:0}%: игра подгружает текстуры из оперативной памяти, отсюда рывки.", (v.VramShare ?? 1) * 100)));

        if (v.Capped && !v.Unstable && !v.BelowTarget)
            list.Add(Info(Loc.Of("FPS ограничен"), Loc.Of("Кадры держатся у предела ({0} FPS) и видеокарта не загружена полностью: всё работает как задумано.", v.AvgFps)));

        if (competitive)
        {
            if (v.GpuBound)
            {
                var why = Loc.Of("Видеокарта загружена на {0}%: каждый снятый с неё эффект даёт кадры. В соревновательной игре они важнее картинки.", v.GpuLoad);
                list.Add(Driver(C.DlssSrMode, 0, Loc.Of("Если в игре есть DLSS, режим «Производительность» даёт больше всего кадров."), driver));
                foreach (var s in new[] { "Shadows", "Effects", "Post-processing", "Global illumination", "Reflections", "Foliage" })
                    list.Add(GameTo(g, s, 0, why));
                list.Add(Info(Loc.Of("Дальность прорисовки и текстуры оставьте"), Loc.Of("Они почти не нагружают видеокарту, если хватает видеопамяти, и помогают видеть противников.")));
            }
            if (v.CpuBound)
            {
                var why = Loc.Of("Видеокарта загружена только на {0}%: кадры ограничивает процессор. Снижайте то, что считает CPU.", v.GpuLoad);
                list.Add(GameStep(g, "View distance", -1, why));
                list.Add(GameStep(g, "Effects", -1, why));
                list.Add(GameStep(g, "Foliage", -1, why));
                list.Add(Info(Loc.Of("Включите NVIDIA Reflex в игре"), Loc.Of("При упоре в процессор Reflex убирает очередь кадров и снижает задержку.")));
            }
            if (v.Unstable || v.CpuBound)
                list.Add(Driver(C.PreRenderLimit, 1, Loc.Of("1% low {0} при среднем {1}: один кадр в очереди сглаживает задержку ввода.", v.Low1Fps, v.AvgFps), driver));
            if (v.Unstable)
                list.Add(Driver(C.PowerMode, 1, Loc.Of("Частоты видеокарты не будут проседать между сценами: меньше провалов кадров."), driver));
            if (Bool(g, "V-Sync") == true)
                list.Add(GameTo(g, "V-Sync", null, Loc.Of("V-Sync добавляет задержку ввода; в соревновательной игре его выключают (с G-SYNC — лимит FPS чуть ниже частоты монитора)."), "False"));
        }
        else
        {
            if (v.BelowTarget && v.GpuBound)
            {
                var why = Loc.Of("Видеокарта загружена на {0}%, а средний FPS {1} при цели {2}. Эти настройки дают много кадров при малой потере картинки.", v.GpuLoad, v.AvgFps, v.Goal.TargetFps);
                list.Add(Driver(C.DlssSrMode, 2, Loc.Of("Если в игре есть DLSS, режим «Качество» почти не отличается от родного разрешения."), driver));
                list.Add(GameStep(g, "Shadows", -1, why));
                list.Add(GameStep(g, "Global illumination", -1, why));
                list.Add(GameStep(g, "Reflections", -1, why));
                list.Add(Info(Loc.Of("Текстуры не трогайте"), Loc.Of("Пока хватает видеопамяти, текстуры почти не влияют на FPS, а на картинку — сильно.")));
            }
            if (v.BelowTarget && v.CpuBound)
            {
                var why = Loc.Of("Видеокарта загружена только на {0}%: FPS ограничивает процессор, графику можно не снижать.", v.GpuLoad);
                list.Add(GameStep(g, "View distance", -1, why));
                list.Add(GameStep(g, "Foliage", -1, why));
            }
            if (v.Unstable && v.AvgFps >= v.Goal.TargetFps * 0.9)
            {
                var cap = CapFor(v);
                list.Add(Driver(C.FrameRateLimit, cap, Loc.Of("1% low {0} при среднем {1}: лимит {2} FPS убирает перепады, и игра ощущается ровнее.", v.Low1Fps, v.AvgFps, cap), driver));
            }
            if (v.Headroom)
            {
                var why = Loc.Of("1% low {0} выше цели {1}, видеокарта загружена на {2}%: есть запас, картинку можно улучшить.", v.Low1Fps, v.Goal.TargetFps, v.GpuLoad);
                list.Add(GameStep(g, "Shadows", +1, why));
                list.Add(GameStep(g, "Anti-aliasing", +1, why));
                list.Add(Driver(C.DlssSrMode, 4, Loc.Of("Если в игре есть DLSS, DLAA сглаживает лучше всего, запас FPS это позволяет."), driver));
            }
        }

        if (v.Hot)
        {
            var cap = competitive ? StepAtMost(v.AvgFps * 0.95) : CapFor(v);
            list.Add(Driver(C.FrameRateLimit, cap, Loc.Of("Процессор или видеокарта подолгу у предела температуры и сбрасывают частоты. Лимит {0} FPS снизит нагрев и уберёт провалы.", cap), driver));
        }
        if (v.OnBattery)
            list.Add(Info(Loc.Of("Игра шла от батареи"), Loc.Of("От батареи ноутбук урезает мощность: для честных цифр играйте от сети.")));

        list.RemoveAll(a => a is null);
        if (list.All(a => a.Area == AdviceArea.Info) && !v.BelowTarget && !v.Unstable)
            list.Add(Info(Loc.Of("Менять ничего не нужно"), Loc.Of("Игра держит цель: {0} FPS в среднем, 1% low {1}.", v.AvgFps, v.Low1Fps)));

        // Already applied driver values and unknown/edge game settings are dropped; duplicates keep the first reason.
        return list.GroupBy(a => (a.Area, a.Setting, a.DriverSettingId, a.Area == AdviceArea.Info ? a.Title.Ru : null)).Select(x => x.First())
            .Where(a => !(a.Area == AdviceArea.Driver && driver?.Settings.FirstOrDefault(s => s.Id == a.DriverSettingId)?.Value == a.DriverValue))
            .ToList();
    }

    /// <summary>Story cap: the largest common step the game holds most of the time (≈ 1% low), but not below the goal.</summary>
    private static uint CapFor(AdvisorVerdict v)
    {
        var holdable = Math.Max(v.Goal.TargetFps, Math.Min(v.AvgFps * 0.9, v.Low1Fps * 1.25));
        return StepAtMost(holdable);
    }

    private static uint StepAtMost(double fps) => FpsSteps.LastOrDefault(s => s <= fps) is var s && s > 0 ? s : FpsSteps[0];

    // ---------------- advice builders ----------------

    private static Advice Info(Loc title, Loc why) => new() { Area = AdviceArea.Info, Title = title, Why = why };

    private static Advice Driver(uint id, uint value, Loc why, DriverProfileState? driver)
    {
        var def = C.Find(id)!;
        var option = def.Option(value);
        var label = option is null ? new Loc($"{value} FPS", $"{value} FPS", $"{value} FPS") : Loc.Of(option.Ru);
        var current = driver?.Settings.FirstOrDefault(s => s.Id == id) is { } st ? (def.Option(st.Value) is { } o ? Loc.Of(o.Ru).Text : def.EnValue(st.Value)) : null;
        var name = Loc.Of(def.Ru);
        return new Advice
        {
            Area = AdviceArea.Driver, DriverSettingId = id, DriverValue = value, Current = current, Suggested = label.Text,
            Title = new Loc($"{name.Ru}: {label.Ru}", $"{name.Uk}: {label.Uk}", $"{def.En}: {label.En}"), Why = why,
        };
    }

    /// <summary>One level up or down of an Unreal-style 0..4 setting; without a config, a generic "one step lower".</summary>
    private static Advice GameStep(GameGraphics? g, string setting, int delta, Loc why)
    {
        var current = Value(g, setting);
        if (current is not null && Level(current) is { } lvl)
        {
            var to = Math.Clamp(lvl + delta, 0, 4);
            if (to == lvl) return null!;
            return GameTo(g, setting, to, why, raise: delta > 0);
        }
        var name = Loc.Of(SettingNames.RuOf(setting));
        var title = delta < 0 ? Loc.With("{0}: на ступень ниже", name) : Loc.With("{0}: на ступень выше", name);
        return new Advice { Area = AdviceArea.Game, Setting = setting, Title = title, Why = why };
    }

    private static Advice GameTo(GameGraphics? g, string setting, int? level, Loc why, string? raw = null, bool raise = false)
    {
        var current = Value(g, setting);
        var target = raw ?? Settings.GraphicsSettingsReader.LevelName(level!.Value.ToString(CultureInfo.InvariantCulture));
        if (current is not null && (current == target || (level is { } l && Level(current) is { } c && (raise ? c >= l : c <= l)))) return null!;
        var name = Loc.Of(SettingNames.RuOf(setting));
        var title = current is null && level is { } lv
            ? (lv == 0 ? Loc.With("{0}: минимум", name) : Loc.With("{0}: {1}", name, target))
            : Loc.With("{0}: {1}", name, target);
        return new Advice { Area = AdviceArea.Game, Setting = setting, Current = current, Suggested = target, Title = title, Why = why };
    }

    private static string? Value(GameGraphics? g, string setting) => g?.Settings.FirstOrDefault(s => s.Name == setting)?.Value;

    private static bool? Bool(GameGraphics? g, string setting) => Value(g, setting) is { } v ? v.Equals("True", StringComparison.OrdinalIgnoreCase) : null;

    private static int? Level(string value) =>
        int.TryParse(value.Split(' ')[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) && i is >= 0 and <= 4 ? i : null;
}
