using System.Globalization;
using FiftyCal.Core.Live;

namespace FiftyCal.Core.Alerts;

public enum AlertLevel { None, Warning, Critical }

/// <summary>
/// Одно предупреждение. Rule: стабильный ключ правила ("cpu-temp", "gpu-throttle", "whea-corrected", "disk-temp:Samsung 990"...).
/// Title короткий (заголовок уведомления), Message с числами, Advice: что сделать.
/// </summary>
public sealed record AlertNotice(string Rule, AlertLevel Level, DateTimeOffset Time, string Title, string Message, string? Advice = null);

/// <summary>
/// Предупреждения до сбоя: смотрит на поток <see cref="LiveSnapshot"/> и решает, когда сказать пользователю.
/// Без спама:
///  - показатель должен продержаться за порогом <see cref="AlertSettings.HoldSeconds"/> (короткие пики не в счёт);
///  - назад в норму только с запасом (гистерезис 3 °C / 2 %), чтобы значение «на пороге» не мигало;
///  - то же предупреждение того же уровня не повторяется чаще <see cref="AlertSettings.CooldownMinutes"/>,
///    а рост «внимание → критично» сообщается сразу.
/// Время берётся из снимков, так что движок детерминирован и проверяется тестами без Windows.
/// Один и тот же класс работает в оверлее (уведомления), Bullet Monitor (события, плашка) и агенте (лог alerts).
/// </summary>
public sealed class AlertEngine
{
    private const float TempHysteresis = 3f;
    private const float PercentHysteresis = 2f;
    /// <summary>Пик частоты под нагрузкой берём за это окно.</summary>
    private static readonly TimeSpan PeakWindow = TimeSpan.FromMinutes(5);
    /// <summary>Системные события старше этого не показываем (агент держит ~15 мин).</summary>
    public static readonly TimeSpan EventMaxAge = TimeSpan.FromMinutes(15);

    private readonly Dictionary<string, RuleState> _rules = [];
    private readonly Dictionary<string, (AlertLevel Level, DateTimeOffset Time)> _lastNotice = [];
    private readonly Queue<(DateTimeOffset T, float Mhz)> _cpuClocks = new();
    private readonly Queue<(DateTimeOffset T, float Mhz)> _gpuClocks = new();
    private readonly HashSet<(DateTimeOffset, string, string?)> _seenEvents = [];
    private readonly List<AlertNotice> _active = [];
    private DateTimeOffset _eventWatermark = DateTimeOffset.MinValue;

    public AlertEngine(AlertSettings? settings = null) => Settings = settings ?? new AlertSettings();

    /// <summary>Можно менять на лету (файл настроек перечитан).</summary>
    public AlertSettings Settings { get; set; }

    /// <summary>Что сейчас за порогом (после выдержки), самое серьёзное первым. Для плашки в окне и строки в оверлее.</summary>
    public IReadOnlyList<AlertNotice> Active => _active;

    /// <summary>Самое серьёзное из активных; null, если всё в норме.</summary>
    public AlertNotice? Worst => _active.Count > 0 ? _active[0] : null;

