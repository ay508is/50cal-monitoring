using FiftyCal.Health;
using FiftyCal.Sessions;

namespace FiftyCal.Health.Tests;

public sealed class UpgradeTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);

    private static GameSession S(int daysAgo, string game, double gpuBound, double cpuBound, bool laptop = false, double ramMax = 12, int hot = 0, int vramHits = 0) => new()
    {
        Id = $"{game}-{daysAgo}", Game = game, Start = Now.AddDays(-daysAgo), DurationSeconds = 3600, EndReason = EndReasons.GameClosed,
        Frames = new FrameSummary { AvgFps = 70, Low1Fps = 50 },
        FramePacing = new FramePacing { GpuLimitedShare = gpuBound, CpuLimitedShare = cpuBound },
        Hardware = new HardwareSummary
        {
            RamUsedGb = new Stat(8, 10, ramMax, 3600), RamTotalGb = 16, CpuHotSeconds = hot, OnBatteryShare = laptop ? 0 : null,
            VramUsedMb = new Stat(4000, 6000, 7000, 3600), VramTotalMb = 8192,
        },
        Hitches = vramHits > 0 ? new HitchReport { AnyCauses = [new HitchCauseCount(HitchCodes.VramFull, vramHits)] } : null,
        Inventory = new FiftyCal.Core.Inventory.SystemInventory { Cpu = "AMD Ryzen 9 8940HX", RamGb = 16, Gpus = [new("NVIDIA GeForce RTX 5070 Laptop GPU", "32.0.15.7216", "2025-02-01")] },
    };

    [Fact]
    public void Gpu_bound_desktop_with_full_vram_and_ram()
    {
        var sessions = new[] { S(1, "Cyberpunk2077.exe", 0.9, 0.05, ramMax: 15.5, vramHits: 6), S(3, "Cyberpunk2077.exe", 0.85, 0.1, ramMax: 15.2, vramHits: 4), S(5, "eldenring.exe", 0.2, 0.1), S(200, "old.exe", 0, 1) };
        var u = UpgradeAdvisor.Analyze(sessions, Now);
        Assert.Equal(3, u.Games.Sum(g => g.Sessions)); // 200 days ago is outside the window
        Assert.Equal("gpu", u.Games[0].Bound);
        Assert.Equal(["gpu", "vram", "ram"], u.Advice.Select(a => a.Code));
        Assert.Contains("более быстрая видеокарта", u.Advice[0].Loc.Ru);
        Assert.Contains("(16 ГБ)", u.Advice[2].Loc.Ru);

        var md = PerformancePassport.Markdown(u, null);
        Assert.Contains("| Cyberpunk2077 | 2 | 2 |", md);
        Assert.Contains("- GPU: NVIDIA GeForce RTX 5070 Laptop GPU, driver 32.0.15.7216", md);
        Assert.Contains("## What limits this PC", md);
    }

    [Fact]
    public void Hot_cpu_bound_laptop_gets_cooling_first_and_no_replacement_advice()
    {
        var sessions = Enumerable.Range(1, 4).Select(d => S(d, "cs2.exe", 0.1, 0.7, laptop: true, hot: 1500)).ToList();
        var u = UpgradeAdvisor.Analyze(sessions, Now);
        Assert.True(u.Laptop);
        Assert.Equal(["cooling-first", "cpu"], u.Advice.Select(a => a.Code));
        Assert.Contains("подставка", u.Advice[0].Loc.Ru);
        Assert.Contains("На ноутбуке", u.Advice[1].Loc.Ru);
    }

    [Fact]
    public void Smart_test_follows_the_findings()
    {
        SmartTest? For(params string[] codes) => SmartTests.Recommend(new PcHealthReport { Findings = codes.Select(c => new SessionFinding { Code = c }).ToList() });
        Assert.Null(For());
        var whea = For("whea-corrected")!;
        Assert.True(whea.Cpu && whea.Memory && !whea.Gpu);
        Assert.Equal("standard", whea.PlanId);
        Assert.True(For("gpu-resets")!.Gpu);
        Assert.Equal("quick", For("cooling-worse-cpu")!.PlanId);
    }
}
