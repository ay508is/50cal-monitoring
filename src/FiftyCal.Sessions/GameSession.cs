using System.Text.Json;
using System.Text.Json.Serialization;
using FiftyCal.Core.Games;

namespace FiftyCal.Sessions;

/// <summary>
/// Report of one game run. Saved as {id}.json (source of truth, read by Bullet Monitor) and {id}.md (for people and AI).
/// All times UTC. Any metric can be null: sensor missing (CPU temperature without PawnIO), no admin rights, etc.
/// </summary>
public sealed record GameSession
{
    public const string CurrentSchema = "fiftycal.game-session/1";

    public string Schema { get; init; } = CurrentSchema;
    /// <summary>yyyyMMdd-HHmmss of the start (UTC) + game name without .exe. Unique per game folder.</summary>
    public string Id { get; init; } = "";
    /// <summary>Process name as PresentMon reports it, e.g. "Cyberpunk2077.exe".</summary>
    public string Game { get; init; } = "";
    public DateTimeOffset Start { get; init; }
    public DateTimeOffset End { get; init; }
    public double DurationSeconds { get; init; }
    /// <summary>See <see cref="EndReasons"/>.</summary>
    public string EndReason { get; init; } = EndReasons.InProgress;
    public string? Machine { get; init; }
    public string? CpuName { get; init; }
    public string? GpuName { get; init; }

    public FrameSummary Frames { get; init; } = new();
    public HardwareSummary Hardware { get; init; } = new();
    public List<TimelinePoint> Timeline { get; init; } = [];
    public SessionComparison? Comparison { get; init; }
    public List<SessionFinding> Findings { get; init; } = [];
    /// <summary>Graphics settings when the session started: game config + NVIDIA driver profile. Null in old reports.</summary>
    public GameGraphics? Graphics { get; init; }
    /// <summary>Windows build, GPU driver, BIOS, power plan and displays when the session started. Null before 0.5.</summary>
    public FiftyCal.Core.Inventory.SystemInventory? Inventory { get; init; }
    /// <summary>Version of the game's exe and Steam build id. Null before 0.5 or when the exe was not found.</summary>
    public FiftyCal.Core.Inventory.GameVersion? GameVersion { get; init; }
    /// <summary>What differs from the previous run of this game (system, drivers, game version). Filled by the analyzer.</summary>
    public List<FiftyCal.Core.Inventory.InventoryChange>? ChangesSincePrevious { get; init; }
    /// <summary>Every hitch with its likely causes. Null in reports written before 0.5.</summary>
    public HitchReport? Hitches { get; init; }
    /// <summary>Other programs that used CPU, GPU or disk during the game, busiest first. Null before 0.5 or without process data.</summary>
    public List<BackgroundProcess>? BackgroundProcesses { get; init; }
    /// <summary>The game's own process: CPU, memory and its growth. Null before 0.5 or without process data.</summary>
    public GameProcessSummary? GameProcess { get; init; }
    /// <summary>CPU vs GPU time per frame, V-Sync/tearing, latency to the screen, pacing. Null before 0.5 or without PresentMon detail.</summary>
    public FramePacing? FramePacing { get; init; }
    /// <summary>Pings to the router / provider / game server and other programs' traffic while the game ran.</summary>
    public NetworkSummary? Network { get; init; }

    [JsonIgnore] public bool IsInProgress => EndReason == EndReasons.InProgress;
    [JsonIgnore] public bool EndedBadly => EndReason == EndReasons.Interrupted;

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };
}

public static class EndReasons
{
    /// <summary>The game stopped presenting frames and disappeared (normal exit, or the game crashed to desktop).</summary>
    public const string GameClosed = "game-closed";
    /// <summary>The monitoring service was stopped while the game was running (shutdown, update).</summary>
    public const string AgentStopped = "agent-stopped";
    /// <summary>Found after a restart: the session was never finished, so Windows crashed, froze or lost power during the game.</summary>
    public const string Interrupted = "interrupted";
    /// <summary>Still running (checkpoint).</summary>
    public const string InProgress = "in-progress";
}

/// <summary>Frame statistics over all frames of the session (PresentMon). Lows use the percentile method, like the overlay.</summary>
public sealed record FrameSummary
{
    public long Frames { get; init; }
    public double? AvgFps { get; init; }
    /// <summary>1000 / 99th percentile frame time.</summary>
    public double? Low1Fps { get; init; }
    /// <summary>1000 / 99.9th percentile frame time.</summary>
    public double? Low01Fps { get; init; }
    public double? MedianFrameTimeMs { get; init; }
    public double? P99FrameTimeMs { get; init; }
    public double? MaxFrameTimeMs { get; init; }
    /// <summary>Worst and best one-second FPS seen.</summary>
    public double? MinFps1s { get; init; }
    public double? MaxFps1s { get; init; }
    /// <summary>Frames longer than 2× median (and +8 ms).</summary>
    public long Stutters { get; init; }
    public double? StuttersPerMinute { get; init; }
    /// <summary>Frames of 100 ms or longer: visible hitches.</summary>
    public long Hitches100Ms { get; init; }
    /// <summary>Seconds in which the game was alive but presented no frames (FPS 0), and the longest such stretch.</summary>
    public int FreezeSeconds { get; init; }
    public int LongestFreezeSeconds { get; init; }
    /// <summary>"frames" = computed from every frame; "per-second" = only one-second FPS was available (approximate lows).</summary>
    public string Source { get; init; } = "frames";
}

