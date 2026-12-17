using FiftyCal.Core.Localization;
using System.Globalization;

namespace FiftyCal.Core.Live;

public enum OverlaySeverity { Normal, Dim, Good, Warn, Critical }

public sealed record OverlayCell(string Text, OverlaySeverity Severity = OverlaySeverity.Normal);

public sealed record OverlayRow(string Label, IReadOnlyList<OverlayCell> Cells);

/// <summary>
/// Что и каким цветом показать в оверлее. Отдельно от отрисовки, чтобы проверять тестами без Windows.
/// Метрики идут в порядке из настроек; соседние метрики одной группы (CPU, GPU…) собираются в одну строку блока
/// или в один сегмент строки вдоль края.
/// Пороги: температура CPU/GPU ≥85 °C жёлтая, ≥95 °C красная; хотспот на 10 °C выше; FPS &lt;30 красный, &lt;60 жёлтый.
/// </summary>
public static class OverlayLayout
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly Dictionary<string, string> GroupOf =
        OverlayConfig.Catalog.ToDictionary(m => m.Id, m => m.Group, StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<OverlayRow> Build(LiveSnapshot? s, bool connected, bool stale) =>
        Build(s, connected, stale, OverlayConfig.DefaultMetrics);

    public static IReadOnlyList<OverlayRow> Build(LiveSnapshot? s, bool connected, bool stale, IReadOnlyList<string> metrics, DateTime? localNow = null)
    {
        if (!connected)
            return [new("50cal", [new(L.T("служба мониторинга не запущена"), OverlaySeverity.Warn)])];
        if (s is null || stale)
            return [new("50cal", [new(L.T("нет данных от службы"), OverlaySeverity.Warn)])];

        var rows = new List<OverlayRow>(8);
        string? group = null;
        List<OverlayCell>? cells = null;
        foreach (var id in metrics)
        {
            if (!GroupOf.TryGetValue(id, out var g)) continue;
            var cell = Cell(id, s, localNow ?? DateTime.Now);
            if (cell is null) continue;
            if (g != group || cells is null)
            {
                if (cells is { Count: > 0 }) rows.Add(new(group!, cells));
                group = g;
                cells = [];
            }
            cells.Add(cell);
            // Генерация кадров: рядом с родным FPS игры — FPS на экране вместе со сгенерированными кадрами.
            if (id == "fps" && s.FrameGeneration && s.DisplayedFps is { } shown)
                cells.Add(new($"FG {F0(shown)}", OverlaySeverity.Normal));
        }
        if (cells is { Count: > 0 }) rows.Add(new(group!, cells));
        return rows;
    }

    private static OverlayCell? Cell(string id, LiveSnapshot s, DateTime now) => id switch
    {
        "fps" => s.Fps is { } f ? new(F0(f), FpsSeverity(f)) : null,
        "frametime" => s.FrameTimeMs is { } ft ? new($"{F1(ft)} ms", OverlaySeverity.Dim) : null,
        "low1" => s.Low1Fps is { } l ? new($"1% {F0(l)}", FpsSeverity(l)) : null,
        "low01" => s.Low01Fps is { } l ? new($"0.1% {F0(l)}", FpsSeverity(l)) : null,
        "stutters" => s.Stutters is > 0 ? new(L.F("фризы {0}", s.Stutters), OverlaySeverity.Warn) : null,
        "cpu.load" => s.CpuLoad is { } l ? new($"{F0(l)}%", LoadSeverity(l)) : null,
        "cpu.temp" => s.CpuTemp is { } t ? new($"{F0(t)}°C", TempSeverity(t, 0)) : null,
        "cpu.power" => s.CpuPowerW is { } p ? new($"{F0(p)} W", OverlaySeverity.Dim) : null,
        "cpu.clock" => s.CpuClockMhz is { } c ? new(Ghz(c), OverlaySeverity.Dim) : null,
        "gpu.load" => s.GpuLoad is { } l ? new($"{F0(l)}%", LoadSeverity(l)) : null,
        "gpu.temp" => s.GpuTemp is { } t ? new($"{F0(t)}°C", TempSeverity(t, 0)) : null,
        "gpu.hotspot" => s.GpuHotSpot is { } h ? new($"hot {F0(h)}°C", TempSeverity(h, 10)) : null,
        "gpu.power" => s.GpuPowerW is { } p ? new($"{F0(p)} W", OverlaySeverity.Dim) : null,
        "gpu.clock" => s.GpuClockMhz is { } c ? new(Ghz(c), OverlaySeverity.Dim) : null,
        "vram" => s.VramUsedMb is { } vu ? UsedOf(vu / 1024f, s.VramTotalMb / 1024f) : null,
        "ram" => s.RamUsedGb is { } ru ? UsedOf(ru, s.RamTotalGb) : null,
        "battery" => s.BatteryPercent is { } b ? new($"{F0(b)}%", b < 15 ? OverlaySeverity.Critical : b < 30 ? OverlaySeverity.Warn : OverlaySeverity.Normal) : null,
        "battery.power" => s.BatteryDischargeW is { } w ? new($"−{F0(w)} W", OverlaySeverity.Warn) : null,
        "time" => new(now.ToString("HH:mm", Inv), OverlaySeverity.Dim),
        _ => null,
    };

    /// <summary>
    /// Строка предупреждения для оверлея: «⚠ CPU перегревается · 100 °C». В полноэкранной игре всплывающее
    /// уведомление Windows не видно, поэтому оверлей на несколько секунд ставит эту строку первой.
    /// </summary>
    /// <summary>Строка замера: «Замер 23/60 с · 87 FPS», итог «Замер: 87 FPS, 1% low 61 · +8% к прошлому», ошибка.</summary>
    public static OverlayRow BenchmarkRow(Benchmark.BenchmarkStatus st)
    {
        string N(double? v) => v is { } x ? x.ToString("0", System.Globalization.CultureInfo.InvariantCulture) : "—";
        return st.State switch
        {
            Benchmark.BenchmarkProtocol.Running => new("●", [new(L.F("Замер {0}/{1} с", N(st.ElapsedSeconds), N(st.DurationSeconds)), OverlaySeverity.Warn),
                new(st.AvgFps is { } f ? $"{N(f)} FPS" : "…", OverlaySeverity.Normal)]),
            Benchmark.BenchmarkProtocol.Done => new("✓", [new(L.F("Замер: {0} FPS, 1% low {1}", N(st.AvgFps), N(st.Low1Fps)), OverlaySeverity.Good),
                .. st.AvgFpsChangePercent is { } c
                    ? new[] { new OverlayCell(L.F("{0}% к прошлому замеру", (c > 0 ? "+" : "") + c.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)), c < -3 ? OverlaySeverity.Warn : OverlaySeverity.Dim) }
                    : []]),
            _ => new("!", [new(st.ErrorCode switch
            {
                "no-game" => L.T("Замер: игра не запущена"),
                "too-short" => L.T("Замер слишком короткий: нужно хотя бы 10 с"),
                "service-unavailable" => L.T("Замер: служба недоступна"),
                _ => L.T("Замер не сохранён: ") + st.Error,
            }, OverlaySeverity.Warn)]),
        };
    }

    public static OverlayRow AlertRow(Alerts.AlertNotice n)
    {
        var text = n.Title;
        // Первое число с единицей из сообщения, если оно короткое: «100 °C», «97%».
        var m = System.Text.RegularExpressions.Regex.Match(n.Message, @"\d+(?:[.,]\d+)?\s?(?:°C|%|ГГц|МГц|GHz|MHz)");
        if (m.Success) text += " · " + m.Value;
        return new("!", [new(text, n.Level == Alerts.AlertLevel.Critical ? OverlaySeverity.Critical : OverlaySeverity.Warn)]);
    }

    private static OverlayCell UsedOf(float used, float? total)
    {
        if (total is not { } t || t <= 0)
            return new($"{F1(used)} GB");
        var share = used / t;
        return new($"{F1(used)} / {F0(t)} GB", share >= 0.95f ? OverlaySeverity.Critical : share >= 0.85f ? OverlaySeverity.Warn : OverlaySeverity.Normal);
    }

    public static OverlaySeverity FpsSeverity(float fps) =>
        fps < 30 ? OverlaySeverity.Critical : fps < 60 ? OverlaySeverity.Warn : OverlaySeverity.Good;

    public static OverlaySeverity TempSeverity(float celsius, float offset) =>
        celsius >= 95 + offset ? OverlaySeverity.Critical : celsius >= 85 + offset ? OverlaySeverity.Warn : OverlaySeverity.Normal;

    private static OverlaySeverity LoadSeverity(float load) => load >= 98 ? OverlaySeverity.Warn : OverlaySeverity.Normal;

    private static string F0(float v) => MathF.Round(v).ToString("0", Inv);
    private static string F1(float v) => v.ToString("0.0", Inv);
    private static string Ghz(float mhz) => $"{(mhz / 1000f).ToString("0.00", Inv)} GHz";
}
