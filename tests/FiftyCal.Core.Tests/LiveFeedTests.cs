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
        }, connected: true, stale: false);

        Assert.Equal(["FPS", "CPU", "GPU", "VRAM"], rows.Select(r => r.Label));
        Assert.Equal(OverlaySeverity.Warn, rows[0].Cells[0].Severity);        // 45 FPS
        Assert.Equal(OverlaySeverity.Critical, rows[0].Cells[2].Severity);    // 1% low 25
        Assert.Contains(rows[1].Cells, c => c.Text == "96°C" && c.Severity == OverlaySeverity.Critical);
        Assert.Contains(rows[2].Cells, c => c.Text == "hot 100°C" && c.Severity == OverlaySeverity.Warn);
        Assert.Equal(OverlaySeverity.Critical, rows[3].Cells[0].Severity);    // VRAM 96%
        Assert.Equal("7.7 / 8 GB", rows[3].Cells[0].Text);
    }

    [Fact]
    public void Normal_hotspot_is_hidden()
    {
        var rows = OverlayLayout.Build(new LiveSnapshot { GpuTemp = 70, GpuHotSpot = 80 }, true, false);
        Assert.DoesNotContain(rows[0].Cells, c => c.Text.StartsWith("hot"));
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
