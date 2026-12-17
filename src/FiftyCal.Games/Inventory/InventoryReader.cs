using System.Diagnostics;
using System.Globalization;
using FiftyCal.Core.Inventory;
using FiftyCal.Games.Library;

namespace FiftyCal.Games.Inventory;

/// <summary>
/// Reads the system inventory from the registry only (no WMI: it is slow and sometimes hangs on broken systems).
/// Displays come from the file the overlay / Bullet Monitor write in the user's session (a service sees no displays).
/// Never throws; unknown parts stay null.
/// </summary>
public static class InventoryReader
{
    private const string CurrentVersion = @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion";
    private const string DisplayClass = @"HKLM\SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
    private const string Bios = @"HKLM\HARDWARE\DESCRIPTION\System\BIOS";
    private const string Cpu0 = @"HKLM\HARDWARE\DESCRIPTION\System\CentralProcessor\0";
    private const string PowerSchemes = @"HKLM\SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes";

    private static readonly Dictionary<string, string> KnownPlans = new(StringComparer.OrdinalIgnoreCase)
    {
        ["381b4222-f694-41f0-9685-ff5bb260df2e"] = "Balanced",
        ["8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c"] = "High performance",
        ["a1841308-3541-4fab-bc81-f71556f20b4a"] = "Power saver",
        ["e9a42b02-d5df-448d-aa00-03f14749eb61"] = "Ultimate Performance",
    };

