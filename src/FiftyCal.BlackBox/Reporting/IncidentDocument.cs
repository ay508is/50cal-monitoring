using System.Text.Json.Serialization;
using FiftyCal.BlackBox.Events;

namespace FiftyCal.BlackBox.Reporting;

/// <summary>
/// report.json of an incident, format "50cal report" v2 (docs/report-format.md, schema docs/report-format/incident.schema.json).
/// This is the source of truth: report.md is generated from it. Keys are snake_case (<see cref="ReportWriter.JsonOptions"/>).
/// Times of events are seconds relative to the incident (<c>t_s</c>, negative = before); absolute time only in
/// <see cref="GeneratedAt"/>, <see cref="IncidentInfo.T0"/> and a few "when did it happen" fields.
/// </summary>
public sealed record IncidentDocument
{
    public const string Version = "2.2";
    public const string Kind = "incident";

    public string SchemaVersion { get; init; } = Version;
    public string ReportKind { get; init; } = Kind;
    public string ReportId { get; init; } = "";
    public DateTimeOffset GeneratedAt { get; init; }
    public ToolInfo Tool { get; init; } = new();
    public IncidentInfo Incident { get; init; } = new();
    public IReadOnlyList<SuspectedCause> SuspectedCauses { get; init; } = [];
    public IReadOnlyList<KeyMetric> KeyMetrics { get; init; } = [];
    public IReadOnlyList<TimelineEntry> Timeline { get; init; } = [];
    public IReadOnlyList<EvidenceItem> Evidence { get; init; } = [];
    public IReadOnlyList<EventGroup> Events { get; init; } = [];
    public IReadOnlyList<DumpEntry> Dumps { get; init; } = [];
    /// <summary>Crash reports written by the game engine itself (Unreal crash context, NVIDIA Aftermath GPU dumps). Since 2.1.</summary>
    public IReadOnlyList<GameCrashEntry> GameCrashes { get; init; } = [];
    public IReadOnlyList<AlertEntry> Alerts { get; init; } = [];
    public GameSessionRef? GameSession { get; init; }
    public StressTestRef? LastStressTest { get; init; }
    public SystemSnapshot System { get; init; } = new();
    /// <summary>System changes noticed in the 30 days before T0: Windows build, GPU driver, BIOS, power plan, displays. Since 2.2.</summary>
    public IReadOnlyList<RecentChange> RecentChanges { get; init; } = [];
    public HistoryInfo History { get; init; } = new();
    public IReadOnlyList<DataGap> DataGaps { get; init; } = [];
    public MetricsWindowData? MetricsWindow { get; init; }
    public IReadOnlyList<string> Notes { get; init; } = [];
    public ForAi ForAi { get; init; } = new();
}

public sealed record ToolInfo
{
    public string Name { get; init; } = "50cal-monitoring";
    public string Component { get; init; } = "black box";
    public string? Version { get; init; }
}

public sealed record IncidentInfo
{
    /// <summary>bsod, unexpected_shutdown, system_freeze, hw_error, gpu_tdr, app_crash, app_hang, monitor_stopped, planned_shutdown, user_marked, unknown.</summary>
    public string Type { get; init; } = "unknown";
    /// <summary>Short English title of the type.</summary>
    public string Title { get; init; } = "";
    /// <summary>Incident time (T0), ISO 8601 with offset. For a cut-off session: the last recorded sample.</summary>
    public DateTimeOffset T0 { get; init; }
    /// <summary>previous_session_ended_unexpectedly, live_event, manual.</summary>
    public string Trigger { get; init; } = "";
    public string Reason { get; init; } = "";
    public string Summary { get; init; } = "";
    /// <summary>Did Windows restart between the last sample and the report (null = unknown, e.g. live report).</summary>
    public bool? SystemRebooted { get; init; }
    /// <summary>Boot time of the current Windows session, seconds relative to T0.</summary>
    [JsonPropertyName("boot_t_s")] public double? BootTS { get; init; }
    /// <summary>The program that crashed or hung (exe name only), for app_crash/app_hang.</summary>
    public string? Process { get; init; }
}

