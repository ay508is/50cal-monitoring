namespace FiftyCal.Stress.Tests;

public sealed class WorkloadTests
{
    [Fact]
    public void Cpu_block_is_deterministic_and_seed_dependent()
    {
        var a = new double[4096];
        var b = new double[4096];
        Assert.Equal(CpuWorkload.RunBlock(3, a, 4), CpuWorkload.RunBlock(3, b, 4));
        Assert.NotEqual(CpuWorkload.RunBlock(3, a, 4), CpuWorkload.RunBlock(4, a, 4));
        Assert.All(a, v => Assert.True(double.IsFinite(v) && v >= 0));
    }

    [Fact]
    public async Task Cpu_workload_runs_on_all_threads_without_errors()
    {
        var w = new CpuWorkload(threads: 2, scratchKb: 32, rounds: 2);
        // Idle-priority workers: on a busy runner wait for enough checks instead of a fixed 800 ms.
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var run = w.RunAsync(cts.Token);
        while (w.Checks <= 2 && !run.IsCompleted && !cts.IsCancellationRequested) await Task.Delay(20);
        cts.Cancel();
        await run;
        Assert.True(w.Checks > 2, $"checks {w.Checks}");
        Assert.Equal(0, w.Errors);
        Assert.Null(w.Failure);
    }

    [Fact]
    public async Task Memory_workload_passes_clean_memory()
    {
        var w = new MemoryWorkload(4 * 1024 * 1024, threads: 2, chunkBytes: 1024 * 1024);
        // Workers run at idle priority, so on a busy CI runner (other test assemblies in parallel) a fixed 700 ms
        // was sometimes not enough for one pass. Stop after the first full pass instead, with a generous cap.
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var run = w.RunAsync(cts.Token);
        while (w.Passes < 1 && !run.IsCompleted && !cts.IsCancellationRequested) await Task.Delay(20);
        cts.Cancel();
        await run;
        Assert.True(w.Passes >= 1, $"passes {w.Passes}");
        Assert.Equal(4 * 1024 * 1024, w.AllocatedBytes);
        Assert.Equal(0, w.Errors);
    }

    [Fact]
    public async Task Memory_workload_catches_a_flipped_bit()
    {
        var w = new MemoryWorkload(2 * 1024 * 1024, threads: 1, chunkBytes: 1024 * 1024);
        w.AfterFill = (words, i) => { if (i == 1) MemoryWorkload.Corrupt(words, 1000); };
        // Idle-priority workers: a fixed 400 ms was sometimes too short on a busy runner (release 0.3.2 failed on it).
        // Stop as soon as the corrupted block is found, with a generous cap.
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var run = w.RunAsync(cts.Token);
        while (w.Errors < 1 && !run.IsCompleted && !cts.IsCancellationRequested) await Task.Delay(20);
        cts.Cancel();
        await run;
        Assert.True(w.Errors >= 1, $"errors {w.Errors}, passes {w.Passes}");
        Assert.Contains("block 1", w.FirstError);
        Assert.Contains("0x1F40", w.FirstError); // смещение 1000 * 8
    }

    [Fact]
    public void Memory_patterns_differ_between_passes()
    {
        var p = Enumerable.Range(0, 4).Select(pass => MemoryWorkload.Pattern((ulong)pass, 0, 5)).Distinct().Count();
        Assert.Equal(4, p);
    }

    [Fact]
    public void Memory_target_leaves_room_for_the_system()
    {
        var t = MemoryWorkload.ChooseTarget(32, 12);
        Assert.InRange(t / (1024d * 1024 * 1024), 13.9, 14.1); // 70% от 20 ГБ свободных
        Assert.Equal(256L * 1024 * 1024, MemoryWorkload.ChooseTarget(8, 7.9));
    }

    [Fact]
    public void Gpu_device_lost_codes()
    {
        Assert.True(GpuWorkload.IsDeviceLost(unchecked((int)0x887A0005)));
        Assert.False(GpuWorkload.IsDeviceLost(unchecked((int)0x80070057)));
    }

    [Fact]
    public void Gpu_shader_is_embedded()
    {
        var src = GpuWorkload.LoadShaderSource();
        Assert.Contains("void alu", src);
        Assert.Contains("void verify", src);
    }

    /// <summary>
    /// Настоящий прогон шейдера на программном рендере Windows (WARP): шейдер компилируется, результаты
    /// повторяются, целая часть совпадает с расчётом на CPU, проверка VRAM не даёт ложных ошибок. В CI на windows-latest.
    /// </summary>
    [Fact]
    public async Task Gpu_workload_on_warp_has_no_false_errors()
    {
        if (!OperatingSystem.IsWindows()) return;
        var w = new GpuWorkload(aluThreads: 16384, vramBytes: 8 * 1024 * 1024, useWarp: true);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        await w.RunAsync(cts.Token);
        Assert.True(w.Failure is null, w.Failure); // полный текст ошибки компилятора шейдера в логе CI
        Assert.True(w.VramPasses >= 1, $"VRAM passes {w.VramPasses}");
        Assert.True(w.AluChecks > 0);
        Assert.Equal(0, w.Errors);
        Assert.Contains("WARP", w.AdapterName);
    }

    [Fact]
    public async Task Gpu_workload_reports_failure_outside_windows()
    {
        if (OperatingSystem.IsWindows()) return;
        var w = new GpuWorkload();
        await w.RunAsync(CancellationToken.None);
        Assert.NotNull(w.Failure);
    }
}
