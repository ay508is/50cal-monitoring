using FiftyCal.BlackBox.Events;
using FiftyCal.Core.Latency;
using FiftyCal.Dashboard.Services;
using FiftyCal.Dashboard.ViewModels;
using FiftyCal.Health;
using FiftyCal.Sessions;

namespace FiftyCal.Dashboard.Tests;

/// <summary>Демо для страницы «Здоровье ПК»: полгода сессий (охлаждение хуже при той же мощности, ноутбук на батарее),
/// WHEA и сброс драйвера видеокарты в журнале, SSD, стресс-тест и проверка задержек драйверов.</summary>
internal static class DemoHealth
{
    public static readonly DateTimeOffset Now = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);

    private sealed class FakeEvents(params SystemEvent[] events) : IEventSource
    {
        public IReadOnlyList<SystemEvent> Query(DateTimeOffset from, DateTimeOffset to) => events.Where(e => e.Time >= from && e.Time <= to).ToList();
    }

    private static SystemEvent Ev(int daysAgo, string provider, int id, params (string K, string V)[] data) =>
        new(Now.AddDays(-daysAgo), "System", provider, id, "Warning", null, data.ToDictionary(x => x.K, x => x.V));

    private static GameSession S(int daysAgo, double cpuTemp, double cpuPower, double fps = 80, double battery = 0, string game = "Cyberpunk2077.exe") => new()
    {
        Id = $"h{daysAgo}-{game}-{battery}", Game = game, Start = Now.AddDays(-daysAgo), DurationSeconds = 1800, EndReason = EndReasons.GameClosed,
        Frames = new FrameSummary { AvgFps = fps, Low1Fps = fps * 0.7 },
        FramePacing = new FramePacing { GpuLimitedShare = game.StartsWith("Cyber") ? 0.82 : 0.35, CpuLimitedShare = game.StartsWith("Cyber") ? 0.05 : 0.3 },
        Hardware = new HardwareSummary
        {
            CpuTemp = new Stat(50, cpuTemp, cpuTemp + 8, 1800), CpuPowerW = new Stat(20, cpuPower, cpuPower + 10, 1800),
            GpuTemp = new Stat(50, 70, 76, 1800), GpuPowerW = new Stat(50, 90, 100, 1800), OnBatteryShare = battery,
            RamUsedGb = new Stat(9, 12, daysAgo < 10 ? 15.4 : 12, 1800), RamTotalGb = 16,
        },
        Inventory = new FiftyCal.Core.Inventory.SystemInventory
        {
            PowerPlan = "Balanced", Cpu = "AMD Ryzen 9 8940HX", RamGb = 16, Windows = "Windows 11 Home 24H2", WindowsBuild = "26100.2605",
            Gpus = [new("NVIDIA GeForce RTX 5070 Laptop GPU", "32.0.15.7216", "2025-02-01")],
        },
    };

    public static DriverLatencyReport Latency => new()
    {
        Start = Now.AddMinutes(-5), Seconds = 20, Game = "Cyberpunk2077.exe",
        Drivers =
        [
            new() { Driver = "Netwtw10.sys", Dpcs = 4210, Isrs = 0, TotalMs = 96.4, MaxMs = 2.84, Over05Ms = 37, Over2Ms = 3 },
            new() { Driver = "nvlddmkm.sys", Dpcs = 18800, Isrs = 9100, TotalMs = 141.2, MaxMs = 0.41, Over05Ms = 0 },
            new() { Driver = "ndis.sys", Dpcs = 2900, Isrs = 0, TotalMs = 12.7, MaxMs = 0.12 },
            new() { Driver = "storport.sys", Dpcs = 1800, Isrs = 1800, TotalMs = 9.3, MaxMs = 0.09 },
        ],
    };

    public static HealthViewModel Create(string dir, List<string>? toasts = null, Func<int, Task<DriverLatencyReport>>? run = null, bool withLatest = false)
    {
        var sessions = Path.Combine(dir, "sessions");
        var store = new SessionStore(sessions);
        foreach (var d in new[] { 120, 110, 100, 90, 85 }) store.Save(S(d, 80, 45));
        foreach (var d in new[] { 12, 10, 8, 6, 4, 2 }) store.Save(S(d, 88, 46));
        foreach (var d in new[] { 9, 7, 5 }) store.Save(S(d, 75, 25, fps: 52, battery: 1, game: "eldenring.exe"));
        foreach (var d in new[] { 3, 1 }) store.Save(S(d, 85, 45, fps: 78, game: "eldenring.exe"));

        var db = Path.Combine(dir, "history.db");
        using (var h = HistoryDb.Open(db))
        {
            h.Add(new DiskRow(Now.AddDays(-40), "Samsung 990 PRO 2TB", 97, 45));
            h.Add(new DiskRow(Now.AddDays(-1), "Samsung 990 PRO 2TB", 91, 71));
            h.Upsert(new StressRow { Id = "stress-1", Start = Now.AddDays(-20), Plan = "CPU + GPU, 15 min", Verdict = "Stable", CpuTempMax = 96, GpuTempMax = 82 });
        }
        var events = new FakeEvents(
            Ev(6, "Microsoft-Windows-WHEA-Logger", 19, ("ErrorSource", "Machine Check Exception")),
            Ev(3, "Microsoft-Windows-WHEA-Logger", 19, ("ErrorSource", "Machine Check Exception")),
            Ev(2, "Display", 4101, ("param1", "nvlddmkm")));
        return new HealthViewModel(t => toasts?.Add(t), new SessionScanner([sessions]), db, () => events, Path.Combine(dir, "stress"),
            run ?? (_ => Task.FromResult(Latency)), () => withLatest ? Latency : null, () => Now);
    }
}
