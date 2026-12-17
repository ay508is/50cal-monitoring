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

    /// <summary>
    /// Look for crash reports written by game engines (Unreal crash folders, NVIDIA Aftermath *.nv-gpudmp) in every user's
    /// %LocalAppData%. Such games catch their own crashes, so Windows often logs nothing and no other trigger fires.
    /// </summary>
    public bool WatchGameCrashReports { get; set; } = true;

    /// <summary>How often to look for new game crash reports while running. GUESS: a minute is quick enough and costs one directory listing per game.</summary>
    public TimeSpan GameCrashPollInterval { get; set; } = TimeSpan.FromMinutes(1);

    // ---- Context from the other features, added to the report (report format v2) ----

    /// <summary>Folder with alerts-YYYY-MM-DD.jsonl (pre-crash warnings). The agent sets it to Monitoring:LogDirectory. Empty = skip.</summary>
    public string? AlertsDirectory { get; set; } = @"%ProgramData%\FiftyCal\logs";

    /// <summary>How far before the incident pre-crash warnings are included.</summary>
    public TimeSpan AlertsLookBefore { get; set; } = TimeSpan.FromMinutes(30);

    /// <summary>Game session report folders (same defaults as Sessions:DataDirectory and its fallback).</summary>
    public List<string> SessionDirectories { get; set; } =
    [
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FiftyCal", "sessions"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FiftyCal", "sessions"),
    ];

    /// <summary>Stress test report folders. Bullet Monitor writes them into the user's %LocalAppData%.</summary>
    public List<string> StressDirectories { get; set; } =
        [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FiftyCal", "stress")];

    /// <summary>Also look in C:\Users\*\AppData\Local\FiftyCal\stress (the service runs as SYSTEM, not as the user).</summary>
    public bool ScanUserProfilesForStressTests { get; set; } = true;

    /// <summary>Only stress tests this recent are mentioned.</summary>
    public TimeSpan StressLookBack { get; set; } = TimeSpan.FromDays(30);

    /// <summary>Inventory history written by the agent (Windows build, GPU driver, BIOS, power plan changes). Empty = skip.</summary>
    public string? InventoryDirectory { get; set; } = @"%ProgramData%\FiftyCal\inventory";

    /// <summary>How far before the incident system changes are listed (recent_changes).</summary>
    public TimeSpan ChangesLookBack { get; set; } = TimeSpan.FromDays(30);

    /// <summary>Language the AI is asked to answer in ("For the AI" block).</summary>
    public string AnswerLanguage { get; set; } = "Russian";

    /// <summary>
    /// Size budget of report.md in bytes, so it fits into one chat message. GUESS: ~6000 tokens.
    /// Over the budget, parts are cut in a fixed order and the cut is listed under "Data gaps". report.json is never cut.
    /// </summary>
    public int MarkdownBudgetBytes { get; set; } = 24_000;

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
