namespace FiftyCal.BlackBox.Events;

/// <summary>Which Windows events the black box looks at, and how they are classified.</summary>
public static class EventCatalog
{
    /// <summary>A query: provider in a log, optional list of event IDs (empty = all IDs from this provider).</summary>
    public sealed record Query(string Log, string Provider, params int[] EventIds);

    public static readonly IReadOnlyList<Query> Queries = new Query[]
    {
        // System log
        new("System", "Microsoft-Windows-Kernel-Power", 41, 105),
        new("System", "Microsoft-Windows-WER-SystemErrorReporting", 1001),
        new("System", "EventLog", 6008),
        new("System", "User32", 1074),
        new("System", "Microsoft-Windows-Kernel-General", 13),
        new("System", "Microsoft-Windows-WHEA-Logger"),
        new("System", "Display", 4101),
        // GUESS: these driver providers log TDR-related errors (e.g. nvlddmkm 13/14/153). Taken at all IDs, Error level only is relevant.
        new("System", "nvlddmkm"),
        new("System", "amdkmdag"),
        new("System", "amdwddmg"),
        // Storage: disk 7 (bad block), 51 (paging error), 153 (IO retried); Ntfs 55/98; controller resets (storahci/stornvme 129).
        new("System", "disk", 7, 51, 153),
        new("System", "Ntfs", 55, 98),
        new("System", "Microsoft-Windows-Ntfs", 55, 98),
        new("System", "storahci", 129),
        new("System", "stornvme", 11, 129),
        new("System", "Microsoft-Windows-Resource-Exhaustion-Detector", 2004),
        // Application log
        new("Application", "Application Error", 1000),
        new("Application", "Application Hang", 1002),
        new("Application", "Windows Error Reporting", 1001),
        new("Application", ".NET Runtime", 1025, 1026),
    };

    public static EventKind Classify(string provider, int id, string level, IReadOnlyDictionary<string, string> data)
    {
        switch (provider)
        {
            case "Microsoft-Windows-Kernel-Power" when id == 41: return EventKind.KernelPowerUnexpected;
            case "Microsoft-Windows-Kernel-Power" when id == 105: return EventKind.PowerSourceChange;
            case "Microsoft-Windows-WER-SystemErrorReporting" or "BugCheck" when id == 1001: return EventKind.BugCheck;
            case "EventLog" when id == 6008: return EventKind.UnexpectedShutdown;
            case "User32" when id == 1074: return EventKind.PlannedShutdown;
            case "Microsoft-Windows-Kernel-General" when id == 13: return EventKind.PlannedShutdown;
            case "Microsoft-Windows-WHEA-Logger":
                return IsErrorLevel(level) ? EventKind.WheaFatal : EventKind.WheaCorrected;
            case "Display" when id == 4101: return EventKind.GpuTdr;
            case "nvlddmkm" or "amdkmdag" or "amdwddmg":
                return IsErrorLevel(level) ? EventKind.GpuDriverError : EventKind.Other;
            case "disk" or "Ntfs" or "Microsoft-Windows-Ntfs" or "storahci" or "stornvme": return EventKind.StorageError;
            case "Microsoft-Windows-Resource-Exhaustion-Detector" when id == 2004: return EventKind.LowMemory;
            case "Application Error" when id == 1000: return EventKind.AppCrash;
            case "Application Hang" when id == 1002: return EventKind.AppHang;
            case ".NET Runtime" when id is 1025 or 1026: return EventKind.ManagedCrash;
            case "Windows Error Reporting" when id == 1001: return EventKind.WerReport;
            default: return EventKind.Other;
        }
    }

    private static bool IsErrorLevel(string level) =>
        level.Equals("Error", StringComparison.OrdinalIgnoreCase) || level.Equals("Critical", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Field names for "Application Error" 1000 when Windows writes the data without names (older builds).
    /// GUESS based on the usual order of this event's insertion strings.
    /// </summary>
    internal static readonly string[] AppErrorFieldOrder =
    {
        "AppName", "AppVersion", "AppTimeStamp", "ModuleName", "ModuleVersion", "ModuleTimeStamp",
        "ExceptionCode", "FaultingOffset", "ProcessId", "ProcessCreationTime", "AppPath", "ModulePath",
        "IntegratorReportId", "PackageFullName", "PackageRelativeAppId",
    };

    /// <summary>
    /// Field names for "Windows Error Reporting" 1001 (unnamed data).
    /// GUESS: Bucket, BucketType, EventName, Response, CabId, then P1..P10.
    /// </summary>
    internal static readonly string[] WerFieldOrder =
    {
        "Bucket", "BucketType", "EventName", "Response", "CabId",
        "P1", "P2", "P3", "P4", "P5", "P6", "P7", "P8", "P9", "P10",
    };
}
