namespace FiftyCal.Fps;

/// <summary>Settings for FPS capture, section "Fps" in appsettings.json.</summary>
public sealed class FpsOptions
{
    public const string SectionName = "Fps";

    /// <summary>Turn FPS capture on/off. Off = PresentMon is never started.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Path to the PresentMon console exe. Environment variables are expanded; a relative path is resolved from the exe folder.
    /// The build puts PresentMon into tools\PresentMon\PresentMon.exe next to FiftyCal.Agent.exe.
    /// </summary>
    public string PresentMonPath { get; set; } = @"tools\PresentMon\PresentMon.exe";

    /// <summary>ETW session name. Distinct from PresentMon's default, so a user's own PresentMon/CapFrameX keeps working.</summary>
    public string SessionName { get; set; } = "FiftyCal_PresentMon";

    /// <summary>Window for FPS, average/max frame time and stutters (what the overlay shows).</summary>
    public TimeSpan StatsWindow { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Window for 1% / 0.1% lows. Longer than <see cref="StatsWindow"/>: a 1% low over 1 s is just the worst frame or two.</summary>
    public TimeSpan LowsWindow { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>A process that has not presented for this long is not "the current game" any more (overlay shows nothing).</summary>
    public TimeSpan StaleAfter { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// While a tracked game is still running but presents no frames, report FPS 0 for this long.
    /// This is how a freeze/hang becomes visible in the black box ("FPS fell to 0 eight seconds before the crash").
    /// </summary>
    public TimeSpan FreezeHold { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Stutter = a frame longer than StutterFactor × the median frame time AND at least StutterMinExtraMs longer than the median.
    /// GUESS: 2× is the usual definition (CapFrameX, FrameView); the absolute margin keeps 240+ FPS jitter from counting.
    /// </summary>
    public double StutterFactor { get; set; } = 2.0;

    public double StutterMinExtraMs { get; set; } = 8;

    /// <summary>How many games/apps get their FPS written to metrics each tick (the most likely game first).</summary>
    public int MaxReportedProcesses { get; set; } = 2;

    /// <summary>Processes whose frames are ignored (desktop compositor, our own overlay, launchers...). Exe names, case-insensitive.</summary>
    public List<string> ExcludeProcesses { get; set; } =
    [
        "dwm.exe", "explorer.exe", "FiftyCal.Overlay.exe", "FiftyCal.Agent.exe", "TextInputHost.exe", "SearchHost.exe",
        "StartMenuExperienceHost.exe", "ShellExperienceHost.exe", "ApplicationFrameHost.exe", "LockApp.exe",
    ];

    /// <summary>Also measure GPU busy time per frame (more ETW events, a bit more CPU). Off by default to stay lightweight.</summary>
    public bool TrackGpu { get; set; }

    /// <summary>Delay before restarting PresentMon after it exits; doubles on each failure up to 5 minutes.</summary>
    public TimeSpan RestartDelay { get; set; } = TimeSpan.FromSeconds(5);

    public string ResolvedPresentMonPath =>
        Path.GetFullPath(Environment.ExpandEnvironmentVariables(PresentMonPath), AppContext.BaseDirectory);
}