    /// <summary>Обработать снимок. Возвращает предупреждения, о которых надо сообщить прямо сейчас (обычно пусто).</summary>
    public IReadOnlyList<AlertNotice> Feed(LiveSnapshot s)
    {
        var now = s.T;
        var st = Settings;
        var notices = new List<AlertNotice>();
        _active.Clear();
        if (!st.Enabled) return notices;

        // ---- Температуры ----
        Threshold("cpu-temp", s.CpuTemp, st.CpuTempWarn, st.CpuTempCrit, TempHysteresis, false, now, notices,
            v => ("CPU перегревается", $"Температура процессора {F0(v)} °C (порог {F0(st.CpuTempWarn)} °C).",
                "Поставьте ноутбук на ровную твёрдую поверхность или подставку, включите усиленный режим вентиляторов в фирменной утилите, ограничьте FPS. Если так всегда, нужна чистка и замена термопасты."));
        Threshold("gpu-temp", s.GpuTemp, st.GpuTempWarn, st.GpuTempCrit, TempHysteresis, false, now, notices,
            v => ("Видеокарта перегревается", $"Температура GPU {F0(v)} °C (порог {F0(st.GpuTempWarn)} °C).",
                "Ограничьте FPS или включите V-Sync, проверьте, что решётки охлаждения не закрыты. При долгом перегреве видеокарта сбрасывает частоты, а драйвер может отвалиться (TDR)."));
        Threshold("gpu-hotspot", s.GpuHotSpot, st.GpuHotSpotWarn, st.GpuHotSpotCrit, TempHysteresis, false, now, notices,
            v => ("Горячая точка GPU", $"Hot spot видеокарты {F0(v)} °C (порог {F0(st.GpuHotSpotWarn)} °C).",
                "Большая разница между GPU и hot spot часто значит высохшую термопасту или плохой прижим радиатора."));

        // ---- Память ----
        float? ramPct = s.RamUsedGb is { } ru && s.RamTotalGb is > 0 ? ru / s.RamTotalGb * 100 : null;
        Threshold("ram", ramPct, st.RamWarn, st.RamCrit, PercentHysteresis, false, now, notices,
            v => ("Заканчивается оперативная память", $"Занято {F0(v)}% RAM ({F1(s.RamUsedGb ?? 0)} из {F0(s.RamTotalGb ?? 0)} ГБ).",
                "Закройте браузер и лишние программы. Когда память кончается, игра может вылететь, а Windows начинает тормозить из-за файла подкачки."));
        float? vramPct = s.VramUsedMb is { } vu && s.VramTotalMb is > 0 ? vu / s.VramTotalMb * 100 : null;
        Threshold("vram", vramPct, st.VramWarn, st.VramCrit, PercentHysteresis, false, now, notices,
            v => ("Заканчивается видеопамять", $"Занято {F0(v)}% VRAM ({F1((s.VramUsedMb ?? 0) / 1024f)} из {F0((s.VramTotalMb ?? 0) / 1024f)} ГБ).",
                "Снизьте качество текстур, разрешение или выключите трассировку лучей. При переполнении VRAM бывают фризы, вылеты и сбросы драйвера."));

        // ---- Батарея (только от батареи) ----
        float? battery = s.BatteryChargeW is null ? s.BatteryPercent : null;
        Threshold("battery", battery, st.BatteryWarn, st.BatteryCrit, PercentHysteresis, true, now, notices,
            v => ("Батарея садится", $"Заряд {F0(v)}%, ноутбук работает от батареи.",
                "Подключите зарядку: при разряде ноутбук может уснуть или выключиться посреди игры, а без сети он и так режет мощность."));

        // ---- Диски ----
        var disksSeen = new HashSet<string>();
        foreach (var d in s.Disks ?? [])
        {
            if (!disksSeen.Add(d.Name)) continue;
            var name = d.Name;
            Threshold("disk-temp:" + name, d.TempC, st.DiskTempWarn, st.DiskTempCrit, TempHysteresis, false, now, notices,
                v => ("Диск перегревается", $"{name}: {F0(v)} °C (порог {F0(st.DiskTempWarn)} °C).",
                    "Горячий NVMe сбрасывает скорость (подгрузки, фризы), а при перегреве может отвалиться. Помогает радиатор на SSD или обдув."));
            Threshold("disk-full:" + name, d.UsedPercent, st.DiskFullWarn, 101, PercentHysteresis, false, now, notices,
                v => ("Диск почти заполнен", $"{name}: занято {F0(v)}%.",
                    "Освободите место: без него Windows не может расширить файл подкачки, и игры вылетают с ошибками памяти."), hold: TimeSpan.Zero);
            Threshold("ssd-life:" + name, d.LifePercent, st.SsdLifeWarn, -1, PercentHysteresis, true, now, notices,
                v => ("SSD изнашивается", $"{name}: остаток ресурса {F0(v)}%.",
                    "Сделайте резервную копию важного и запланируйте замену диска."), hold: TimeSpan.Zero);
        }
        ForgetMissing("disk-temp:", disksSeen);
        ForgetMissing("disk-full:", disksSeen);
        ForgetMissing("ssd-life:", disksSeen);

        // ---- Троттлинг ----
        var cpuThrottle = IsThrottling(_cpuClocks, now, s.CpuClockMhz, s.CpuLoad, 50,
            s.CpuTemp is { } ct && ct >= st.CpuTempWarn - 5, out var cpuPeak) && st.Throttling;
        Condition("cpu-throttle", s.CpuClockMhz is null ? null : cpuThrottle, now, notices,
            () => ("CPU сбрасывает частоту", $"Частота {Ghz(s.CpuClockMhz)} вместо {Ghz(cpuPeak)} при {F0(s.CpuTemp ?? 0)} °C и загрузке {F0(s.CpuLoad ?? 0)}%. Похоже на троттлинг от перегрева.",
                "Процессор упёрся в температурный предел и замедляется: отсюда просадки FPS. Нужны охлаждение и, возможно, ограничение мощности или FPS."));
        var gpuHot = (s.GpuTemp is { } gt && gt >= st.GpuTempWarn) || (s.GpuHotSpot is { } gh && gh >= st.GpuHotSpotWarn);
        var gpuThrottle = IsThrottling(_gpuClocks, now, s.GpuClockMhz, s.GpuLoad, 70, gpuHot, out var gpuPeak) && st.Throttling;
        Condition("gpu-throttle", s.GpuClockMhz is null ? null : gpuThrottle, now, notices,
            () => ("Видеокарта сбрасывает частоту", $"Частота GPU {F0(s.GpuClockMhz ?? 0)} МГц вместо {F0(gpuPeak)} МГц при {F0(s.GpuTemp ?? 0)} °C. Похоже на троттлинг от перегрева.",
                "Видеокарта упёрлась в температурный предел. Ограничьте FPS, улучшите обдув, проверьте режим питания ноутбука."));

        // ---- Системные события ----
        if (s.Events is { Count: > 0 } events) FeedEvents(events, now, notices);

        _active.Sort((a, b) => b.Level.CompareTo(a.Level));
        return notices;
    }

