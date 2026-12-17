namespace FiftyCal.Sessions;

/// <summary>Settings for game session reports, section "Sessions" in appsettings.json.</summary>
public sealed class SessionOptions
{
    public const string SectionName = "Sessions";

    public bool Enabled { get; set; } = true;

    /// <summary>Where reports are written: {DataDirectory}\{game}\{id}.json + .md.</summary>
    public string DataDirectory { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FiftyCal", "sessions");

    /// <summary>Used when <see cref="DataDirectory"/> is not writable (agent runs without administrator rights).</summary>
    public string FallbackDataDirectory { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FiftyCal", "sessions");

    /// <summary>Shorter runs are not saved (launcher splash screens, quick restarts).</summary>
    public TimeSpan MinDuration { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>The session ends when the game has had no FPS readings for this long (closed or crashed).</summary>
    public TimeSpan EndAfter { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>How often a running session is saved to disk, so a BSOD or power loss does not lose it.</summary>
    public TimeSpan CheckpointInterval { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>One timeline point per this much time.</summary>
    public TimeSpan TimelineStep { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How many previous runs of the same game the report compares with (median).</summary>
    public int CompareWith { get; set; } = 5;

    /// <summary>Reports kept per game; older ones are deleted.</summary>
    public int KeepPerGame { get; set; } = 50;

    /// <summary>CPU temperature counted as "hot", °C. GUESS: most laptop CPUs throttle at 95–100 °C.</summary>
    public double CpuHotC { get; set; } = 95;

    /// <summary>GPU core temperature counted as "hot", °C. GUESS: NVIDIA laptop GPUs start lowering clocks around 87 °C.</summary>
    public double GpuHotC { get; set; } = 87;

    /// <summary>Stutter = frame longer than this × the session's median frame time (and at least StutterMinExtraMs longer). Same rule as FPS.</summary>
    public double StutterFactor { get; set; } = 2.0;

    public double StutterMinExtraMs { get; set; } = 8;

    /// <summary>Hitch: a frame at least this long, ms, and at least <see cref="HitchFactor"/> × the usual frame time. GUESS.</summary>
    public double HitchMinMs { get; set; } = 50;
    public double HitchFactor { get; set; } = 4;
    /// <summary>Hard page faults per second that count as "paging" (and 5× the usual rate). GUESS.</summary>
    public double HardFaultsMin { get; set; } = 300;
    /// <summary>Busiest CPU's DPC + interrupt time, %, that counts as a driver-latency hitch cause (LatencyMon calls ~10%+ a problem).</summary>
    public double DriverTimeMin { get; set; } = 15;
    /// <summary>Game disk reads, MB/s, that count as asset streaming (and 4× the usual rate). GUESS.</summary>
    public double StreamingMinMBps { get; set; } = 40;
    /// <summary>A background program counts as active at this % of the whole CPU (and +8 points over its usual), or this much I/O.</summary>
    public double BackgroundCpuMin { get; set; } = 10;
    public double BackgroundIoMinMBps { get; set; } = 30;

    public string ResolvedDataDirectory => Resolve(DataDirectory);
    public string ResolvedFallbackDataDirectory => Resolve(FallbackDataDirectory);

    private static string Resolve(string path) =>
        Path.GetFullPath(Environment.ExpandEnvironmentVariables(path), AppContext.BaseDirectory);
}