public sealed record SuspectedCause
{
    public string Id { get; init; } = "";
    public string Cause { get; init; } = "";
    /// <summary>gpu, driver, memory, storage, cpu_or_platform, power, thermal, software, unknown.</summary>
    public string Category { get; init; } = "unknown";
    /// <summary>high (score ≥ 0.7), medium (≥ 0.4), low.</summary>
    public string Confidence { get; init; } = "low";
    /// <summary>Heuristic rule score 0..1, only for ordering. Not a probability.</summary>
    public double Score { get; init; }
    public IReadOnlyList<string> EvidenceIds { get; init; } = [];
    public IReadOnlyList<string> Checks { get; init; } = [];
}

public sealed record KeyMetric
{
    public string Id { get; init; } = "";
    public string Hardware { get; init; } = "";
    public string Sensor { get; init; } = "";
    public string Type { get; init; } = "";
    public string Unit { get; init; } = "";
    public float Min { get; init; }
    public float Avg { get; init; }
    public float Max { get; init; }
    /// <summary>Last reading before T0.</summary>
    public float Last { get; init; }
    public bool Abnormal { get; init; }
    /// <summary>Why it is abnormal (over a threshold), null if normal.</summary>
    public string? Flag { get; init; }
    /// <summary>Why the sensor's values should not be trusted (stuck, impossible jumps), null if fine.</summary>
    public string? Unreliable { get; init; }
}

public sealed record TimelineEntry
{
    [JsonPropertyName("t_s")] public double TS { get; init; }
    /// <summary>windows, alert, game, dump, monitor.</summary>
    public string Source { get; init; } = "";
    public string Event { get; init; } = "";
}

public sealed record EvidenceItem
{
    public string Id { get; init; } = "";
    /// <summary>fact = recorded by Windows, a dump or the sensors; observation = derived from them by a rule.</summary>
    public string Kind { get; init; } = "fact";
    public string Source { get; init; } = "";
    public string Summary { get; init; } = "";
}

/// <summary>Identical Windows events (same provider, id and text) grouped into one row.</summary>
public sealed record EventGroup
{
    public string Log { get; init; } = "";
    public string Provider { get; init; } = "";
    public int EventId { get; init; }
    public string Level { get; init; } = "";
    /// <summary>Our classification: bug_check, kernel_power_unexpected, gpu_tdr, app_crash, whea_corrected...</summary>
    public string Kind { get; init; } = "";
    public int Count { get; init; } = 1;
    [JsonPropertyName("first_t_s")] public double FirstTS { get; init; }
    [JsonPropertyName("last_t_s")] public double LastTS { get; init; }
    /// <summary>Neutral English description built from the event data (Windows' own text is localized).</summary>
    public string Message { get; init; } = "";
    /// <summary>Windows' own text of the first event, in the language of Windows, flattened and cut to 300 characters. Only in report.json.</summary>
    public string? MessageLocalized { get; init; }
    /// <summary>Raw event data of the first event (exception code, module, offset...).</summary>
    public IReadOnlyDictionary<string, string>? Data { get; init; }
}

public sealed record DumpEntry
{
    public string Path { get; init; } = "";
    public DumpKind Kind { get; init; }
    [JsonPropertyName("created_t_s")] public double CreatedTS { get; init; }
    public long SizeKb { get; init; }
    public KernelDumpInfo? Analysis { get; init; }
}

/// <summary>A crash report written by the game engine (see <see cref="GameCrash"/>). Identifiers (account, machine id) are never copied.</summary>
public sealed record GameCrashEntry
{
    [JsonPropertyName("t_s")] public double TS { get; init; }
    public string Engine { get; init; } = "";
    public string? Game { get; init; }
    public string? Executable { get; init; }
    public string? EngineVersion { get; init; }
    /// <summary>As the engine names it: GPUCrash, Crash, Assert, Ensure, Hang, OutOfMemory...</summary>
    public string CrashType { get; init; } = "";
    public bool GpuCrash { get; init; }
    public string? ErrorMessage { get; init; }
    public double? SecondsSinceStart { get; init; }
    /// <summary>The engine's own flag (Unreal IsRunningOnBattery). Unreliable: also true on AC when a full battery is not charging; the correlator checks it against Kernel-Power 105 and the battery sensor.</summary>
    public bool? OnBattery { get; init; }
    public bool? OutOfMemory { get; init; }
    public bool? ThreadStuck { get; init; }
    public string? Rhi { get; init; }
    public string? Gpu { get; init; }
    public string? GpuDriverVersion { get; init; }
    public string? GpuDriverDate { get; init; }
    public bool? Aftermath { get; init; }
    public IReadOnlyList<string> CallStack { get; init; } = [];
    public IReadOnlyList<string> GpuDumps { get; init; } = [];
    public IReadOnlyList<string> LogLines { get; init; } = [];
    public string Folder { get; init; } = "";
}

