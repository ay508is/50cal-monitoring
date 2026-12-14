using Avalonia.Headless.XUnit;
using FiftyCal.Core.Live;
using FiftyCal.Dashboard.ViewModels;

// Кисти Avalonia создаются в потоке UI, поэтому тесты идут через headless-платформу.
namespace FiftyCal.Dashboard.Tests;

public sealed class OverlaySettingsTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), "bullet-overlay-" + Guid.NewGuid().ToString("N") + ".json");

    [AvaloniaFact]
    public void Every_change_is_written_for_the_overlay()
    {
        var vm = new OverlaySettingsViewModel(_path);
        vm.LayoutIndex = 1;
        vm.PositionIndex = 2; // справа сверху
        vm.StretchLine = true;

        var saved = OverlayConfig.Load(_path);
        Assert.Equal(OverlayLayoutMode.Line, saved.Layout);
        Assert.Equal(OverlayPosition.TopRight, saved.Position);
        Assert.True(saved.StretchLine);
        Assert.True(vm.IsLine);
    }

    [AvaloniaFact]
    public void Metrics_can_be_toggled_and_reordered()
    {
        var vm = new OverlaySettingsViewModel(_path);
        var ram = vm.Metrics.First(m => m.Id == "ram");
        vm.MoveUpCommand.Execute(ram);
        vm.Metrics.First(m => m.Id == "fps").IsEnabled = false;
        vm.Metrics.First(m => m.Id == "time").IsEnabled = true;

        var metrics = OverlayConfig.Load(_path).EffectiveMetrics;
        Assert.DoesNotContain("fps", metrics);
        Assert.Contains("time", metrics);
        Assert.True(metrics.ToList().IndexOf("ram") < metrics.ToList().IndexOf("vram"));
    }

    [AvaloniaFact]
    public void Custom_color_switches_theme_and_rejects_garbage()
    {
        var vm = new OverlaySettingsViewModel(_path);
        vm.LabelColor = "not a color";
        Assert.False(File.Exists(_path)); // мусор не сохраняется
        Assert.False(vm.IsCustomTheme);

        vm.LabelColor = "00ff88";
        var saved = OverlayConfig.Load(_path);
        Assert.Equal(OverlayConfig.CustomTheme, saved.Theme);
        Assert.Equal("#00FF88", saved.Colors.Label);
        Assert.True(vm.IsCustomTheme);
    }

    [AvaloniaFact]
    public void Preview_uses_live_data_and_sample_fps()
    {
        var vm = new OverlaySettingsViewModel(_path);
        vm.ApplyLive(new LiveSnapshot { CpuLoad = 12, CpuTemp = 50 });
        Assert.Equal("FPS", vm.Preview[0].Label); // FPS из примера, пока игры нет
        Assert.Contains(vm.Preview, r => r.Label == "CPU" && r.Cells[0].Text == "12%");
    }

    public void Dispose()
    {
        if (File.Exists(_path)) File.Delete(_path);
    }
}
