using FiftyCal.BlackBox.Events;
using FiftyCal.Health;
using FiftyCal.Sessions;

namespace FiftyCal.Health.Tests;

public sealed class HealthTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fiftycal-health-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);

    private sealed class FakeEvents(params SystemEvent[] events) : IEventSource
    {
        public int Calls;
        public IReadOnlyList<SystemEvent> Query(DateTimeOffset from, DateTimeOffset to)
        {
            Calls++;
            return events.Where(e => e.Time >= from && e.Time <= to).ToList();
        }
    }

    private static SystemEvent Ev(DateTimeOffset t, string provider, int id, string level, params (string K, string V)[] data) =>
        new(t, "System", provider, id, level, null, data.ToDictionary(x => x.K, x => x.V));

    private static GameSession S(int daysAgo, double cpuTemp, double cpuPower, double fps = 80, double battery = 0, string plan = "Balanced", string game = "Game.exe") => new()
    {
        Id = $"s{daysAgo}-{game}-{battery}", Game = game, Start = Now.AddDays(-daysAgo), DurationSeconds = 1800, EndReason = EndReasons.GameClosed,
        Frames = new FrameSummary { AvgFps = fps, Low1Fps = fps * 0.7 },
        Hardware = new HardwareSummary
        {
            CpuTemp = new Stat(50, cpuTemp, cpuTemp + 8, 1800), CpuPowerW = new Stat(20, cpuPower, cpuPower + 10, 1800),
            GpuTemp = new Stat(50, 70, 76, 1800), GpuPowerW = new Stat(50, 90, 100, 1800), OnBatteryShare = battery,
        },
        Inventory = new FiftyCal.Core.Inventory.SystemInventory { PowerPlan = plan },
    };

    [Fact]
    public void Index_is_incremental_and_health_finds_cooling_errors_and_power_modes()
    {
        var sessions = Path.Combine(_dir, "sessions");
        var store = new SessionStore(sessions);
        // Same power band (~45 W): early runs at 80 °C, recent at 88 °C.
        foreach (var d in new[] { 90, 85, 80, 75, 70 }) store.Save(S(d, 80, 45));
        foreach (var d in new[] { 10, 8, 6, 4, 2 }) store.Save(S(d, 88, 46));
        // Laptop: battery runs are slower.
        foreach (var d in new[] { 9, 7, 5 }) store.Save(S(d, 75, 25, fps: 55, battery: 1, game: "Other.exe"));
        foreach (var d in new[] { 3, 1 }) store.Save(S(d, 85, 45, fps: 80, game: "Other.exe"));

        var events = new FakeEvents(
            Ev(Now.AddDays(-3), "Microsoft-Windows-WHEA-Logger", 19, "Warning", ("ErrorSource", "Machine Check Exception")),
            Ev(Now.AddDays(-2), "Microsoft-Windows-WHEA-Logger", 19, "Warning", ("ErrorSource", "Machine Check Exception")),
            Ev(Now.AddDays(-1), "Display", 4101, "Warning", ("param1", "nvlddmkm")),
            Ev(Now.AddDays(-200), "Display", 4101, "Warning"));

        using var db = HistoryDb.Open(Path.Combine(_dir, "history.db"));
        var r1 = new HistoryIndexer(db).Sync([sessions], null, events, Now);
        Assert.Equal(15, r1.Sessions);
        Assert.Equal(3, r1.Events); // the 200-day-old one is outside the first look-back
        var r2 = new HistoryIndexer(db).Sync([sessions], null, events, Now.AddMinutes(1));
        Assert.Equal(0, r2.Sessions);
        Assert.Equal(15, db.Sessions().Count);
        Assert.Equal(3, db.Events(Now.AddDays(-90)).Count); // re-reading the overlap does not duplicate

        db.Add(new DiskRow(Now.AddDays(-40), "Samsung 990 PRO", 97, 45));
        db.Add(new DiskRow(Now, "Samsung 990 PRO", 90, 72));

        var h = PcHealthAnalyzer.Analyze(db, Now);
        Assert.NotNull(h.CpuCooling);
        Assert.Equal(8, h.CpuCooling!.DeltaC);
        var codes = h.Findings.Select(f => f.Code).ToList();
        Assert.Contains("cooling-worse-cpu", codes);
        Assert.Contains("whea-corrected", codes);
        Assert.Contains("ssd-wearing-fast", codes);
        Assert.Contains("ssd-hot", codes);
        Assert.DoesNotContain("gpu-resets", codes); // one TDR in 30 days is not a pattern
        var mode = h.Findings.Single(f => f.Code == "power-mode-fps");
        Assert.Contains("от сети · Balanced", mode.TextRu);
        Assert.Contains("від мережі · Balanced", mode.TextUk);
        Assert.Contains("45%", mode.TextRu);
        Assert.Equal(12, h.Weeks.Count);
        Assert.Equal(2, h.Weeks.Sum(w => w.WheaCorrected));
    }

    [Fact]
    public void Damaged_index_is_rebuilt()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "history.db");
        File.WriteAllText(path, "not a database at all, just text that is long enough to look like a header......");
        using var db = HistoryDb.Open(path);
        Assert.Empty(db.Sessions());
    }

    [Fact]
    public void Too_little_data_gives_no_trend()
    {
        using var db = HistoryDb.Open(":memory:");
        db.Upsert(HistoryIndexer.ToRow(S(3, 80, 45)));
        var h = PcHealthAnalyzer.Analyze(db, Now);
        Assert.Null(h.CpuCooling);
        Assert.Empty(h.Findings);
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }
}