    // ------------------------------------------------------------------

    private sealed class RuleState
    {
        public DateTimeOffset? WarnSince, CritSince;
        public AlertLevel Level;
    }

    /// <summary>
    /// Пороговое правило. below = порог снизу (батарея, ресурс SSD). crit вне диапазона (101 / -1) = только «внимание».
    /// </summary>
    private void Threshold(string rule, float? value, double warn, double crit, float hyst, bool below, DateTimeOffset now,
        List<AlertNotice> notices, Func<float, (string Title, string Message, string Advice)> text, TimeSpan? hold = null)
    {
        var state = State(rule);
        if (value is not { } v || !float.IsFinite(v))
        {
            Reset(state);
            return;
        }

        bool Beyond(double thr, DateTimeOffset? since) =>
            below ? v <= thr || (since is not null && v < thr + hyst) : v >= thr || (since is not null && v > thr - hyst);

        state.WarnSince = Beyond(warn, state.WarnSince) ? state.WarnSince ?? now : null;
        state.CritSince = Beyond(crit, state.CritSince) ? state.CritSince ?? now : null;

        var h = hold ?? Settings.Hold;
        var level = state.CritSince is { } cs && now - cs >= h ? AlertLevel.Critical
            : state.WarnSince is { } ws && now - ws >= h ? AlertLevel.Warning
            : AlertLevel.None;
        // Уже критично и значение между порогами: остаёмся хотя бы на «внимание» без новой выдержки.
        if (level == AlertLevel.None && state.Level != AlertLevel.None && state.WarnSince is not null) level = AlertLevel.Warning;

        Transition(rule, state, level, now, notices, () => text(v));
    }

