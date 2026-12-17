using FiftyCal.Core.Models;
using FiftyCal.Sessions;

namespace FiftyCal.Dashboard.Tests;

/// <summary>Правдоподобные игровые сессии на ноутбуке пользователя: обычные запуски, «горячий» с троттлингом CPU, оборванный.</summary>
internal static class DemoSessions
{
    public static void Write(string root)
    {
        var now = DemoData.Now.AddDays(-4);
        var o = new SessionOptions { DataDirectory = root, FallbackDataDirectory = root };
        var rec = new GameSessionRecorder(o, utcNow: () => now);
        rec.Start();
        var rnd = new Random(7);
        var driver = "32.0.15.6614";
        rec.InventoryProvider = () => new FiftyCal.Core.Inventory.SystemInventory
        {
            Time = now, Windows = "Windows 11 Home 24H2", WindowsBuild = "26100.2605", Cpu = "AMD Ryzen 9 8940HX", RamGb = 32,
            Gpus = [new("NVIDIA GeForce RTX 5070 Laptop GPU", driver, "2024-12-10")], PowerPlan = "Balanced",
            Displays = [new("Built-in (DISPLAY1)", 2560, 1600, 165, true)],
        };

        rec.Network = new DemoNetwork(() => now);

        void Play(string game, int minutes, double fps, double cpuBase, double cpuSwing, double clockAtHot, double vramMb, double gpuLoad = 95)
        {
            for (var i = 0; i < minutes * 60; i++)
            {
                now = now.AddSeconds(1);
                var wave = Math.Sin(i / 90.0);
                var cpuTemp = cpuBase + wave * cpuSwing + rnd.NextDouble() * 2;
                var hot = cpuTemp >= 95;
                var clock = hot ? clockAtHot : 4650 + rnd.NextDouble() * 80;
                var f = fps * (hot ? clockAtHot / 4650 : 1) * (0.92 + rnd.NextDouble() * 0.16);
                var n = (int)f;
                for (var k = 0; k < n; k++)
                {
                    var ft = (i * 7 + k) % 900 == 0 ? 1000 / f * 3.2 : 1000 / f * (0.85 + rnd.NextDouble() * 0.3);
                    rec.OnFrame(game, 4242, ft);
                    rec.OnFrameDetail(game, 4242, new FiftyCal.Core.Abstractions.FrameDetail(ft, ft * (gpuLoad < 80 ? 0.6 : 0.45), ft * gpuLoad / 100,
                        ft * 2.4, k % 12 == 0 ? 2.5 : 0.4, false, 0, "Hardware: Independent Flip"));
                }
                rec.WriteAsync(Sample(now, game, (float)f, (float)cpuTemp, (float)clock, (float)(76 + wave * 4), (float)gpuLoad, (float)vramMb), default)
                    .AsTask().GetAwaiter().GetResult();
            }
            for (var i = 0; i < 25; i++)
            {
                now = now.AddSeconds(1);
                rec.WriteAsync(Sample(now, null, null, 60, 3000, 50, 5, 900), default).AsTask().GetAwaiter().GetResult();
            }
            now = now.AddHours(20);
        }

        Play("Cyberpunk2077.exe", 42, 98, 84, 4, 4650, 6900);
        Play("eldenring.exe", 35, 60, 78, 3, 4650, 5200, gpuLoad: 72);
        Play("Cyberpunk2077.exe", 55, 97, 85, 4, 4650, 7000);
        Play("Cyberpunk2077.exe", 38, 99, 83, 5, 4650, 6950);
        driver = "32.0.15.7216";
        // Последний запуск: CPU упирается в 100 °C, частота падает, FPS ниже, видеопамять почти полная.
        Play("Cyberpunk2077.exe", 47, 96, 93, 7, 3500, 7900);

        // Оборванная сессия (синий экран посреди игры).
        var store = new SessionStore(root);
        var last = store.LoadGame("eldenring.exe")[0];
        var cut = last with
        {
            Id = now.AddHours(-30).UtcDateTime.ToString("yyyyMMdd-HHmmss") + "-eldenring",
            Start = now.AddHours(-30),
            End = now.AddHours(-30).AddMinutes(18),
            DurationSeconds = 18 * 60,
            EndReason = EndReasons.Interrupted,
            Timeline = last.Timeline.Take(36).ToList(),
            Findings = [],
        };
        store.Save(SessionAnalyzer.Analyze(cut, store.LoadGame("eldenring.exe"), o));
    }

