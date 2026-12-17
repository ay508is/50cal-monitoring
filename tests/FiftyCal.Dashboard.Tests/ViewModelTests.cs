using Avalonia.Headless.XUnit;
using FiftyCal.Core.Live;
using FiftyCal.Dashboard.Controls;
using FiftyCal.Dashboard.Services;
using FiftyCal.Dashboard.ViewModels;

namespace FiftyCal.Dashboard.Tests;

public sealed class ViewModelTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bullet-vm-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTimeOffset T0 = new(2026, 12, 13, 20, 0, 0, TimeSpan.Zero);

    private MainViewModel Vm() => new(new DashboardSettings(), new ReportScanner([_dir]));

    [AvaloniaFact]
    public void Applies_snapshot_and_colors_by_thresholds()
    {
        var vm = Vm();
        vm.Apply(new LiveSnapshot { T = T0, CpuTemp = 96, GpuTemp = 70, RamUsedGb = 16, RamTotalGb = 32, CpuLoad = 40 });

        Assert.True(vm.IsConnected);
        Assert.Equal("96", vm.CpuTemp.Text);
        Assert.Equal(Level.Warning, vm.CpuTemp.Level);
        Assert.Equal(Level.Ok, vm.GpuTemp.Level);
        Assert.Equal(Level.Offline, vm.GpuHotSpot.Level);
        Assert.Equal(50, vm.Ram.Percent, 1);
        Assert.Equal(1, vm.WarnCount);
        Assert.Equal(0, vm.CritCount);
    }

    [AvaloniaFact]
    public void Writes_event_once_when_level_rises()
    {
        var vm = Vm();
        // Порог 85 °C, выдержка 15 с: короткий пик не пишется, долгий нагрев пишется один раз, потом «критично».
        for (var i = 0; i < 60; i++)
            vm.Apply(new LiveSnapshot { T = T0.AddSeconds(i), GpuTemp = 87 });
        Assert.True(vm.HasActiveAlert);
        Assert.Equal("Видеокарта перегревается", vm.ActiveAlert!.Title);
        for (var i = 60; i < 90; i++)
            vm.Apply(new LiveSnapshot { T = T0.AddSeconds(i), GpuTemp = 92 });

        var gpuEvents = vm.Events.Where(e => e.Title.Contains("Видеокарта")).ToList();
        Assert.Equal(2, gpuEvents.Count); // внимание, потом критично; не на каждом тике
        Assert.Equal(Level.Critical, gpuEvents[0].Level);
        Assert.Contains(vm.Events, e => e.Title.Contains("подключена"));
    }

    [AvaloniaFact]
    public void Missing_cpu_temperature_hints_at_pawnio()
    {
        var vm = Vm();
        vm.Apply(new LiveSnapshot { T = T0, CpuLoad = 10 });
        Assert.Equal("—", vm.CpuTemp.Text);
        Assert.Contains("PawnIO", vm.CpuTemp.Sub);
    }

    [AvaloniaFact]
    public void Disconnect_clears_values_and_logs_event()
    {
        var vm = Vm();
        vm.Apply(new LiveSnapshot { T = T0, CpuTemp = 60 });
        vm.SetConnected(false, T0.AddSeconds(10));

        Assert.False(vm.IsConnected);
        Assert.Null(vm.CpuTemp.Value);
        Assert.Equal(Level.Critical, vm.Events[0].Level);
    }

    [AvaloniaFact]
    public void Reads_black_box_reports_newest_first()
    {
        DemoData.WriteReports(_dir);
        Directory.CreateDirectory(Path.Combine(_dir, "broken"));
        File.WriteAllText(Path.Combine(_dir, "broken", "report.json"), "{ not json");

        var vm = Vm();
        vm.ApplyReports(vm.Scanner.Scan());

        Assert.Equal(3, vm.Reports.Count);
        Assert.Equal("GpuDriverTimeout", vm.Reports[0].Info.Type);
        Assert.False(vm.Reports[0].HasCulprit);
        Assert.Equal("Bsod", vm.Reports[1].Info.Type);
        Assert.Equal("Код 0x000000D1 DRIVER_IRQL_NOT_LESS_OR_EQUAL · виновник: rtwlane.sys (Realtek Wi-Fi driver)", vm.Reports[1].Culprit);
        Assert.Equal("Сброс драйвера видеокарты", vm.Reports[0].Title);
        Assert.Equal(3, vm.Reports[0].Info.Facts);
        Assert.Equal(Level.Critical, vm.Reports[0].Info.Level);
        Assert.Equal(3, vm.Events.Count);

        // Повторный скан не дублирует события.
        vm.ApplyReports(vm.Scanner.Scan());
        Assert.Equal(3, vm.Events.Count);
    }

    [Fact]
    public void History_ring_keeps_last_values()
    {
        var h = new MetricHistory(3);
        for (var i = 0; i < 5; i++) h.Add(T0.AddSeconds(i), i);
        Assert.Equal(3, h.Count);
        Assert.Equal(2, h[0].Value);
        Assert.Equal(4, h.Last);
        Assert.Equal(1, h.FirstIndexAtOrAfter(T0.AddSeconds(3)));
        Assert.Equal(4, h.Max(T0));
        h.Add(T0.AddSeconds(6), null);
        Assert.Null(h.Last);
    }

    // LineChart's static fields (Typeface) need the Avalonia thread: a plain [Theory] that runs first poisons every later chart test.
    [Avalonia.Headless.XUnit.AvaloniaTheory]
    [InlineData(0.7, 0.8)]
    [InlineData(87, 100)]
    [InlineData(115, 200)]
    [InlineData(3400, 4000)]
    public void Nice_axis_maximum(double v, double expected) => Assert.Equal(expected, LineChart.NiceCeiling(v));

    [Fact]
    public void Formats_network_rate()
    {
        Assert.Equal("—", MainViewModel.FormatRate(null));
        Assert.EndsWith("КБ/с", MainViewModel.FormatRate(2048));
        Assert.EndsWith("МБ/с", MainViewModel.FormatRate(5 * 1024 * 1024));
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }
}