    /// <summary>Правило «да/нет» (троттлинг). null = нет данных.</summary>
    private void Condition(string rule, bool? on, DateTimeOffset now, List<AlertNotice> notices, Func<(string, string, string)> text)
    {
        var state = State(rule);
        if (on is null) { Reset(state); return; }
        state.WarnSince = on.Value ? state.WarnSince ?? now : null;
        var level = state.WarnSince is { } ws && now - ws >= Settings.Hold ? AlertLevel.Warning : AlertLevel.None;
        Transition(rule, state, level, now, notices, text);
    }

    private void Transition(string rule, RuleState state, AlertLevel level, DateTimeOffset now, List<AlertNotice> notices,
        Func<(string Title, string Message, string Advice)> text)
    {
        var previous = state.Level;
        state.Level = level;
        if (level == AlertLevel.None) return;

        var (title, message, advice) = text();
        var notice = new AlertNotice(rule, level, now, title, message, advice);
        _active.Add(notice);
        if (level > previous && ShouldNotify(rule, level, now)) notices.Add(notice);
    }

    private bool ShouldNotify(string rule, AlertLevel level, DateTimeOffset now)
    {
        if (_lastNotice.TryGetValue(rule, out var last) && last.Level >= level && now - last.Time < Settings.Cooldown)
            return false;
        _lastNotice[rule] = (level, now);
        return true;
    }

    private RuleState State(string rule)
    {
        if (!_rules.TryGetValue(rule, out var s)) _rules[rule] = s = new RuleState();
        return s;
    }

    private static void Reset(RuleState s)
    {
        s.WarnSince = s.CritSince = null;
        s.Level = AlertLevel.None;
    }

    private void ForgetMissing(string prefix, HashSet<string> present)
    {
        foreach (var (key, state) in _rules)
            if (key.StartsWith(prefix, StringComparison.Ordinal) && !present.Contains(key[prefix.Length..]))
                Reset(state);
    }

    /// <summary>
    /// Троттлинг = под нагрузкой и на горячем чипе частота заметно ниже недавнего пика под нагрузкой.
    /// Пик помним за 5 минут. Без нагрузки частота падает сама (энергосбережение), это не троттлинг.
    /// </summary>
    private bool IsThrottling(Queue<(DateTimeOffset T, float Mhz)> clocks, DateTimeOffset now, float? clock, float? load, float minLoad, bool hot, out float peak)
    {
        while (clocks.Count > 0 && now - clocks.Peek().T > PeakWindow) clocks.Dequeue();
        peak = 0;
        foreach (var c in clocks) peak = Math.Max(peak, c.Mhz);
        if (clock is not { } mhz || mhz <= 0 || load is not { } l || l < minLoad) return false;

        var throttled = hot && peak > 0 && mhz <= peak * (1 - Settings.ThrottleDropPercent / 100.0);
        // В пик кладём только «здоровые» частоты, иначе долгий троттлинг сам себя спишет в норму.
        if (!throttled) clocks.Enqueue((now, mhz));
        return throttled;
    }

