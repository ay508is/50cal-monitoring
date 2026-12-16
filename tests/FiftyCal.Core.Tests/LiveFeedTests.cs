using FiftyCal.Core.Live;
using FiftyCal.Core.Models;

namespace FiftyCal.Core.Tests;

public class LiveSnapshotBuilderTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 13, 20, 0, 0, TimeSpan.Zero);

    private static SensorReading R(string hwType, string hwName, string type, string name, float? v) =>
        new(hwType, hwName, type, name, $"/{hwType}/{name}/{type}".ToLowerInvariant(), v, "");

    // Похоже на ноутбук пользователя: Ryzen 9 8940HX + RTX 5070 Laptop + iGPU Radeon 610M.
    private static MetricSample Laptop() => new(T0,
    [
        R("Cpu", "AMD Ryzen 9 8940HX", "Load", "CPU Total", 37),
        R("Cpu", "AMD Ryzen 9 8940HX", "Temperature", "Core (Tctl/Tdie)", 81),
        R("Cpu", "AMD Ryzen 9 8940HX", "Power", "Package", 54.6f),
        R("Cpu", "AMD Ryzen 9 8940HX", "Clock", "Bus Speed", 100),
        R("Cpu", "AMD Ryzen 9 8940HX", "Clock", "Core #1", 4000),
        R("Cpu", "AMD Ryzen 9 8940HX", "Clock", "Core #2", 5000),
        R("GpuAmd", "AMD Radeon(TM) 610M", "Load", "GPU Core", 3),
        R("GpuAmd", "AMD Radeon(TM) 610M", "Temperature", "GPU Core", 55),
        R("GpuNvidia", "NVIDIA GeForce RTX 5070 Laptop GPU", "Load", "GPU Core", 98),
        R("GpuNvidia", "NVIDIA GeForce RTX 5070 Laptop GPU", "Temperature", "GPU Core", 76),
        R("GpuNvidia", "NVIDIA GeForce RTX 5070 Laptop GPU", "Temperature", "GPU Hot Spot", 88),
        R("GpuNvidia", "NVIDIA GeForce RTX 5070 Laptop GPU", "Power", "GPU Package", 105),
        R("GpuNvidia", "NVIDIA GeForce RTX 5070 Laptop GPU", "Clock", "GPU Core", 2100),
        R("GpuNvidia", "NVIDIA GeForce RTX 5070 Laptop GPU", "SmallData", "GPU Memory Used", 6144),
        R("GpuNvidia", "NVIDIA GeForce RTX 5070 Laptop GPU", "SmallData", "GPU Memory Total", 8192),
        R("Memory", "Generic Memory", "Data", "Virtual Memory Used", 30),
        R("Memory", "Generic Memory", "Data", "Memory Used", 14.5f),
        R("Memory", "Generic Memory", "Data", "Memory Available", 17.5f),
        R("Battery", "Battery", "Level", "Charge Level", 64),
        R("Battery", "Battery", "Power", "Discharge Rate", 0),
    ]);

    // i7-13700HX с чужого ноутбука: LHM называет частоты "P-Core #N"/"E-Core #N", раньше их не находили.
    [Fact]
    public void Cpu_clock_from_intel_hybrid_cores()
    {
        const string cpu = "13th Gen Intel Core i7-13700HX";
        var sample = new MetricSample(T0,
        [
            R("Cpu", cpu, "Clock", "Bus Speed", 100.2f),
            R("Cpu", cpu, "Clock", "P-Core #1", 4600),
            R("Cpu", cpu, "Clock", "P-Core #2", 4400),
            R("Cpu", cpu, "Clock", "E-Core #1", 3600),
            R("Cpu", cpu, "Clock", "E-Core #2", 3400),
            R("Cpu", cpu, "Clock", LiveSnapshotBuilder.WindowsEffectiveClockName, 2900),
            R("Cpu", cpu, "Temperature", "Core Max", 82),
            R("Cpu", cpu, "Temperature", "CPU Package", 85),
        ]);

        var s = LiveSnapshotBuilder.Build(sample, null);

        Assert.Equal(4000, s.CpuClockMhz);
        Assert.Equal(85, s.CpuTemp);
    }

    [Fact]
    public void Cpu_clock_falls_back_to_windows_counter_without_lhm_clocks()
    {
        var sample = new MetricSample(T0,
        [
            R("Cpu", "AMD Ryzen 7 9800X3D", "Clock", "Bus Speed", 100),
            R("Cpu", "AMD Ryzen 7 9800X3D", "Clock", "Core #1", 0),
            R("Cpu", "AMD Ryzen 7 9800X3D", "Clock", LiveSnapshotBuilder.WindowsEffectiveClockName, 4712),
        ]);

        Assert.Equal(4712, LiveSnapshotBuilder.Build(sample, null).CpuClockMhz);
    }

    [Fact]
    public void Cpu_temp_prefers_tdie_over_offset_tctl_and_skips_garbage()
    {
        var offset = new MetricSample(T0,
        [
            R("Cpu", "AMD Ryzen 7 2700X", "Temperature", "Core (Tctl)", 80),
            R("Cpu", "AMD Ryzen 7 2700X", "Temperature", "Core (Tdie)", 70),
        ]);
        Assert.Equal(70, LiveSnapshotBuilder.Build(offset, null).CpuTemp);

        var garbage = new MetricSample(T0,
        [
            R("Cpu", "Intel", "Temperature", "CPU Package", 255),
            R("Cpu", "Intel", "Temperature", "Core Max", 77),
        ]);
        Assert.Equal(77, LiveSnapshotBuilder.Build(garbage, null).CpuTemp);
    }

    [Fact]
    public void Overlay_shows_generated_fps_next_to_native()
    {
        var s = new LiveSnapshot { Fps = 72, DisplayedFps = 287, Game = "ACShadows.exe" };
        Assert.True(s.FrameGeneration);
        var row = OverlayLayout.Build(s, true, false, ["fps"]).Single();
        Assert.Equal(["72", "FG 287"], row.Cells.Select(c => c.Text));
        var plain = new LiveSnapshot { Fps = 72, DisplayedFps = 70 };
        Assert.False(plain.FrameGeneration);
        Assert.Single(OverlayLayout.Build(plain, true, false, ["fps"]).Single().Cells);
    }

    [Fact]
    public void Collects_disks_fans_and_dashboard_extras()
    {
        var sample = new MetricSample(T0,
        [
            R("Cpu", "AMD Ryzen 9 8940HX", "Temperature", "Core Max", 92),
            R("GpuNvidia", "RTX", "Clock", "GPU Memory", 7001),
            R("Storage", "Samsung SSD 990 PRO 1TB", "Temperature", "Temperature", 48),
            R("Storage", "Samsung SSD 990 PRO 1TB", "Load", "Used Space", 71.5f),
            R("Storage", "Samsung SSD 990 PRO 1TB", "Load", "Total Activity", 12),
            R("Storage", "Samsung SSD 990 PRO 1TB", "Level", "Percentage Used", 3),
            R("Storage", "WD Blue", "Temperature", "Temperature 2", 39),
            R("Motherboard", "Board", "Fan", "Fan #1", 2400),
            R("Battery", "Battery", "Power", "Charge Rate", 45),
        ]);

        var s = LiveSnapshotBuilder.Build(sample, null);

        Assert.Equal("AMD Ryzen 9 8940HX", s.CpuName);
        Assert.Equal(92, s.CpuCoreMaxTemp);
        Assert.Equal(7001, s.GpuMemClockMhz);
        Assert.Equal(45, s.BatteryChargeW);
        Assert.NotNull(s.Disks);
        Assert.Equal(2, s.Disks!.Count);
        Assert.Equal(new DiskSnapshot { Name = "Samsung SSD 990 PRO 1TB", TempC = 48, UsedPercent = 71.5f, ActivityPercent = 12, LifePercent = 97 }, s.Disks[0]);
        Assert.Equal(39, s.Disks[1].TempC);
        Assert.Equal(2400, Assert.Single(s.Fans!).Rpm);

        // Новые поля проходят через протокол и не ломают разбор.
        var back = LiveFeedProtocol.Parse(System.Text.Encoding.UTF8.GetString(LiveFeedProtocol.Serialize(s)));
        Assert.Equal(2, back!.Disks!.Count);
        Assert.Equal("WD Blue", back.Disks[1].Name);
    }

    [Fact]
    public void Picks_discrete_gpu_and_main_sensors()
    {
        var s = LiveSnapshotBuilder.Build(Laptop(), null);

        Assert.Equal(37, s.CpuLoad);
        Assert.Equal(81, s.CpuTemp);
        Assert.Equal(54.6f, s.CpuPowerW);
        Assert.Equal(4500, s.CpuClockMhz); // среднее Core #N, без Bus Speed
        Assert.Equal("NVIDIA GeForce RTX 5070 Laptop GPU", s.GpuName);
        Assert.Equal(98, s.GpuLoad);
        Assert.Equal(76, s.GpuTemp);
        Assert.Equal(88, s.GpuHotSpot);
        Assert.Equal(105, s.GpuPowerW);
        Assert.Equal(6144, s.VramUsedMb);
        Assert.Equal(8192, s.VramTotalMb);
        Assert.Equal(14.5f, s.RamUsedGb);
        Assert.Equal(32f, s.RamTotalGb);
        Assert.Equal(64, s.BatteryPercent);
        Assert.Null(s.BatteryDischargeW); // на зарядке
        Assert.Null(s.Fps);
    }

    [Fact]
    public void Missing_cpu_temperature_stays_null()
    {
        var sample = Laptop();
        sample = sample with { Readings = sample.Readings.Select(r => r.SensorName == "Core (Tctl/Tdie)" ? r with { Value = null } : r).ToList() };
        Assert.Null(LiveSnapshotBuilder.Build(sample, null).CpuTemp);
    }

    [Fact]
    public void Uses_fresh_frame_stats_and_drops_stale_ones()
    {
        var fresh = new FrameStats(T0.AddMilliseconds(-500), "Game.exe", 42, 143.7f, 6.96f, 98f, 11f, 61f, 2);
        var s = LiveSnapshotBuilder.Build(Laptop(), fresh);
        Assert.Equal("Game.exe", s.Game);
        Assert.Equal(143.7f, s.Fps);
        Assert.Equal(98f, s.Low1Fps);
        Assert.Equal(2, s.Stutters);

        var stale = fresh with { Timestamp = T0.AddSeconds(-10) };
        Assert.Null(LiveSnapshotBuilder.Build(Laptop(), stale).Fps);
    }

    [Fact]
    public void Protocol_round_trips_and_skips_nulls()
    {
        var s = LiveSnapshotBuilder.Build(Laptop(), null);
        var line = LiveFeedProtocol.Serialize(s);
        Assert.Equal((byte)'\n', line[^1]);
        var text = System.Text.Encoding.UTF8.GetString(line);
        Assert.DoesNotContain("\"fps\"", text);
        Assert.Contains("\"cpuTemp\":81", text);
        Assert.Equal(s, LiveFeedProtocol.Parse(text.TrimEnd()));
    }

    [Fact]
    public void Protocol_rejects_garbage_and_newer_versions()
    {
        Assert.Null(LiveFeedProtocol.Parse("{not json"));
        Assert.Null(LiveFeedProtocol.Parse("{\"v\":99,\"cpuLoad\":1}"));
        Assert.NotNull(LiveFeedProtocol.Parse("{\"v\":1,\"cpuLoad\":1,\"futureField\":5}"));
    }
}

