using System.Runtime.Versioning;
using System.Security.Principal;
using Microsoft.Win32;

namespace FiftyCal.Core.Diagnostics;

/// <summary>
/// What the monitor is allowed / able to read on this machine. Missing pieces mean gaps in the data,
/// which must be stated in logs and reports instead of showing zeros.
/// </summary>
public sealed record SystemCapabilities(bool? IsElevated, bool? PawnIoInstalled)
{
    public const string PawnIoUrl = "https://pawnio.eu";

    public static SystemCapabilities Detect() =>
        OperatingSystem.IsWindows()
            ? new SystemCapabilities(DetectElevated(), DetectPawnIo())
            : new SystemCapabilities(null, null);

    /// <summary>Human-readable list of known data gaps caused by the environment (empty if none).</summary>
    public IReadOnlyList<string> Gaps()
    {
        var gaps = new List<string>();
        if (PawnIoInstalled == false)
            gaps.Add($"PawnIO driver is not installed: LibreHardwareMonitor cannot read CPU temperature, CPU clocks and some motherboard sensors. Install it from {PawnIoUrl} and restart the monitor.");
        if (IsElevated == false)
            gaps.Add("The monitor is not running as administrator: CPU temperature, voltages, SMART and crash dumps in C:\\Windows\\Minidump may be unavailable.");
        gaps.AddRange(DataGaps.Snapshot());
        return gaps;
    }

    [SupportedOSPlatform("windows")]
    private static bool? DetectElevated()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch (Exception) { return null; }
    }

    /// <summary>
    /// GUESS: PawnIO registers a kernel driver service named "PawnIO" and installs PawnIO.sys into System32\drivers.
    /// Either one counts as installed.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static bool? DetectPawnIo()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PawnIO");
            if (key is not null) return true;
            var windir = Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows";
            return File.Exists(Path.Combine(windir, "System32", "drivers", "PawnIO.sys"));
        }
        catch (Exception) { return null; }
    }
}
