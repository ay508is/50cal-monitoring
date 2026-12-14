namespace FiftyCal.BlackBox;

/// <summary>Settings for the black box. Defaults are chosen for a ~1 Hz sampling rate.</summary>
public sealed class BlackBoxOptions
{
    /// <summary>Section name in appsettings.json.</summary>
    public const string SectionName = "BlackBox";

    /// <summary>Folder for the on-disk journal, session marker and incident reports.</summary>
    public string DataDirectory { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FiftyCal", "blackbox");

    /// <summary>
    /// Used when <see cref="DataDirectory"/> is not writable, e.g. it was created by an elevated run and the monitor
    /// now runs without administrator rights. Per-user, so it is always writable.
    /// </summary>
    public string FallbackDataDirectory { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FiftyCal", "blackbox");

    /// <summary>How many samples the in-memory ring keeps (300 at 1 Hz = 5 minutes).</summary>
    public int RingCapacity { get; set; } = 300;

    /// <summary>Samples per journal segment. The disk always holds between 1x and 2x this many samples.</summary>
    public int JournalSegmentSamples { get; set; } = 300;

    /// <summary>How often the journal is forced to the physical disk (fsync). Lower = less data lost on power cut, more disk writes.</summary>
    public TimeSpan JournalFlushInterval { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>How far before the incident to look for related events (WHEA warnings, storage errors, etc.).</summary>
    public TimeSpan EventLookBefore { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>How far after the incident to look (Windows writes BugCheck/Kernel-Power events only after reboot).</summary>
    public TimeSpan EventLookAfter { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>Metric window included in the report (stats + series), counted back from the last sample.</summary>
    public TimeSpan MetricWindow { get; set; } = TimeSpan.FromSeconds(120);

    /// <summary>Max points per sensor series in the report, to keep it short for an AI model.</summary>
    public int MaxSeriesPoints { get; set; } = 40;

    /// <summary>Delay before a live event becomes a report, so that follow-up events and dumps are included.</summary>
    public TimeSpan LiveReportDelay { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// After a reboot with no crash dump yet, how long to keep looking for a minidump that Windows writes late in the boot.
    /// GUESS: dumps usually appear within a minute after logon; 5 minutes covers slow disks. Zero disables.
    /// </summary>
    public TimeSpan LateDumpWait { get; set; } = TimeSpan.FromMinutes(5);

    public TimeSpan LateDumpPollInterval { get; set; } = TimeSpan.FromSeconds(15);

    public Thresholds Thresholds { get; set; } = new();

    /// <summary>DataDirectory with environment variables expanded (%ProgramData% etc.), relative paths resolved from the exe folder.</summary>
    public string ResolvedDataDirectory => Resolve(DataDirectory);

    public string ResolvedFallbackDataDirectory => Resolve(FallbackDataDirectory);

    private static string Resolve(string path) =>
        Path.GetFullPath(Environment.ExpandEnvironmentVariables(path), AppContext.BaseDirectory);
}

/// <summary>
/// Heuristic limits used to flag metrics. GUESS: typical values for consumer hardware;
/// real limits depend on the specific CPU/GPU model (TjMax etc.) and should be tuned.
/// </summary>
public sealed class Thresholds
{
    public float CpuTempC { get; set; } = 95;
    public float GpuTempC { get; set; } = 87;
    public float GpuHotSpotC { get; set; } = 105;
    public float StorageTempC { get; set; } = 70;
    public float MemoryLoadPercent { get; set; } = 95;
    public float VramLoadPercent { get; set; } = 97;
    /// <summary>Allowed deviation of 12V/5V/3.3V rails from nominal, percent (ATX spec allows ±5%).</summary>
    public float RailDeviationPercent { get; set; } = 5;
    /// <summary>Flag a game whose FPS at the end of the window is below this share of its average (0.5 = halved).</summary>
    public float FpsDropRatio { get; set; } = 0.5f;
    /// <summary>Ignore FPS drops of games running below this average (menus, loading screens capped at low FPS).</summary>
    public float FpsDropMinFps { get; set; } = 20;
    /// <summary>Flag a game with at least this many stutters in the report window. GUESS: ~1 every 10 s over 2 minutes.</summary>
    public float StutterCount { get; set; } = 12;
}