public class OverlayLayoutTests
{
    [Fact]
    public void Shows_service_missing_when_not_connected()
    {
        var rows = OverlayLayout.Build(null, connected: false, stale: true);
        Assert.Single(rows);
        Assert.Equal(OverlaySeverity.Warn, rows[0].Cells[0].Severity);
    }

    [Fact]
    public void Colors_hot_and_low_values()
    {
        var rows = OverlayLayout.Build(new LiveSnapshot
        {
            Fps = 45, FrameTimeMs = 22.2f, Low1Fps = 25,
            CpuLoad = 50, CpuTemp = 96,
            GpuLoad = 99, GpuTemp = 70, GpuHotSpot = 100,
            VramUsedMb = 7900, VramTotalMb = 8192,
        }, connected: true, stale: false, [.. OverlayConfig.DefaultMetrics, "gpu.hotspot"]);

        Assert.Equal(["FPS", "CPU", "GPU", "VRAM", "GPU"], rows.Select(r => r.Label));
        Assert.Equal(OverlaySeverity.Warn, rows[0].Cells[0].Severity);        // 45 FPS
        Assert.Equal(OverlaySeverity.Critical, rows[0].Cells[2].Severity);    // 1% low 25
        Assert.Contains(rows[1].Cells, c => c.Text == "96°C" && c.Severity == OverlaySeverity.Critical);
        Assert.Contains(rows[4].Cells, c => c.Text == "hot 100°C" && c.Severity == OverlaySeverity.Warn);
        Assert.Equal(OverlaySeverity.Critical, rows[3].Cells[0].Severity);    // VRAM 96%
        Assert.Equal("7.7 / 8 GB", rows[3].Cells[0].Text);
    }

