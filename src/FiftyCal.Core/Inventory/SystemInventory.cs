using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FiftyCal.Core.Inventory;

/// <summary>
/// What the PC was made of and how it was set up at one moment: versions that commonly change performance
/// (Windows build, GPU driver, BIOS), the power plan and the displays. Saved with every game session and whenever it
/// changes (inventory history), so a slowdown or a crash can be matched with "what changed".
/// </summary>
public sealed record SystemInventory
{
    public DateTimeOffset Time { get; init; }
    /// <summary>"Windows 11 Pro 24H2".</summary>
    public string? Windows { get; init; }
    /// <summary>Build with the update revision, "26100.2605": changes with every cumulative update.</summary>
    public string? WindowsBuild { get; init; }
    public string? Cpu { get; init; }
    public double? RamGb { get; init; }
    public List<GpuDriver> Gpus { get; init; } = [];
    /// <summary>"LENOVO 83DG" (manufacturer + model).</summary>
    public string? Model { get; init; }
    /// <summary>"N1CN38WW (2025-03-01)".</summary>
    public string? Bios { get; init; }
    /// <summary>Active power plan name ("Balanced", "High performance", vendor plans).</summary>
    public string? PowerPlan { get; init; }
    public List<DisplayMode> Displays { get; init; } = [];

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}

/// <param name="Version">Windows driver version, "32.0.15.6614".</param>
/// <param name="Date">Driver date, "2024-12-10".</param>
public sealed record GpuDriver(string Name, string Version, string? Date)
{
    /// <summary>The version people know: NVIDIA "566.14" (from 32.0.15.6614), otherwise the Windows version.</summary>
    [JsonIgnore]
    public string Display => NvidiaVersion(Name, Version) ?? Version;

    /// <summary>NVIDIA's marketing version: last five digits of the Windows version, "32.0.15.6614" → "566.14".</summary>
    public static string? NvidiaVersion(string name, string version)
    {
        if (!name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)) return null;
        var parts = version.Split('.');
        if (parts.Length != 4) return null;
        var digits = parts[2] + parts[3].PadLeft(4, '0');
        if (digits.Length < 5 || !digits.All(char.IsAsciiDigit)) return null;
        var last = digits[^5..];
        return int.Parse(last[..3], CultureInfo.InvariantCulture) + "." + last[3..];
    }
}

public sealed record DisplayMode(string Name, int Width, int Height, int RefreshHz, bool Primary)
{
    [JsonIgnore]
    public string Text => $"{Width}×{Height} {RefreshHz} Hz";
}

/// <summary>Version of the game's exe and, for Steam games, the build id (changes with every game update).</summary>
public sealed record GameVersion
{
    public string? Exe { get; init; }
    public string? FileVersion { get; init; }
    public string? Launcher { get; init; }
    public string? BuildId { get; init; }
    /// <summary>Last write time of the exe (UTC): changes when the game is patched even if the version string does not.</summary>
    public DateTimeOffset? ExeModified { get; init; }

    [JsonIgnore]
    public string Text => string.Join(", ", new[]
    {
        FileVersion is null ? null : "version " + FileVersion,
        BuildId is null ? null : $"{Launcher ?? "build"} build {BuildId}",
        ExeModified is { } m ? "exe " + m.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null,
    }.Where(x => x is not null));
}