/// <summary>Min / average / max of a sensor over the session's seconds.</summary>
public sealed record Stat(double Min, double Avg, double Max, int Samples);

public sealed record HardwareSummary
{
    public Stat? CpuTemp { get; init; }
    public Stat? CpuLoad { get; init; }
    public Stat? CpuClockMhz { get; init; }
    public Stat? CpuPowerW { get; init; }
    public Stat? GpuTemp { get; init; }
    public Stat? GpuHotSpot { get; init; }
    public Stat? GpuLoad { get; init; }
    public Stat? GpuClockMhz { get; init; }
    public Stat? GpuPowerW { get; init; }
    public Stat? VramUsedMb { get; init; }
    public double? VramTotalMb { get; init; }
    public Stat? RamUsedGb { get; init; }
    public double? RamTotalGb { get; init; }

    /// <summary>
    /// Seconds with CPU at or above the hot limit, and average CPU clock in hot vs cooler seconds
    /// (below limit − 10 °C, or just below the limit when the CPU was never that cool).
    /// </summary>
    public int CpuHotSeconds { get; init; }
    public double? CpuClockWhenHotMhz { get; init; }
    public double? CpuClockWhenCoolMhz { get; init; }
    public int GpuHotSeconds { get; init; }
    public double? GpuClockWhenHotMhz { get; init; }
    public double? GpuClockWhenCoolMhz { get; init; }

    /// <summary>Busiest CPU thread/core, %: shows a main-thread limit that the total load hides.</summary>
    public Stat? CpuMaxThreadLoad { get; init; }
    /// <summary>System-wide hard page faults per second.</summary>
    public Stat? HardFaultsPerSec { get; init; }
    /// <summary>Busiest CPU's time in driver DPCs + interrupts, % (whole system). Null before 0.5.</summary>
    public Stat? DriverTimeMaxCorePercent { get; init; }

    /// <summary>Share of the session on battery power, 0..1.</summary>
    public double? OnBatteryShare { get; init; }
}

/// <summary>One point per TimelineStep. T = seconds from session start.</summary>
public sealed record TimelinePoint
{
    public double T { get; init; }
    public double? Fps { get; init; }
    public double? Low1Fps { get; init; }
    public double? CpuTempMax { get; init; }
    public double? GpuTempMax { get; init; }
    public double? CpuLoad { get; init; }
    public double? GpuLoad { get; init; }
    public double? CpuClockMhz { get; init; }
    public double? GpuClockMhz { get; init; }
    public int Stutters { get; init; }
    public int FreezeSeconds { get; init; }
}

/// <summary>This run against the median of the previous runs of the same game.</summary>
public sealed record SessionComparison
{
    public int PreviousRuns { get; init; }
    public List<string> PreviousIds { get; init; } = [];
    public double? AvgFps { get; init; }
    public double? Low1Fps { get; init; }
    public double? StuttersPerMinute { get; init; }
    public double? CpuTempMax { get; init; }
    public double? GpuTempMax { get; init; }
    public double? CpuClockAvg { get; init; }
    public double? GpuClockAvg { get; init; }
    public double? VramMaxMb { get; init; }
    public double? OnBatteryShare { get; init; }
    /// <summary>Change of this run vs the median, %: positive = better FPS.</summary>
    public double? AvgFpsChangePercent { get; init; }
    public double? Low1FpsChangePercent { get; init; }
}

public sealed record SessionFinding
{
    /// <summary>info | warning | critical.</summary>
    public string Severity { get; init; } = "info";
    /// <summary>Stable id, e.g. cpu-thermal-throttling.</summary>
    public string Code { get; init; } = "";
    /// <summary>For the report and AI (English).</summary>
    public string Text { get; init; } = "";
    /// <summary>For Bullet Monitor (Russian).</summary>
    public string TextRu { get; init; } = "";
    /// <summary>For Bullet Monitor (Ukrainian). Empty in reports written before 0.3: English is shown instead.</summary>
    public string TextUk { get; init; } = "";
}

/// <summary>Another program during the game. CPU and GPU in % of the whole machine; averages over the seconds with process data.</summary>
public sealed record BackgroundProcess
{
    public string Name { get; init; } = "";
    public double AvgCpuPercent { get; init; }
    public double MaxCpuPercent { get; init; }
    public double? AvgGpuPercent { get; init; }
    public double? MaxGpuPercent { get; init; }
    public double AvgIoMBps { get; init; }
    public double MaxIoMBps { get; init; }
    public double MaxPrivateMb { get; init; }
    /// <summary>Hitches in which this program was named as a likely cause.</summary>
    public int Hitches { get; init; }
}

public sealed record GameProcessSummary
{
    /// <summary>% of the whole CPU.</summary>
    public Stat? CpuPercent { get; init; }
    public Stat? GpuPercent { get; init; }
    /// <summary>Private memory (commit) of the game, MB.</summary>
    public Stat? PrivateMb { get; init; }
    public double? PrivateMbStart { get; init; }
    public double? PrivateMbEnd { get; init; }
    /// <summary>Linear trend of private memory over the session, MB per hour, and how well a straight line fits (R², 0..1).</summary>
    public double? PrivateGrowthMbPerHour { get; init; }
    public double? PrivateGrowthR2 { get; init; }
    public Stat? ReadMBps { get; init; }
    public Stat? HardFaultsPerSec { get; init; }
}
