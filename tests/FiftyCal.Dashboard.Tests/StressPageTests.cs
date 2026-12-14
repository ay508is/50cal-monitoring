using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using FiftyCal.Core.Live;
using FiftyCal.Dashboard.ViewModels;
using FiftyCal.Dashboard.Views;
using FiftyCal.Stress;
using FiftyCal.Stress.Workloads;

namespace FiftyCal.Dashboard.Tests;

/// <summary>Страница «Стресс-тест»: настоящий короткий прогон (CPU + RAM) и вид заключения.</summary>
public sealed class StressPageTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bullet-stress-" + Guid.NewGuid().ToString("N"));
    private static string? OutDir => Environment.GetEnvironmentVariable("BULLET_SCREENSHOTS");

    private static LiveSnapshot Snap(float cpuTemp) => new()
    {
        T = DateTimeOffset.UtcNow, CpuName = "AMD Ryzen 9 8940HX", GpuName = "NVIDIA GeForce RTX 5070 Laptop GPU",
        CpuLoad = 100, CpuTemp = cpuTemp, CpuClockMhz = 4600, CpuPowerW = 75, GpuLoad = 3, GpuTemp = 52, GpuClockMhz = 600,
        RamTotalGb = 32, RamUsedGb = 14,
    };

    private static StressRunner SmallRunner(StressPlan plan, StressLimits limits) =>
        new(plan with { Stages = [new(StressStageKind.Cpu, TimeSpan.FromSeconds(30)), new(StressStageKind.Memory, TimeSpan.FromSeconds(30))] },
            limits with { SensorTimeoutSeconds = 0 },
            (k, _) => k == StressStageKind.Cpu ? [new CpuWorkload(2, 32, 2)] : [new MemoryWorkload(2 * 1024 * 1024, 1, 1024 * 1024)]);

    private void Pump(MainViewModel vm, TimeSpan time, float temp, Func<bool>? until = null)
    {
        var end = DateTime.UtcNow + time;
        while (DateTime.UtcNow < end && until?.Invoke() != true)
        {
            vm.Apply(Snap(temp));
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(100);
        }
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void Runs_stops_and_writes_report()
    {
        var vm = DemoData.CreateViewModel(Path.Combine(_dir, "reports"), 120);
        vm.Stress = new StressViewModel(vm, Path.Combine(_dir, "stress"), SmallRunner);
        vm.Page = "stress";
        vm.Apply(Snap(70));
        Assert.True(vm.Stress.CanStart);

        vm.Stress.StartStopCommand.Execute(null);
        Assert.True(vm.Stress.IsRunning);
        Pump(vm, TimeSpan.FromSeconds(1.5), 82);
        Assert.Equal("Этап 1 из 2: Процессор", vm.Stress.StageText);
        Assert.Equal("running", vm.Stress.Stages[0].State);
        Assert.Equal("0", vm.Stress.ErrorsText);
        Shot(vm, "stress-running");

        vm.Stress.StartStopCommand.Execute(null); // стоп
        Pump(vm, TimeSpan.FromSeconds(20), 82, () => !vm.Stress.IsRunning);
        Assert.False(vm.Stress.IsRunning);
        Assert.True(vm.Stress.HasResult);
        Assert.Equal(StressVerdict.Incomplete, vm.Stress.Result!.Verdict);
        Assert.Equal(StopReason.UserCancelled, vm.Stress.Result.StopReason);
        Assert.True(vm.Stress.HasReport);
        Assert.Single(vm.Stress.History);
        Assert.True(File.Exists(vm.Stress.History[0].MarkdownPath));
    }

    [AvaloniaFact]
    public void Overheat_stops_the_test()
    {
        var vm = DemoData.CreateViewModel(Path.Combine(_dir, "reports"), 60);
        vm.Stress = new StressViewModel(vm, Path.Combine(_dir, "stress"), SmallRunner);
        vm.Apply(Snap(70));
        vm.Stress.Start();
        Pump(vm, TimeSpan.FromSeconds(20), 106, () => !vm.Stress.IsRunning);
        Assert.False(vm.Stress.IsRunning);
        Assert.Equal(StopReason.CpuOverheat, vm.Stress.Result!.StopReason);
        Assert.Equal("Перегрев: тест остановлен", vm.Stress.VerdictTitle);
    }

    [AvaloniaFact]
    public void Cannot_start_without_service()
    {
        var vm = new MainViewModel(new Services.DashboardSettings(), new Services.ReportScanner([_dir]));
        vm.Stress = new StressViewModel(vm, Path.Combine(_dir, "stress"), SmallRunner);
        Assert.False(vm.Stress.CanStart);
        Assert.Contains(vm.Stress.Preflight, p => p.Text.Contains("Нет связи"));
        vm.Stress.Start();
        Assert.False(vm.Stress.IsRunning);
    }

    [AvaloniaFact]
    public void Renders_unstable_result()
    {
        var vm = DemoData.CreateViewModel(Path.Combine(_dir, "reports"), 300);
        vm.Stress = new StressViewModel(vm, Path.Combine(_dir, "stress"));
        vm.Page = "stress";
        vm.Apply(Snap(64) with { CpuLoad = 6, CpuClockMhz = 3100, CpuPowerW = 14 });
        var r = DemoResult();
        StressAnalyzer.Analyze(r);
        var path = StressReportWriter.Write(r, vm.Stress.Directory);
        vm.Stress.LoadHistory();
        vm.Stress.ShowResult(r, path);
        Assert.Equal("Система нестабильна", vm.Stress.VerdictTitle);
        Assert.Contains(vm.Stress.Findings, f => f.Text.Contains("Процессор ошибся"));
        Assert.Equal("failed", vm.Stress.Stages[0].State);
        Shot(vm, "stress-result");
    }

    /// <summary>Похоже на ноутбук пользователя: CPU упирается в 100 °C и ошибается под нагрузкой.</summary>
    internal static StressResult DemoResult()
    {
        var samples = new List<StressSample>();
        for (var i = 0; i < 300; i++)
        {
            var stage = i < 90 ? StressStageKind.Cpu : i < 150 ? StressStageKind.Memory : i < 240 ? StressStageKind.Gpu : StressStageKind.Combined;
            var cpuHot = stage is StressStageKind.Cpu or StressStageKind.Combined;
            var gpuHot = stage is StressStageKind.Gpu or StressStageKind.Combined;
            samples.Add(new StressSample
            {
                S = i, Stage = stage,
                CpuLoad = cpuHot ? 100 : 20, CpuTemp = cpuHot ? Math.Min(97, 70 + i % 90) : 62, CpuClock = cpuHot ? (i % 90 < 20 ? 5100 : 4200) : 3000, CpuPower = cpuHot ? 85 : 20,
                GpuLoad = gpuHot ? 99 : 2, GpuTemp = gpuHot ? 78 : 48, GpuHotSpot = gpuHot ? 92 : 55, GpuClock = gpuHot ? 2300 : 400, GpuPower = gpuHot ? 115 : 8,
            });
        }
        var t0 = new DateTimeOffset(2026, 12, 14, 18, 30, 0, TimeSpan.Zero);
        return new StressResult
        {
            PlanId = "quick", PlanTitle = StressPlan.Quick.Title, StartedUtc = t0, EndedUtc = t0.AddSeconds(300),
            System = new SystemInfo { Cpu = "AMD Ryzen 9 8940HX", Gpu = "NVIDIA GeForce RTX 5070 Laptop GPU", RamTotalGb = 32, CpuTempAvailable = true, GpuTempAvailable = true },
            Stages =
            [
                new StageResult { Kind = StressStageKind.Cpu, PlannedSeconds = 90, ActualSeconds = 90, Completed = true,
                    Workloads = [new WorkloadResult { Name = "CPU", Device = "32 потоков, AVX2 + FMA", Checks = 48211, Errors = 2,
                        FirstError = "поток 17, блок 9: результат 0x5D1C0E77A2B3F001, ожидалось 0x5D1C0E77A2B3F081" }] },
                new StageResult { Kind = StressStageKind.Memory, PlannedSeconds = 60, ActualSeconds = 60, Completed = true,
                    Workloads = [new WorkloadResult { Name = "RAM", Device = "12288 МБ, 16 потоков", Checks = 9_663_676_416, Details = new() { ["allocated_mb"] = "12288", ["passes"] = "6" } }] },
                new StageResult { Kind = StressStageKind.Gpu, PlannedSeconds = 90, ActualSeconds = 90, Completed = true,
                    Workloads = [new WorkloadResult { Name = "GPU", Device = "NVIDIA GeForce RTX 5070 Laptop GPU, VRAM под проверкой 3276 МБ", Checks = 1800,
                        Details = new() { ["adapter"] = "NVIDIA GeForce RTX 5070 Laptop GPU", ["vram_errors"] = "0", ["alu_errors"] = "0" } }] },
                new StageResult { Kind = StressStageKind.Combined, PlannedSeconds = 60, ActualSeconds = 60, Completed = true,
                    Workloads = [new WorkloadResult { Name = "CPU", Device = "31 поток", Checks = 30000 }, new WorkloadResult { Name = "GPU", Device = "RTX 5070", Checks = 1100 }] },
            ],
            Samples = samples,
            WindowsEvents = [new StressEvent(t0.AddSeconds(61), "System", "Microsoft-Windows-WHEA-Logger", 19, "Warning", "A corrected hardware error has occurred. Component: Processor Core")],
        };
    }

    private static void Shot(MainViewModel vm, string name)
    {
        var window = new MainWindow(vm) { Width = 1440, Height = 1500 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (OutDir is { } dir)
        {
            Directory.CreateDirectory(dir);
            frame!.Save(Path.Combine(dir, name + ".png"));
        }
        window.Close();
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
