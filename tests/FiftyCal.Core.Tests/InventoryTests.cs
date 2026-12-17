using FiftyCal.Core.Inventory;

namespace FiftyCal.Core.Tests;

public sealed class InventoryTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fiftycal-inv-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTimeOffset T0 = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);

    internal static SystemInventory Inv(string driver = "32.0.15.6614", string build = "26100.2605", string plan = "Balanced", int hz = 165) => new()
    {
        Time = T0,
        Windows = "Windows 11 Home 24H2",
        WindowsBuild = build,
        Cpu = "AMD Ryzen 9 8940HX",
        RamGb = 32,
        Gpus = [new GpuDriver("NVIDIA GeForce RTX 5070 Laptop GPU", driver, "2024-12-10"), new GpuDriver("AMD Radeon(TM) 610M", "31.0.21921.1000", "2024-05-01")],
        Bios = "N1CN38WW (2025-03-01)",
        PowerPlan = plan,
        Displays = [new DisplayMode("Built-in (DISPLAY1)", 2560, 1600, hz, true)],
    };

    [Theory]
    [InlineData("NVIDIA GeForce RTX 5070", "32.0.15.6614", "566.14")]
    [InlineData("NVIDIA GeForce RTX 4060", "32.0.15.7216", "572.16")]
    [InlineData("NVIDIA GeForce GTX 1060", "31.0.15.3699", "536.99")]
    [InlineData("AMD Radeon RX 7800 XT", "32.0.12011.1036", null)]
    public void Nvidia_marketing_version(string name, string version, string? expected) =>
        Assert.Equal(expected, GpuDriver.NvidiaVersion(name, version));

    [Fact]
    public void Diff_lists_what_changed_and_ignores_unknowns()
    {
        Assert.Empty(InventoryDiff.Compare(Inv(), Inv()));
        Assert.Empty(InventoryDiff.Compare(null, Inv()));
        var changes = InventoryDiff.Compare(Inv(), Inv(driver: "32.0.15.7216", build: "26100.2894", plan: "High performance", hz: 60));
        Assert.Equal(["windows", "gpu-driver", "power-plan", "display"], changes.Select(c => c.Kind));
        Assert.Equal("GPU driver (NVIDIA GeForce RTX 5070 Laptop GPU): 566.14 (2024-12-10) → 572.16 (2024-12-10)", changes[1].Text);
        Assert.Equal("2560×1600 60 Hz", changes[3].After);
        Assert.Empty(InventoryDiff.Compare(Inv(), Inv() with { PowerPlan = null }));
    }

    [Fact]
    public void Game_version_change_by_version_build_or_exe_time()
    {
        var a = new GameVersion { Exe = "Game.exe", FileVersion = "1.0.2", Launcher = "Steam", BuildId = "100", ExeModified = T0 };
        Assert.Empty(InventoryDiff.Compare(a, a));
        Assert.Single(InventoryDiff.Compare(a, a with { BuildId = "101" }));
        Assert.Single(InventoryDiff.Compare(a, a with { ExeModified = T0.AddDays(1) }));
        Assert.Equal("version 1.0.2, Steam build 100, exe 2026-12-17", a.Text);
    }

    [Fact]
    public void History_records_changes_once_and_reads_by_time()
    {
        var h = new InventoryHistory(_dir);
        Assert.Empty(h.Record(Inv()));                     // first run: baseline, nothing to compare
        Assert.Empty(h.Record(Inv() with { Time = T0.AddHours(1) }));
        var changes = h.Record(Inv(driver: "32.0.15.7216") with { Time = T0.AddDays(2) });
        Assert.Equal("gpu-driver", Assert.Single(changes).Kind);
        Assert.Empty(h.Record(Inv(driver: "32.0.15.7216") with { Time = T0.AddDays(3) }));

        File.AppendAllText(Path.Combine(_dir, InventoryHistory.HistoryFile), "not json\n");
        var all = h.ReadAll();
        Assert.Equal(T0.AddDays(2), Assert.Single(all).Time);
        Assert.Empty(h.Read(T0.AddDays(3), T0.AddDays(10)));
        Assert.Equal("32.0.15.7216", h.LoadCurrent()!.Gpus[0].Version);
    }

    [Fact]
    public void Display_file_newest_wins()
    {
        Directory.CreateDirectory(_dir);
        var a = Path.Combine(_dir, "a.json");
        var b = Path.Combine(_dir, "b.json");
        File.WriteAllText(a, System.Text.Json.JsonSerializer.Serialize(new DisplayProbe.DisplayFile(T0, [new DisplayMode("X", 1920, 1080, 60, true)]), SystemInventory.Json));
        File.WriteAllText(b, System.Text.Json.JsonSerializer.Serialize(new DisplayProbe.DisplayFile(T0.AddHours(1), [new DisplayMode("Y", 2560, 1440, 144, true)]), SystemInventory.Json));
        Assert.Equal("Y", Assert.Single(DisplayProbe.LoadNewest([a, b, Path.Combine(_dir, "missing.json")])).Name);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }
}
