using Avalonia.Headless.XUnit;
using FiftyCal.Core.Latency;

namespace FiftyCal.Dashboard.Tests;

public sealed class HealthPageTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bullet-health-" + Guid.NewGuid().ToString("N"));

    [AvaloniaFact]
    public void History_shows_errors_cooling_ssd_and_power_modes()
    {
        var vm = DemoHealth.Create(_dir);
        vm.EnsureLoaded();
        DemoGames.Pump(() => vm.Tiles.Count > 0 && !vm.IsLoading);

        Assert.StartsWith("Сессий за полгода: 16. Новых в истории: сессий 16, стресс-тестов 0, событий Windows 3.", vm.Status);
        Assert.Equal("2", vm.Tiles.Single(t => t.Title == "Ошибки железа (WHEA)").Value);
        Assert.Contains(vm.Findings, f => f.Text.Contains("WHEA"));
        Assert.Contains("CPU", vm.CoolingText);
        Assert.Contains("(+8 °C)", vm.CoolingText);
        Assert.True(vm.HasDisks);
        Assert.Contains("месяц назад 97%", vm.Disks[0].Middle);
        Assert.True(vm.HasStress);
        Assert.Equal("стабильно · CPU 96 °C · GPU 82 °C", vm.Stress[0].Right);
        Assert.True(vm.HasPowerModes);
        Assert.Contains(vm.PowerModes, m => m.Left == "eldenring" && m.Middle == "от батареи · Balanced" && m.Right.StartsWith("52 FPS"));

        // Апгрейд и паспорт: ноутбук упирается в видеокарту, память заканчивалась в последних играх.
        Assert.Equal(["Главное", "Также"], vm.Upgrade.Select(u => u.LevelText));
        Assert.StartsWith("Видеокарта ограничивает FPS", vm.Upgrade[0].Text);
        Assert.Contains("На ноутбуке её не заменить", vm.Upgrade[0].Text);
        Assert.StartsWith("Оперативная память заканчивалась", vm.Upgrade[1].Text);
        Assert.Equal("Cyberpunk2077", vm.GameRows[0].Left);
        Assert.Equal("упор в видеокарту", vm.GameRows[0].Right);
        string? copied = null;
        vm.Copy = text => { copied = text; return Task.CompletedTask; };
        vm.CopyPassportCommand.Execute(null);
        DemoGames.Pump(() => copied is not null);
        Assert.StartsWith("# Performance passport (Bullet Monitor)", copied);
        Assert.Contains("- Type: laptop", copied);
        Assert.Contains("WHEA errors: 2", copied);

        // Умный стресс-тест: WHEA → процессор и память.
        Assert.True(vm.HasSmartTest);
        Assert.Contains("Этапы: процессор, память, всё вместе.", vm.SmartTestText);
        FiftyCal.Health.SmartTest? opened = null;
        vm.OpenStress = t => opened = t;
        vm.SmartTestCommand.Execute(null);
        Assert.Equal("standard", opened!.PlanId);

        // Повторное обновление ничего не добавляет: индекс инкрементальный.
        var t = vm.LoadAsync();
        DemoGames.Pump(() => t.IsCompleted);
        Assert.Contains("сессий 0, стресс-тестов 0, событий Windows 0", vm.Status);
    }

    [AvaloniaFact]
    public void Latency_check_names_the_slow_driver()
    {
        var vm = DemoHealth.Create(_dir);
        Assert.False(vm.HasLatency);
        var t = vm.RunLatencyAsync();
        DemoGames.Pump(() => t.IsCompleted);
        Assert.True(vm.HasLatency);
        Assert.Equal("Netwtw10.sys", vm.LatencyRows[0].Left);
        Assert.Contains("Драйвер Netwtw10.sys держал процессор до 2.84 мс", vm.LatencyText);
        Assert.True(vm.CanRunLatency);

        var failing = DemoHealth.Create(Path.Combine(_dir, "b"), run: _ => Task.FromResult(new DriverLatencyReport { ErrorCode = "service-unavailable", Error = "x" }));
        t = failing.RunLatencyAsync();
        DemoGames.Pump(() => t.IsCompleted);
        Assert.StartsWith("Служба «FiftyCal Monitor» недоступна", failing.LatencyText);
        Assert.False(failing.HasLatency);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }
}
