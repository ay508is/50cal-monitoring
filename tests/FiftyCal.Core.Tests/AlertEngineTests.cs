using FiftyCal.Core.Alerts;
using FiftyCal.Core.Live;

namespace FiftyCal.Core.Tests;

public sealed class AlertEngineTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);

    private static List<AlertNotice> Run(AlertEngine engine, int fromSec, int toSec, Func<int, LiveSnapshot> snap)
    {
        var all = new List<AlertNotice>();
        for (var i = fromSec; i <= toSec; i++) all.AddRange(engine.Feed(snap(i) with { T = T0.AddSeconds(i) }));
        return all;
    }

    [Fact]
    public void Short_spike_is_ignored_long_heat_warns_once()
    {
        var e = new AlertEngine();
        // 5 секунд 100 °C: пик, не предупреждаем.
        Assert.Empty(Run(e, 0, 5, _ => new LiveSnapshot { CpuTemp = 100 }));
        Assert.Empty(Run(e, 6, 20, _ => new LiveSnapshot { CpuTemp = 80 }));

        // Держится 96 °C: одно предупреждение после выдержки 15 с, дальше тишина.
        var n = Run(e, 21, 120, _ => new LiveSnapshot { CpuTemp = 96 });
        var single = Assert.Single(n);
        Assert.Equal("cpu-temp", single.Rule);
        Assert.Equal(AlertLevel.Warning, single.Level);
        Assert.Equal(T0.AddSeconds(36), single.Time);
        Assert.Contains("96", single.Message);
        Assert.Equal(AlertLevel.Warning, e.Worst?.Level);
    }

    [Fact]
    public void Escalation_to_critical_is_reported_immediately_after_hold()
    {
        var e = new AlertEngine();
        Run(e, 0, 30, _ => new LiveSnapshot { CpuTemp = 96 });
        var n = Run(e, 31, 60, _ => new LiveSnapshot { CpuTemp = 100 });
        var crit = Assert.Single(n);
        Assert.Equal(AlertLevel.Critical, crit.Level);
    }

    [Fact]
    public void Hovering_at_threshold_does_not_flap()
    {
        var e = new AlertEngine();
        // 94–96 °C: из-за гистерезиса 3 °C не выходит из «внимание» и не повторяется.
        var n = Run(e, 0, 600, i => new LiveSnapshot { CpuTemp = i % 2 == 0 ? 96 : 94 });
        Assert.Single(n);
    }

    [Fact]
    public void Cooldown_suppresses_repeat_then_allows_after()
    {
        var e = new AlertEngine(new AlertSettings { CooldownMinutes = 10 });
        Assert.Single(Run(e, 0, 30, _ => new LiveSnapshot { GpuTemp = 88 }));
        Run(e, 31, 60, _ => new LiveSnapshot { GpuTemp = 60 });
        Assert.Empty(Run(e, 61, 120, _ => new LiveSnapshot { GpuTemp = 88 })); // через минуту: тишина
        Run(e, 121, 200, _ => new LiveSnapshot { GpuTemp = 60 });
        Assert.Single(Run(e, 700, 760, _ => new LiveSnapshot { GpuTemp = 88 })); // через 11 минут: снова
    }

    [Fact]
    public void Missing_sensor_clears_state()
    {
        var e = new AlertEngine();
        Run(e, 0, 30, _ => new LiveSnapshot { CpuTemp = 96 });
        Run(e, 31, 31, _ => new LiveSnapshot());
        Assert.Empty(e.Active);
    }

    [Fact]
    public void Vram_and_ram_percent()
    {
        var e = new AlertEngine();
        var n = Run(e, 0, 30, _ => new LiveSnapshot { VramUsedMb = 7900, VramTotalMb = 8192, RamUsedGb = 10, RamTotalGb = 32 });
        var v = Assert.Single(n);
        Assert.Equal("vram", v.Rule);
        Assert.Contains("96", v.Message);
    }

    [Fact]
    public void Battery_only_when_not_charging()
    {
        var e = new AlertEngine();
        Assert.Empty(Run(e, 0, 30, _ => new LiveSnapshot { BatteryPercent = 5, BatteryChargeW = 60 }));
        var n = Run(e, 31, 80, _ => new LiveSnapshot { BatteryPercent = 5, BatteryDischargeW = 40 });
        Assert.Equal(AlertLevel.Critical, Assert.Single(n).Level);
    }

    [Fact]
    public void Cpu_throttling_detected_when_hot_clock_drops_under_load()
    {
        var e = new AlertEngine();
        // Минута нормальной работы под нагрузкой: 4.8 ГГц, 85 °C.
        Assert.Empty(Run(e, 0, 60, _ => new LiveSnapshot { CpuLoad = 90, CpuClockMhz = 4800, CpuTemp = 85 }));
        // Перегрев: 99 °C, частота 3.4 ГГц (−29%).
        var n = Run(e, 61, 120, _ => new LiveSnapshot { CpuLoad = 90, CpuClockMhz = 3400, CpuTemp = 99 });
        var t = Assert.Single(n, x => x.Rule == "cpu-throttle");
        Assert.Contains("3,4", t.Message);
        Assert.Contains("4,8", t.Message);
    }

    [Fact]
    public void Idle_clock_drop_is_not_throttling()
    {
        var e = new AlertEngine();
        Run(e, 0, 60, _ => new LiveSnapshot { CpuLoad = 90, CpuClockMhz = 4800, CpuTemp = 85 });
        // Нагрузка ушла, частота упала, но процессор холодный и не нагружен.
        Assert.DoesNotContain(Run(e, 61, 120, _ => new LiveSnapshot { CpuLoad = 5, CpuClockMhz = 1400, CpuTemp = 50 }), x => x.Rule == "cpu-throttle");
        // Нагружен, но холодный: это лимит мощности/энергосбережение, не перегрев.
        Assert.DoesNotContain(Run(e, 121, 200, _ => new LiveSnapshot { CpuLoad = 90, CpuClockMhz = 3000, CpuTemp = 70 }), x => x.Rule == "cpu-throttle");
    }

    [Fact]
    public void Whea_events_notify_once_and_aggregate()
    {
        var e = new AlertEngine();
        var ev1 = new SystemEventSnapshot { Time = T0.AddSeconds(5), Kind = "WheaCorrected", Source = "WHEA-Logger 19", Text = "A corrected hardware error has occurred.\nmore" };
        var ev2 = ev1 with { Time = T0.AddSeconds(6) };
        var n = Run(e, 10, 20, _ => new LiveSnapshot { Events = [ev1, ev2] });
        var w = Assert.Single(n);
        Assert.Equal("whea-corrected", w.Rule);
        Assert.Contains("2 ошибок", w.Message);
        Assert.DoesNotContain("more", w.Message);

        // Новое событие в пределах кулдауна: молчим. Фатальная: сразу, она выше уровнем.
        var ev3 = ev1 with { Time = T0.AddSeconds(30) };
        Assert.Empty(Run(e, 31, 40, _ => new LiveSnapshot { Events = [ev1, ev2, ev3] }));
        var fatal = new SystemEventSnapshot { Time = T0.AddSeconds(45), Kind = "WheaFatal" };
        Assert.Equal(AlertLevel.Critical, Assert.Single(Run(e, 46, 50, _ => new LiveSnapshot { Events = [ev3, fatal] })).Level);
    }

    [Fact]
    public void Old_events_and_disabled_rules_are_skipped()
    {
        var e = new AlertEngine(new AlertSettings { GpuDriver = false });
        var old = new SystemEventSnapshot { Time = T0.AddMinutes(-20), Kind = "WheaFatal" };
        var tdr = new SystemEventSnapshot { Time = T0, Kind = "GpuTdr" };
        Assert.Empty(Run(e, 0, 5, _ => new LiveSnapshot { Events = [old, tdr] }));
    }

    [Fact]
    public void Disabled_engine_is_silent()
    {
        var e = new AlertEngine(new AlertSettings { Enabled = false });
        Assert.Empty(Run(e, 0, 60, _ => new LiveSnapshot { CpuTemp = 105 }));
        Assert.Empty(e.Active);
    }

    [Fact]
    public void Disk_full_and_hot()
    {
        var e = new AlertEngine();
        var n = Run(e, 0, 30, _ => new LiveSnapshot { Disks = [new DiskSnapshot { Name = "NVMe", TempC = 77, UsedPercent = 97 }] });
        Assert.Contains(n, x => x.Rule == "disk-full:NVMe" && x.Time == T0);
        Assert.Contains(n, x => x.Rule == "disk-temp:NVMe" && x.Level == AlertLevel.Critical);
    }

    [Fact]
    public void Settings_roundtrip()
    {
        var path = Path.Combine(Path.GetTempPath(), "alerts-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            Assert.True(new AlertSettings { CpuTempWarn = 91, Toasts = false }.Save(path));
            var s = AlertSettings.Load(path);
            Assert.Equal(91, s.CpuTempWarn);
            Assert.False(s.Toasts);
            File.WriteAllText(path, "{ broken");
            Assert.Equal(95, AlertSettings.Load(path).CpuTempWarn);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Events_survive_live_protocol()
    {
        var s = new LiveSnapshot { T = T0, Events = [new SystemEventSnapshot { Time = T0, Kind = "GpuTdr", Text = "x" }] };
        var back = LiveFeedProtocol.Parse(System.Text.Encoding.UTF8.GetString(LiveFeedProtocol.Serialize(s)));
        Assert.Equal("GpuTdr", Assert.Single(back!.Events!).Kind);
    }

    [Fact]
    public void Overlay_alert_row_is_short()
    {
        var row = OverlayLayout.AlertRow(new AlertNotice("cpu-temp", AlertLevel.Critical, T0, "CPU перегревается", "Температура процессора 100 °C (порог 95 °C)."));
        var cell = Assert.Single(row.Cells);
        Assert.Equal("CPU перегревается · 100 °C", cell.Text);
        Assert.Equal(OverlaySeverity.Critical, cell.Severity);
    }

    [Fact]
    public void Overlay_benchmark_rows()
    {
        var running = OverlayLayout.BenchmarkRow(new FiftyCal.Core.Benchmark.BenchmarkStatus { State = "running", ElapsedSeconds = 23.4, DurationSeconds = 60, AvgFps = 87.2 });
        Assert.Equal(["Замер 23/60 с", "87 FPS"], running.Cells.Select(c => c.Text));
        var done = OverlayLayout.BenchmarkRow(new FiftyCal.Core.Benchmark.BenchmarkStatus { State = "done", AvgFps = 58, Low1Fps = 41, AvgFpsChangePercent = 16 });
        Assert.Equal(["Замер: 58 FPS, 1% low 41", "+16% к прошлому замеру"], done.Cells.Select(c => c.Text));
        Assert.Equal(OverlaySeverity.Good, done.Cells[0].Severity);
        Assert.Equal("Замер: игра не запущена", OverlayLayout.BenchmarkRow(new FiftyCal.Core.Benchmark.BenchmarkStatus { State = "error", ErrorCode = "no-game" }).Cells[0].Text);
    }
}
