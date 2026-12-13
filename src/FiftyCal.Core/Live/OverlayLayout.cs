using System.Globalization;

namespace FiftyCal.Core.Live;

public enum OverlaySeverity { Normal, Dim, Good, Warn, Critical }

public sealed record OverlayCell(string Text, OverlaySeverity Severity = OverlaySeverity.Normal);

public sealed record OverlayRow(string Label, IReadOnlyList<OverlayCell> Cells);

/// <summary>
/// Что и каким цветом показать в оверлее. Отдельно от отрисовки, чтобы проверять тестами без Windows.
/// Пороги: температура CPU/GPU ≥85 °C жёлтая, ≥95 °C красная; хотспот GPU на 10 °C выше; FPS &lt;30 красный, &lt;60 жёлтый.
/// </summary>
public static class OverlayLayout
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static IReadOnlyList<OverlayRow> Build(LiveSnapshot? s, bool connected, bool stale)
    {
        if (!connected)
            return [new("50cal", [new("служба мониторинга не запущена", OverlaySeverity.Warn)])];
        if (s is null || stale)
            return [new("50cal", [new("нет данных от службы", OverlaySeverity.Warn)])];

        var rows = new List<OverlayRow>(6);

        if (s.Fps is { } fps)
        {
            var cells = new List<OverlayCell> { new(F0(fps), FpsSeverity(fps)) };
            if (s.FrameTimeMs is { } ft) cells.Add(new($"{F1(ft)} ms", OverlaySeverity.Dim));
            if (s.Low1Fps is { } low) cells.Add(new($"1% {F0(low)}", FpsSeverity(low)));
            if (s.Stutters is > 0) cells.Add(new($"фризы {s.Stutters}", OverlaySeverity.Warn));
            rows.Add(new("FPS", cells));
        }

        {
            var cells = new List<OverlayCell>();
            if (s.CpuLoad is { } l) cells.Add(new($"{F0(l)}%", LoadSeverity(l)));
            if (s.CpuTemp is { } t) cells.Add(new($"{F0(t)}°C", TempSeverity(t, 0)));
            if (s.CpuPowerW is { } p) cells.Add(new($"{F0(p)} W", OverlaySeverity.Dim));
            if (s.CpuClockMhz is { } c) cells.Add(new(Ghz(c), OverlaySeverity.Dim));
            if (cells.Count > 0) rows.Add(new("CPU", cells));
        }

        {
            var cells = new List<OverlayCell>();
            if (s.GpuLoad is { } l) cells.Add(new($"{F0(l)}%", LoadSeverity(l)));
            if (s.GpuTemp is { } t) cells.Add(new($"{F0(t)}°C", TempSeverity(t, 0)));
            if (s.GpuHotSpot is { } h && TempSeverity(h, 10) > OverlaySeverity.Normal) cells.Add(new($"hot {F0(h)}°C", TempSeverity(h, 10)));
            if (s.GpuPowerW is { } p) cells.Add(new($"{F0(p)} W", OverlaySeverity.Dim));
            if (s.GpuClockMhz is { } c) cells.Add(new(Ghz(c), OverlaySeverity.Dim));
            if (cells.Count > 0) rows.Add(new("GPU", cells));
        }

        if (s.VramUsedMb is { } vu)
            rows.Add(new("VRAM", [UsedOf(vu / 1024f, s.VramTotalMb / 1024f)]));

        if (s.RamUsedGb is { } ru)
            rows.Add(new("RAM", [UsedOf(ru, s.RamTotalGb)]));

        if (s.BatteryPercent is { } b)
        {
            var cells = new List<OverlayCell> { new($"{F0(b)}%", b < 15 ? OverlaySeverity.Critical : b < 30 ? OverlaySeverity.Warn : OverlaySeverity.Normal) };
            if (s.BatteryDischargeW is { } w) cells.Add(new($"−{F0(w)} W", OverlaySeverity.Warn));
            rows.Add(new("BAT", cells));
        }

        return rows;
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
