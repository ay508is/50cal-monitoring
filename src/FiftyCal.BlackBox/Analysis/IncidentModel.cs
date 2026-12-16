using FiftyCal.BlackBox.Events;

namespace FiftyCal.BlackBox.Analysis;

public enum IncidentTrigger
{
    /// <summary>At startup, the previous monitoring session had not ended cleanly (BSOD, power loss, freeze, or monitor crash).</summary>
    PreviousSessionEndedUnexpectedly,
    /// <summary>A crash-relevant event arrived while running (app crash, GPU TDR, WHEA...).</summary>
    LiveEvent,
    /// <summary>The user or another component asked for a dump.</summary>
    Manual,
}

public enum IncidentType
{
    Unknown,
    Bsod,
    PowerLossOrHardReset,
    FreezeThenPowerButton,
    HardwareError,
    GpuDriverTimeout,
    AppCrash,
    AppHang,
    MonitorStoppedOnly,
    PlannedShutdown,
    ManualSnapshot,
}

/// <summary>A possible cause. Everything here is inferred, never a recorded fact.</summary>
public sealed record Hypothesis(
    string Id,
    string Title,
    CauseCategory Category,
    double Confidence,
    IReadOnlyList<string> Evidence,
    IReadOnlyList<string> NextSteps);

/// <summary>Everything the correlator needs. Built by <see cref="BlackBoxRecorder"/>; can be built by hand in tests.</summary>
public sealed record IncidentContext(
    IncidentTrigger Trigger,
    DateTimeOffset IncidentTime,
    string Reason,
    SystemEvent? TriggerEvent,
    bool? SystemRebooted,
    DateTimeOffset? BootTime,
    IReadOnlyList<SystemEvent> Events,
    IReadOnlyList<CrashDump> Dumps,
    MetricsWindow Metrics,
    IReadOnlyList<string>? DataGaps = null,
    IReadOnlyList<GameCrash>? GameCrashes = null);

public sealed record IncidentReport(
    string SchemaVersion,
    DateTimeOffset GeneratedAt,
    string Machine,
    string OsVersion,
    IncidentTrigger Trigger,
    string Reason,
    IncidentType Type,
    DateTimeOffset IncidentTime,
    string Summary,
    IReadOnlyList<string> Facts,
    IReadOnlyList<Hypothesis> Hypotheses,
    IReadOnlyList<SystemEvent> Events,
    IReadOnlyList<CrashDump> Dumps,
    MetricsWindow Metrics,
    IReadOnlyList<string> DataGaps,
    IReadOnlyList<string> Notes,
    bool? SystemRebooted = null,
    DateTimeOffset? BootTime = null,
    IReadOnlyList<GameCrash>? GameCrashes = null);