    [Fact]
    public void Hotspot_is_opt_in()
    {
        var rows = OverlayLayout.Build(new LiveSnapshot { GpuTemp = 70, GpuHotSpot = 80 }, true, false);
        Assert.DoesNotContain(rows[0].Cells, c => c.Text.StartsWith("hot"));
    }

    [Fact]
    public void Follows_metric_order_and_groups_neighbours()
    {
        var s = new LiveSnapshot { Fps = 120, CpuLoad = 40, CpuTemp = 70, GpuLoad = 90 };
        var rows = OverlayLayout.Build(s, true, false, ["gpu.load", "cpu.temp", "fps", "cpu.load", "nonsense"]);
        Assert.Equal(["GPU", "CPU", "FPS", "CPU"], rows.Select(r => r.Label));
        Assert.Equal(["70°C"], rows[1].Cells.Select(c => c.Text));

        rows = OverlayLayout.Build(s, true, false, ["cpu.load", "cpu.temp", "fps"]);
        Assert.Equal(["CPU", "FPS"], rows.Select(r => r.Label));
        Assert.Equal(["40%", "70°C"], rows[0].Cells.Select(c => c.Text));
    }

    [Fact]
    public void Missing_values_drop_the_row_and_time_uses_local_clock()
    {
        var rows = OverlayLayout.Build(new LiveSnapshot { CpuLoad = 10 }, true, false, ["fps", "cpu.load", "time"], new DateTime(2026, 12, 13, 23, 5, 0));
        Assert.Equal(["CPU", "TIME"], rows.Select(r => r.Label));
        Assert.Equal("23:05", rows[1].Cells[0].Text);
    }
}