/// <summary>A pre-crash warning that the monitor showed to the user (alerts-*.jsonl).</summary>
public sealed record AlertEntry
{
    [JsonPropertyName("t_s")] public double TS { get; init; }
    public string Rule { get; init; } = "";
    public string Level { get; init; } = "";
    public string Title { get; init; } = "";
    public string Message { get; init; } = "";
    public string? Game { get; init; }
}

/// <summary>The game run that was active at T0 (from the game session reports).</summary>
public sealed record GameSessionRef
{
    public string Game { get; init; } = "";
    public string Id { get; init; } = "";
    [JsonPropertyName("start_t_s")] public double StartTS { get; init; }
    [JsonPropertyName("end_t_s")] public double? EndTS { get; init; }
    public double? DurationS { get; init; }
    /// <summary>game-closed, agent-stopped, interrupted, in-progress (as written by the session recorder).</summary>
    public string? EndReason { get; init; }
    public double? AvgFps { get; init; }
    public double? Low1Fps { get; init; }
    public long? Stutters { get; init; }
    public int? FreezeSeconds { get; init; }
    public IReadOnlyList<FindingRef> Findings { get; init; } = [];
    /// <summary>Path of the session's own report (privacy-cleaned).</summary>
    public string? Report { get; init; }
    /// <summary>Game config and NVIDIA driver profile when the session started (null for old sessions).</summary>
    public FiftyCal.Core.Games.GameGraphics? Graphics { get; init; }
}

/// <summary>The latest stress test before T0 (stress reports), so the AI knows whether the hardware passed a load test.</summary>
public sealed record StressTestRef
{
    public DateTimeOffset StartedAt { get; init; }
    public double DaysBefore { get; init; }
    public string Plan { get; init; } = "";
    /// <summary>Stable, StableWithWarnings, Unstable, Overheating, Incomplete.</summary>
    public string Verdict { get; init; } = "";
    public string? VerdictTitle { get; init; }
    public string? StopReason { get; init; }
    public IReadOnlyList<FindingRef> Findings { get; init; } = [];
    public string? Report { get; init; }
}

public sealed record FindingRef
{
    public string Level { get; init; } = "info";
    public string Code { get; init; } = "";
    public string Text { get; init; } = "";
}

public sealed record SystemSnapshot
{
    public string? Os { get; init; }
    public string? Cpu { get; init; }
    public IReadOnlyList<string> Gpus { get; init; } = [];
    public double? RamGb { get; init; }
}

public sealed record HistoryInfo
{
    /// <summary>Earlier reports of the same type in the last 30 days (this one not counted).</summary>
    public int SameTypeLast30Days { get; init; }
    /// <summary>All earlier incident reports in the last 30 days.</summary>
    public int AllLast30Days { get; init; }
    public DateTimeOffset? PreviousSameType { get; init; }
}

public sealed record DataGap
{
    public string What { get; init; } = "";
    public string? Reason { get; init; }
}

/// <summary>Thinned sensor series, columnar: <see cref="TS"/> is shared by every series.</summary>
public sealed record MetricsWindowData
{
    [JsonPropertyName("from_t_s")] public double? FromTS { get; init; }
    public int Samples { get; init; }
    public double? StepS { get; init; }
    public int OmittedSensors { get; init; }
    [JsonPropertyName("t_s")] public IReadOnlyList<double> TS { get; init; } = [];
    public IReadOnlyList<SeriesData> Series { get; init; } = [];
}

public sealed record SeriesData
{
    public string Id { get; init; } = "";
    public string Label { get; init; } = "";
    public string Unit { get; init; } = "";
    public IReadOnlyList<float?> Values { get; init; } = [];
}

public sealed record ForAi
{
    public string AnswerLanguage { get; init; } = "Russian";
    public string Instruction { get; init; } = "";
}

/// <summary>One system change from the agent's inventory history. The time is when the agent noticed it (checks every 30 min and at start).</summary>
public sealed record RecentChange
{
    public DateTimeOffset NoticedAt { get; init; }
    public double DaysBefore { get; init; }
    /// <summary>windows, gpu-driver, gpu, bios, power-plan, display, ram, cpu.</summary>
    public string Kind { get; init; } = "";
    public string Item { get; init; } = "";
    public string? Before { get; init; }
    public string? After { get; init; }
}
