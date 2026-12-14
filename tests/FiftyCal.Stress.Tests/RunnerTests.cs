namespace FiftyCal.Stress.Tests;

public sealed class RunnerTests
{
    private static LiveSnapshot Snap(float cpuTemp = 70, float clock = 4000, float? gpuTemp = 60) => new()
    {
        T = DateTimeOffset.UtcNow, CpuName = "Test CPU", GpuName = "Test GPU", CpuLoad = 100, CpuTemp = cpuTemp,
        CpuClockMhz = clock, CpuPowerW = 50, GpuLoad = 99, GpuTemp = gpuTemp, RamTotalGb = 16, RamUsedGb = 6,
    };

    private static IReadOnlyList<StressWorkload> Small(StressStageKind k, LiveSnapshot? _) => k switch
    {
        StressStageKind.Cpu => [new CpuWorkload(2, 32, 2)],
        StressStageKind.Memory => [new MemoryWorkload(2 * 1024 * 1024, 1, 1024 * 1024)],
        _ => [],
    };

    private static StressPlan Plan(double seconds = 1) => new("t", "test",
        [new(StressStageKind.Cpu, TimeSpan.FromSeconds(seconds)), new(StressStageKind.Memory, TimeSpan.FromSeconds(seconds))]);

    [Fact]
    public async Task Completes_plan_and_records_samples()
    {
        var runner = new StressRunner(Plan(), new StressLimits { SensorTimeoutSeconds = 0 }, Small);
        runner.Seed(Snap());
        using var feed = new Timer(_ => runner.Observe(Snap()), null, 0, 100);
        var r = await runner.RunAsync();
        Assert.Equal(StopReason.Completed, r.StopReason);
        Assert.Equal(2, r.Stages.Count);
        Assert.All(r.Stages, s => Assert.True(s.Completed));
        Assert.Contains(r.Samples, s => s.Stage == StressStageKind.Cpu);
        Assert.Contains(r.Samples, s => s.Stage == StressStageKind.Memory);
        // Единственное замечание: в тесте проверяется всего 2 МБ RAM.
        Assert.Equal(StressVerdict.StableWithWarnings, r.Verdict);
        Assert.Equal(["ram_small_sample"], r.Findings.Where(f => f.Level != FindingLevel.Info).Select(f => f.Code));
        Assert.Equal("Test CPU", r.System.Cpu);
        Assert.True(r.Stages[0].Sensors.ContainsKey("cpu_temp_c"));
    }

    [Fact]
    public async Task Stops_on_cpu_overheat()
    {
        var runner = new StressRunner(Plan(30), new StressLimits { SensorTimeoutSeconds = 0, CpuMaxC = 90, HardMarginC = 5 }, Small);
        using var feed = new Timer(_ => runner.Observe(Snap(cpuTemp: 96)), null, 0, 100);
        var r = await runner.RunAsync().WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(StopReason.CpuOverheat, r.StopReason);
        Assert.Single(r.Stages);
        Assert.Equal(StressVerdict.Overheating, r.Verdict);
        Assert.Contains(r.Findings, f => f.Code == "cpu_overheat_stop");
    }

    [Fact]
    public async Task Stops_when_sensor_data_stops()
    {
        var runner = new StressRunner(Plan(30), new StressLimits { SensorTimeoutSeconds = 1 }, Small);
        var r = await runner.RunAsync().WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(StopReason.NoSensorData, r.StopReason);
        Assert.Equal(StressVerdict.Incomplete, r.Verdict);
    }

    [Fact]
    public async Task User_can_stop()
    {
        var runner = new StressRunner(Plan(30), new StressLimits { SensorTimeoutSeconds = 0 }, Small);
        var run = runner.RunAsync();
        await Task.Delay(500);
        Assert.True(runner.Progress.Running);
        Assert.Equal(StressStageKind.Cpu, runner.Progress.Stage);
        runner.Stop();
        var r = await run.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(StopReason.UserCancelled, r.StopReason);
        Assert.False(runner.Progress.Running);
    }

    [Fact]
    public void Guard_ignores_short_spikes_but_not_sustained_heat()
    {
        var g = new ThermalGuard(new StressLimits { CpuMaxC = 95, HoldSeconds = 10, HardMarginC = 5 });
        Assert.Null(g.Check(new StressSample { S = 0, CpuTemp = 96 }));
        Assert.Null(g.Check(new StressSample { S = 5, CpuTemp = 90 })); // остыл: счётчик сброшен
        Assert.Null(g.Check(new StressSample { S = 6, CpuTemp = 96 }));
        Assert.Null(g.Check(new StressSample { S = 15, CpuTemp = 97 }));
        Assert.Equal(StopReason.CpuOverheat, g.Check(new StressSample { S = 16.5, CpuTemp = 97 })?.Reason);
        Assert.Equal(StopReason.GpuOverheat, new ThermalGuard(new StressLimits()).Check(new StressSample { S = 0, GpuTemp = 94 })?.Reason);
        Assert.Equal(StopReason.BatteryLow, new ThermalGuard(new StressLimits()).Check(new StressSample { BatteryPercent = 10, BatteryDischargeW = 30 })?.Reason);
    }
}
