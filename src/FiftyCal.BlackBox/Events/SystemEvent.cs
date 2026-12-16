namespace FiftyCal.BlackBox.Events;

/// <summary>What a Windows event means for crash analysis.</summary>
public enum EventKind
{
    Other,
    /// <summary>BSOD recorded after reboot (WER-SystemErrorReporting 1001, a.k.a. "BugCheck").</summary>
    BugCheck,
    /// <summary>Kernel-Power 41: the system rebooted without cleanly shutting down.</summary>
    KernelPowerUnexpected,
    /// <summary>EventLog 6008: "The previous system shutdown was unexpected".</summary>
    UnexpectedShutdown,
    /// <summary>User32 1074 / Kernel-General 13: a normal, requested shutdown or restart.</summary>
    PlannedShutdown,
    /// <summary>WHEA-Logger Error/Critical: hardware reported an uncorrectable error.</summary>
    WheaFatal,
    /// <summary>WHEA-Logger Warning: hardware corrected an error (frequent ones mean instability).</summary>
    WheaCorrected,
    /// <summary>Display 4101: GPU driver stopped responding and was recovered (TDR).</summary>
    GpuTdr,
    /// <summary>Errors logged by the GPU driver itself (nvlddmkm, amdkmdag, ...).</summary>
    GpuDriverError,
    /// <summary>Application Error 1000: a program crashed.</summary>
    AppCrash,
    /// <summary>Application Hang 1002: a program stopped responding and was closed.</summary>
    AppHang,
    /// <summary>.NET Runtime 1025 (FailFast) / 1026 (unhandled exception) in a .NET program; data has message and stack.</summary>
    ManagedCrash,
    /// <summary>Windows Error Reporting 1001 in the Application log (APPCRASH, LiveKernelEvent, BlueScreen...).</summary>
    WerReport,
    /// <summary>Disk/NTFS/controller errors (bad blocks, paging errors, resets).</summary>
    StorageError,
    /// <summary>Kernel-Power 105: the laptop switched between charger and battery (data AcOnline = true/false).</summary>
    PowerSourceChange,
    /// <summary>Resource-Exhaustion-Detector 2004: system ran low on virtual memory.</summary>
    LowMemory,
}

/// <summary>A Windows event, reduced to what analysis needs. Independent of the Windows API so it can be tested anywhere.</summary>
public sealed record SystemEvent(
    DateTimeOffset Time,
    string Log,
    string Provider,
    int EventId,
    string Level,
    string? Message,
    IReadOnlyDictionary<string, string> Data)
{
    public EventKind Kind { get; init; } = EventCatalog.Classify(Provider, EventId, Level, Data);

    public string? Get(string key) => Data.TryGetValue(key, out var v) ? v : null;
}