    /// <summary>Windows 10/11 "power mode" slider (an overlay on top of the plan).</summary>
    private static readonly Dictionary<string, string> PowerModes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ded574b5-45a0-4f42-8737-46345c09c238"] = "Best performance",
        ["961cc777-2547-4f9d-8174-7d86181b8a7a"] = "Best power efficiency",
        ["3af9b8d9-7c97-431d-ad78-34a8bfea439f"] = "Better battery",
        ["00000000-0000-0000-0000-000000000000"] = "Balanced",
    };

    public static SystemInventory Read(IRegistryReader reg, DateTimeOffset now, IReadOnlyList<DisplayMode>? displays = null) => new()
    {
        Time = now,
        Windows = WindowsName(reg),
        WindowsBuild = WindowsBuild(reg),
        Cpu = reg.Value(Cpu0, "ProcessorNameString")?.Trim(),
        RamGb = Ram(),
        Gpus = Gpus(reg),
        Model = Model(reg),
        Bios = BiosText(reg),
        PowerPlan = PowerPlan(reg),
        Displays = displays?.ToList() ?? [],
    };

    internal static string? WindowsName(IRegistryReader reg)
    {
        var product = reg.Value(CurrentVersion, "ProductName");
        if (product is null) return null;
        // Windows 11 still says "Windows 10" in ProductName; the build number tells them apart.
        if (int.TryParse(reg.Value(CurrentVersion, "CurrentBuildNumber") ?? reg.Value(CurrentVersion, "CurrentBuild"), out var build) && build >= 22000)
            product = product.Replace("Windows 10", "Windows 11", StringComparison.Ordinal);
        var display = reg.Value(CurrentVersion, "DisplayVersion") ?? reg.Value(CurrentVersion, "ReleaseId");
        return display is null ? product : $"{product} {display}";
    }

    internal static string? WindowsBuild(IRegistryReader reg)
    {
        var build = reg.Value(CurrentVersion, "CurrentBuildNumber") ?? reg.Value(CurrentVersion, "CurrentBuild");
        if (build is null) return null;
        return reg.Value(CurrentVersion, "UBR") is { } ubr ? $"{build}.{ubr}" : build;
    }

    internal static List<GpuDriver> Gpus(IRegistryReader reg)
    {
        var list = new List<GpuDriver>();
        foreach (var sub in reg.SubKeys(DisplayClass).Where(s => s.Length == 4 && s.All(char.IsAsciiDigit)).Order())
        {
            var key = DisplayClass + "\\" + sub;
            var name = reg.Value(key, "DriverDesc");
            var version = reg.Value(key, "DriverVersion");
            if (name is null || version is null) continue;
            if (name.Contains("Basic Display", StringComparison.OrdinalIgnoreCase) || name.Contains("Remote Display", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Indirect Display", StringComparison.OrdinalIgnoreCase) || name.Contains("Virtual", StringComparison.OrdinalIgnoreCase)) continue;
            if (list.Any(g => g.Name == name && g.Version == version)) continue;
            list.Add(new GpuDriver(name, version, DriverDate(reg.Value(key, "DriverDate"))));
        }
        return list;
    }

    /// <summary>Registry "12-10-2024" (M-d-yyyy) → "2024-12-10".</summary>
    internal static string? DriverDate(string? raw) =>
        raw is not null && DateTime.TryParseExact(raw, ["M-d-yyyy", "MM-dd-yyyy", "M/d/yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : raw;

    private static string? Model(IRegistryReader reg)
    {
        var parts = new[] { reg.Value(Bios, "SystemManufacturer"), reg.Value(Bios, "SystemProductName"), reg.Value(Bios, "SystemFamily") }
            .Select(p => p?.Trim()).Where(p => !string.IsNullOrEmpty(p) && !p.Contains("To be filled", StringComparison.OrdinalIgnoreCase)).Distinct().ToList();
        return parts.Count == 0 ? null : string.Join(" ", parts);
    }

    private static string? BiosText(IRegistryReader reg)
    {
        var version = reg.Value(Bios, "BIOSVersion")?.Trim();
        if (version is null) return null;
        var date = reg.Value(Bios, "BIOSReleaseDate");
        if (date is not null && DateTime.TryParseExact(date, ["MM/dd/yyyy", "M/d/yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            date = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return date is null ? version : $"{version} ({date})";
    }

    internal static string? PowerPlan(IRegistryReader reg)
    {
        if (reg.Value(PowerSchemes, "ActivePowerScheme") is not { } guid) return null;
        var name = KnownPlans.GetValueOrDefault(guid) ?? FriendlyName(reg.Value(PowerSchemes + "\\" + guid, "FriendlyName")) ?? guid;
        var mode = reg.Value(PowerSchemes, "ActiveOverlayAcPowerScheme") is { } ac && PowerModes.TryGetValue(ac, out var m) ? m : null;
        return mode is null || mode == "Balanced" && name == "Balanced" ? name : $"{name}, power mode on AC: {mode}";
    }

    /// <summary>"@%SystemRoot%\system32\powrprof.dll,-14,Balanced" → "Balanced"; plain names stay.</summary>
    internal static string? FriendlyName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (!raw.StartsWith('@')) return raw;
        var i = raw.LastIndexOf(',');
        return i > 0 && i < raw.Length - 1 && !raw[(i + 1)..].StartsWith('-') ? raw[(i + 1)..] : null;
    }

    private static double? Ram()
    {
        var bytes = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        return bytes > 0 ? Math.Round(bytes / 1024.0 / 1024 / 1024) : null;
    }
}

/// <summary>Version of a running game's exe, plus the Steam build id when the game lives in a Steam library.</summary>
public static class GameVersionReader
{
    public static GameVersion? Read(string exePath)
    {
        try
        {
            if (!File.Exists(exePath)) return null;
            string? version = null;
            try
            {
                var info = FileVersionInfo.GetVersionInfo(exePath);
                version = Clean(info.ProductVersion) ?? Clean(info.FileVersion);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            var (launcher, build) = SteamBuild(exePath);
            return new GameVersion
            {
                Exe = Path.GetFileName(exePath),
                FileVersion = version,
                Launcher = launcher,
                BuildId = build,
                ExeModified = new DateTimeOffset(File.GetLastWriteTimeUtc(exePath), TimeSpan.Zero),
            };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    private static string? Clean(string? v)
    {
        v = v?.Trim();
        return string.IsNullOrEmpty(v) || v is "1.0.0.0" or "0.0.0.0" or "1.0.0.1" ? null : v;
    }

    /// <summary>…\steamapps\common\&lt;folder&gt;\…\game.exe → buildid from …\steamapps\appmanifest_*.acf with that installdir.</summary>
    internal static (string? Launcher, string? Build) SteamBuild(string exePath)
    {
        var dir = new DirectoryInfo(Path.GetDirectoryName(exePath)!);
        while (dir?.Parent is { } parent)
        {
            if (parent.Name.Equals("common", StringComparison.OrdinalIgnoreCase) && parent.Parent is { } apps && apps.Name.Equals("steamapps", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var acf in Directory.EnumerateFiles(apps.FullName, "appmanifest_*.acf"))
                {
                    var state = VdfNode.TryLoad(acf)?.Child("AppState");
                    if (state?["installdir"] is { } folder && folder.Equals(dir.Name, StringComparison.OrdinalIgnoreCase))
                        return ("Steam", state["buildid"]);
                }
                return ("Steam", null);
            }
            dir = parent;
        }
        return (null, null);
    }
}