public class FpsHoldTests
{
    private static readonly DateTime T = new(2026, 12, 13, 23, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Keeps_last_good_fps_through_short_gaps_and_zeros()
    {
        var hold = new FpsHold();
        Assert.Equal(92, hold.Apply(new LiveSnapshot { Fps = 92, Low1Fps = 80, CpuLoad = 1 }, T).Fps);

        var gap = hold.Apply(new LiveSnapshot { CpuLoad = 2 }, T.AddSeconds(1));
        Assert.Equal(92, gap.Fps);
        Assert.Equal(80, gap.Low1Fps);
        Assert.Equal(2, gap.CpuLoad); // остальное свежее

        Assert.Equal(92, hold.Apply(new LiveSnapshot { Fps = 0, FrameTimeMs = 0 }, T.AddSeconds(2)).Fps);
        Assert.Equal(95, hold.Apply(new LiveSnapshot { Fps = 95 }, T.AddSeconds(3)).Fps);
    }

    [Fact]
    public void Lets_fps_go_after_hold_and_never_shows_bare_zero()
    {
        var hold = new FpsHold();
        hold.Apply(new LiveSnapshot { Fps = 92 }, T);
        Assert.Null(hold.Apply(new LiveSnapshot(), T.AddSeconds(5)).Fps);
        Assert.Null(hold.Apply(new LiveSnapshot { Fps = 0, FrameTimeMs = 0 }, T.AddSeconds(6)).Fps);
    }
}

public class OverlayConfigTests
{
    [Fact]
    public void Round_trips_through_file_with_string_enums()
    {
        var path = Path.Combine(Path.GetTempPath(), "fiftycal-overlay-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var cfg = new OverlayConfig
            {
                Layout = OverlayLayoutMode.Line, Position = OverlayPosition.TopRight, StretchLine = true,
                Metrics = ["fps", "low1", "cpu.load"], Theme = OverlayConfig.CustomTheme,
                CustomColors = OverlayConfig.Themes["Neon"] with { Label = "#123456" },
            };
            Assert.True(cfg.Save(path));
            var text = File.ReadAllText(path);
            Assert.Contains("\"Line\"", text);
            Assert.Contains("\"TopRight\"", text);

            var back = OverlayConfig.Load(path);
            Assert.Equal(OverlayLayoutMode.Line, back.Layout);
            Assert.Equal(OverlayPosition.TopRight, back.Position);
            Assert.True(back.StretchLine);
            Assert.Equal(["fps", "low1", "cpu.load"], back.EffectiveMetrics);
            Assert.Equal("#123456", back.Colors.Label);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Broken_file_and_unknown_metrics_fall_back_to_defaults()
    {
        var path = Path.Combine(Path.GetTempPath(), "fiftycal-overlay-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(path, "{ broken");
            Assert.Equal(OverlayConfig.DefaultMetrics, OverlayConfig.Load(path).EffectiveMetrics);
            File.WriteAllText(path, "{ \"Metrics\": [\"nope\"], \"Theme\": \"Unknown\" }");
            var cfg = OverlayConfig.Load(path);
            Assert.Equal(OverlayConfig.DefaultMetrics, cfg.EffectiveMetrics);
            Assert.Equal(OverlayConfig.Themes["Bullet"], cfg.Colors);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Parses_hex_colors()
    {
        Assert.Equal(((byte)255, (byte)106, (byte)26), OverlayConfig.ParseColor("#FF6A1A"));
        Assert.Null(OverlayConfig.ParseColor("orange"));
    }
}

public class LiveFeedPipeTests
{
    [Fact]
    public async Task Client_receives_snapshots_and_reconnects_after_server_restart()
    {
        var pipe = "fiftycal-test-" + Guid.NewGuid().ToString("N")[..8];
        var received = new List<LiveSnapshot>();
        var connections = new List<bool>();
        var gotOne = new SemaphoreSlim(0);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        var client = new LiveFeedClient(pipe);
        var clientTask = client.RunAsync(
            s => { lock (received) received.Add(s); gotOne.Release(); },
            c => { lock (connections) connections.Add(c); },
            cts.Token);

        for (var round = 1; round <= 2; round++)
        {
            await using var server = new LiveFeedServer(pipeName: pipe);
            server.Start();
            await WaitUntil(() => server.HasClients, cts.Token);
            await server.PublishAsync(new LiveSnapshot { CpuLoad = round });
            await gotOne.WaitAsync(cts.Token);
        }

        await WaitUntil(() => { lock (connections) return connections.Count >= 3; }, cts.Token);
        cts.Cancel();
        await clientTask;

        Assert.Equal([1f, 2f], received.Select(s => s.CpuLoad!.Value));
        Assert.Equal([true, false, true], connections.Take(3));
    }

    [Fact]
    public async Task Publish_without_clients_is_a_no_op()
    {
        await using var server = new LiveFeedServer(pipeName: "fiftycal-test-" + Guid.NewGuid().ToString("N")[..8]);
        server.Start();
        Assert.False(server.HasClients);
        await server.PublishAsync(new LiveSnapshot { CpuLoad = 1 });
    }

    private static async Task WaitUntil(Func<bool> condition, CancellationToken ct)
    {
        while (!condition()) await Task.Delay(20, ct);
    }
}