    /// <summary>Wi-Fi дома: роутер 3–20 мс с редкими провалами, провайдер +9 мс, сервер игры ~38 мс; Steam качает обновление.</summary>
    private sealed class DemoNetwork(Func<DateTimeOffset> now) : FiftyCal.Core.Network.INetworkQualitySource
    {
        public FiftyCal.Core.Network.NetworkTick? Latest
        {
            get
            {
                var t = now();
                var i = t.ToUnixTimeSeconds();
                var lost = i % 97 is 0 or 1 or 2;
                double? gw = lost ? null : 3 + i % 7 * 2.5;
                return new FiftyCal.Core.Network.NetworkTick
                {
                    Seq = i, Time = t, Connection = "wifi", GameServer = "185.25.182.77",
                    Pings =
                    [
                        new(FiftyCal.Core.Network.PingTargets.Gateway, "192.168.1.1", gw),
                        new(FiftyCal.Core.Network.PingTargets.Isp, "93.184.x.x", gw + 9),
                        new(FiftyCal.Core.Network.PingTargets.GameServer, "185.25.182.77", gw + 35),
                    ],
                    Traffic = [new("Cyberpunk2077.exe", 18, 6), new("steam.exe", i % 600 < 200 ? 3500 : 2, 20), new("Discord.exe", 4, 3)],
                };
            }
        }
    }

    private static MetricSample Sample(DateTimeOffset t, string? game, float? fps, float cpuTemp, float cpuClock, float gpuTemp, float gpuLoad, float vramMb)
    {
        var r = new List<SensorReading>
        {
            new("Cpu", "AMD Ryzen 9 8940HX", "Load", "CPU Total", "/cpu/load/0", game is null ? 8 : 48, "%"),
            new("Cpu", "AMD Ryzen 9 8940HX", "Temperature", "Core (Tctl/Tdie)", "/cpu/temp/0", cpuTemp, "°C"),
            new("Cpu", "AMD Ryzen 9 8940HX", "Clock", "Cores (Average)", "/cpu/clock/avg", cpuClock, "MHz"),
            new("GpuNvidia", "NVIDIA GeForce RTX 5070 Laptop GPU", "Load", "GPU Core", "/gpu/load/0", gpuLoad, "%"),
            new("GpuNvidia", "NVIDIA GeForce RTX 5070 Laptop GPU", "Temperature", "GPU Core", "/gpu/temp/0", gpuTemp, "°C"),
            new("GpuNvidia", "NVIDIA GeForce RTX 5070 Laptop GPU", "Temperature", "GPU Hot Spot", "/gpu/temp/1", gpuTemp + 11, "°C"),
            new("GpuNvidia", "NVIDIA GeForce RTX 5070 Laptop GPU", "Clock", "GPU Core", "/gpu/clock/0", game is null ? 600 : 2280, "MHz"),
            new("GpuNvidia", "NVIDIA GeForce RTX 5070 Laptop GPU", "SmallData", "GPU Memory Used", "/gpu/smalldata/1", vramMb, "MB"),
            new("GpuNvidia", "NVIDIA GeForce RTX 5070 Laptop GPU", "SmallData", "GPU Memory Total", "/gpu/smalldata/2", 8151, "MB"),
            new("Memory", "Generic Memory", "Data", "Memory Used", "/ram/data/0", 19.4f, "GB"),
            new("Memory", "Generic Memory", "Data", "Memory Available", "/ram/data/1", 11.9f, "GB"),
        };
        if (game is not null)
        {
            var id = "/fps/" + game.ToLowerInvariant();
            r.Add(new("Game", game, "Fps", "FPS", id + "/fps", fps, "FPS"));
            r.Add(new("Game", game, "Fps", "FPS 1% low", id + "/low1", fps * 0.72f, "FPS"));
            r.Add(new("Game", game, "Stutter", "Stutters", id + "/stutters", 0, "count"));
        }
        return new MetricSample(t, r);
    }
}