    private void FeedEvents(IReadOnlyList<SystemEventSnapshot> events, DateTimeOffset now, List<AlertNotice> notices)
    {
        var st = Settings;
        var fresh = new Dictionary<string, List<SystemEventSnapshot>>();
        var newest = _eventWatermark;
        foreach (var e in events)
        {
            if (e.Time < _eventWatermark || now - e.Time > EventMaxAge) continue;
            if (!_seenEvents.Add((e.Time, e.Kind, e.Source))) continue;
            if (e.Time > newest) newest = e.Time;
            var rule = e.Kind switch
            {
                "WheaFatal" when st.Whea => "whea-fatal",
                "WheaCorrected" when st.Whea => "whea-corrected",
                "GpuTdr" when st.GpuDriver => "gpu-tdr",
                "GpuDriverError" when st.GpuDriver => "gpu-driver",
                "StorageError" when st.StorageErrors => "storage",
                "LowMemory" when st.LowMemory => "low-memory",
                _ => null,
            };
            if (rule is null) continue;
            if (!fresh.TryGetValue(rule, out var list)) fresh[rule] = list = [];
            list.Add(e);
        }
        _eventWatermark = newest;
        // Множество не растёт бесконечно: всё старше окна уже отсечено водяным знаком.
        _seenEvents.RemoveWhere(x => now - x.Item1 > EventMaxAge);

        foreach (var (rule, list) in fresh)
        {
            var last = list.MaxBy(e => e.Time)!;
            var n = list.Count;
            var detail = string.IsNullOrWhiteSpace(last.Text) ? "" : " " + Trim(last.Text!, 160);
            var (level, title, message, advice) = rule switch
            {
                "whea-fatal" => (AlertLevel.Critical, "Аппаратная ошибка (WHEA)",
                    $"Процессор, память или PCIe сообщили о неисправимой ошибке.{detail}",
                    "Это прямой предвестник синего экрана. Уберите разгон и андервольт (CPU, RAM, GPU), проверьте температуры, запустите тест памяти."),
                "whea-corrected" => (AlertLevel.Warning, "Исправленная аппаратная ошибка (WHEA)",
                    $"{Count(n)} от процессора, памяти или PCIe, Windows её исправила.{detail}",
                    "Единичная не страшна, но повторяющиеся значат, что железо на грани стабильности: проверьте разгон, андервольт, профиль XMP/EXPO и температуры."),
                "gpu-tdr" => (AlertLevel.Critical, "Драйвер видеокарты перезапустился",
                    $"Видеодрайвер перестал отвечать и был восстановлен (TDR).{detail}",
                    "Частые TDR ведут к вылетам и синим экранам. Уберите разгон GPU, обновите или переустановите драйвер начисто, проверьте температуры и VRAM."),
                "gpu-driver" => (AlertLevel.Warning, "Ошибка драйвера видеокарты",
                    $"Драйвер GPU записал ошибку в журнал Windows.{detail}",
                    "Если повторяется, переустановите драйвер начисто (DDU) и уберите разгон видеокарты."),
                "storage" => (AlertLevel.Warning, "Ошибка диска",
                    $"Windows записала ошибку диска или контроллера.{detail}",
                    "Сделайте резервную копию, проверьте SMART диска и кабель/разъём. Ошибки диска приводят к зависаниям и BSOD."),
                _ => (AlertLevel.Critical, "Windows не хватает памяти",
                    $"Система сообщила о нехватке виртуальной памяти.{detail}",
                    "Закройте лишние программы, проверьте, что файл подкачки включён и на диске есть место."),
            };
            var notice = new AlertNotice(rule, level, last.Time, title, message, advice);
            if (ShouldNotify(rule, level, now)) notices.Add(notice);
        }
    }

    private static string Count(int n) => n == 1 ? "Одна ошибка" : $"{n} ошибок";
    private static string Trim(string s, int max)
    {
        var line = s.Split('\n', 2)[0].Trim();
        return line.Length <= max ? line : line[..(max - 1)] + "…";
    }

    // Не CultureInfo("ru-RU"): у оверлея InvariantGlobalization, там такая культура бросает исключение.
    private static readonly NumberFormatInfo Ru = new() { NumberDecimalSeparator = ",", NegativeSign = "−" };
    private static string F0(float v) => MathF.Round(v).ToString("0", Ru);
    private static string F0(double v) => Math.Round(v).ToString("0", Ru);
    private static string F1(float v) => v.ToString("0.0", Ru);
    private static string Ghz(float? mhz) => mhz is { } m ? (m / 1000f).ToString("0.0", Ru) + " ГГц" : "—";
}
