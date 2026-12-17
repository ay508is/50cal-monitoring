using FiftyCal.Games.Inventory;
using FiftyCal.Games.Library;

namespace FiftyCal.Games.Tests;

public class InventoryReaderTests
{
    private const string Cv = @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion";
    private const string Display = @"HKLM\SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
    private const string Power = @"HKLM\SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes";

    private static MemoryRegistry Registry() => new MemoryRegistry()
        .Set(Cv, "ProductName", "Windows 10 Home")
        .Set(Cv, "DisplayVersion", "24H2")
        .Set(Cv, "CurrentBuildNumber", "26100")
        .Set(Cv, "UBR", 2605)
        .Set(Display + @"\0000", "DriverDesc", "NVIDIA GeForce RTX 5070 Laptop GPU")
        .Set(Display + @"\0000", "DriverVersion", "32.0.15.6614")
        .Set(Display + @"\0000", "DriverDate", "12-10-2024")
        .Set(Display + @"\0001", "DriverDesc", "AMD Radeon(TM) 610M")
        .Set(Display + @"\0001", "DriverVersion", "31.0.21921.1000")
        .Set(Display + @"\0002", "DriverDesc", "Microsoft Basic Display Adapter")
        .Set(Display + @"\0002", "DriverVersion", "10.0.26100.1")
        .Set(Display + @"\Properties", "x", "y")
        .Set(@"HKLM\HARDWARE\DESCRIPTION\System\BIOS", "SystemManufacturer", "LENOVO")
        .Set(@"HKLM\HARDWARE\DESCRIPTION\System\BIOS", "SystemProductName", "83DG")
        .Set(@"HKLM\HARDWARE\DESCRIPTION\System\BIOS", "SystemFamily", "Legion 5 16IRX9")
        .Set(@"HKLM\HARDWARE\DESCRIPTION\System\BIOS", "BIOSVersion", "N1CN38WW")
        .Set(@"HKLM\HARDWARE\DESCRIPTION\System\BIOS", "BIOSReleaseDate", "03/01/2025")
        .Set(@"HKLM\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", "AMD Ryzen 9 8940HX with Radeon Graphics      ")
        .Set(Power, "ActivePowerScheme", "381b4222-f694-41f0-9685-ff5bb260df2e")
        .Set(Power, "ActiveOverlayAcPowerScheme", "ded574b5-45a0-4f42-8737-46345c09c238");

    [Fact]
    public void Reads_windows_drivers_bios_and_power_plan()
    {
        var inv = InventoryReader.Read(Registry(), DateTimeOffset.UnixEpoch);
        Assert.Equal("Windows 11 Home 24H2", inv.Windows);
        Assert.Equal("26100.2605", inv.WindowsBuild);
        Assert.Equal(["NVIDIA GeForce RTX 5070 Laptop GPU", "AMD Radeon(TM) 610M"], inv.Gpus.Select(g => g.Name));
        Assert.Equal("2024-12-10", inv.Gpus[0].Date);
        Assert.Equal("566.14", inv.Gpus[0].Display);
        Assert.Equal("LENOVO 83DG Legion 5 16IRX9", inv.Model);
        Assert.Equal("N1CN38WW (2025-03-01)", inv.Bios);
        Assert.Equal("AMD Ryzen 9 8940HX with Radeon Graphics", inv.Cpu);
        Assert.Equal("Balanced, power mode on AC: Best performance", inv.PowerPlan);
    }

    [Theory]
    [InlineData("@%SystemRoot%\\system32\\powrprof.dll,-14,Balanced", "Balanced")]
    [InlineData("@%SystemRoot%\\system32\\powrprof.dll,-14", null)]
    [InlineData("Lenovo Gaming Plan", "Lenovo Gaming Plan")]
    public void Power_plan_friendly_names(string raw, string? expected) => Assert.Equal(expected, InventoryReader.FriendlyName(raw));

    [Fact]
    public void Custom_plan_name_comes_from_its_key()
    {
        var reg = Registry().Set(Power, "ActivePowerScheme", "11111111-2222-3333-4444-555555555555")
            .Set(Power + @"\11111111-2222-3333-4444-555555555555", "FriendlyName", "@C:\\x.dll,-1,Legion Performance")
            .Set(Power, "ActiveOverlayAcPowerScheme", "00000000-0000-0000-0000-000000000000");
        Assert.Equal("Legion Performance, power mode on AC: Balanced", InventoryReader.PowerPlan(reg));
    }

    [Fact]
    public void Steam_build_id_of_a_running_exe()
    {
        using var t = new TempDir();
        t.Make(@"Steam\steamapps\appmanifest_1091500.acf", "\"AppState\"\n{\n \"appid\" \"1091500\"\n \"installdir\" \"Cyberpunk 2077\"\n \"buildid\" \"16749876\"\n}\n");
        var exe = t.Make(@"Steam\steamapps\common\Cyberpunk 2077\bin\x64\Cyberpunk2077.exe", "MZ");
        var v = GameVersionReader.Read(exe)!;
        Assert.Equal("Cyberpunk2077.exe", v.Exe);
        Assert.Equal("Steam", v.Launcher);
        Assert.Equal("16749876", v.BuildId);
        Assert.NotNull(v.ExeModified);

        var other = t.Make(@"Games\Other\other.exe", "MZ");
        Assert.Null(GameVersionReader.Read(other)!.BuildId);
        Assert.Null(GameVersionReader.Read(t.Path("missing.exe")));
    }
}
