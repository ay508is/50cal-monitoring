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

    /// <summary>
    /// A process whose frames stopped arriving this long ago is not "the current game" any more (overlay shows nothing).
    /// Must be well above ETW delivery latency (frames arrive in ~1 s batches).
    /// </summary>
    public TimeSpan StaleAfter { get; set; } = TimeSpan.FromSeconds(3);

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

    /// <summary>
    /// Processes whose frames are always ignored: desktop compositor, our own overlay, browsers, IDEs, chat and other
    /// Electron apps, launchers, streaming tools. Exe names, case-insensitive. Also passed to PresentMon as --exclude,
    /// so their frames are not even produced. Values from appsettings.json are added to this list.
    /// </summary>
    public List<string> ExcludeProcesses { get; set; } =
    [
        // Windows shell
        "dwm.exe", "explorer.exe", "TextInputHost.exe", "SearchHost.exe", "SearchApp.exe", "StartMenuExperienceHost.exe",
        "ShellExperienceHost.exe", "ApplicationFrameHost.exe", "LockApp.exe", "SystemSettings.exe", "Photos.exe",
        "msedgewebview2.exe", "WidgetBoard.exe", "Widgets.exe", "GameBar.exe", "XboxPcApp.exe",
        // ourselves
        "FiftyCal.Overlay.exe", "FiftyCal.Agent.exe", "FiftyCal.Dashboard.exe",
        // live wallpapers: Wallpaper Engine lives in steamapps\common, so the path rule took it for a game and its FPS
        // (or "FPS 0, frozen" while it pauses behind a fullscreen game) reached the overlay and the logs
        "wallpaper32.exe", "wallpaper64.exe", "webwallpaper32.exe", "ui32.exe", "Lively.exe", "Livelywpf.exe", "Lively.UI.WinUI.exe",
        // frame generation / scaling tools present their own frames on top of the game
        "LosslessScaling.exe",
        // browsers
        "chrome.exe", "msedge.exe", "firefox.exe", "opera.exe", "opera_gx.exe", "brave.exe", "vivaldi.exe", "browser.exe",
        "yandex.exe", "arc.exe", "iexplore.exe", "waterfox.exe", "librewolf.exe", "thorium.exe", "chromium.exe",
        // IDEs, editors, AI and office apps (many are Electron)
        "Code.exe", "Code - Insiders.exe", "Cursor.exe", "Windsurf.exe", "claude.exe", "ChatGPT.exe",
        "devenv.exe", "rider64.exe", "idea64.exe", "pycharm64.exe", "webstorm64.exe", "clion64.exe", "studio64.exe",
        "Notion.exe", "Obsidian.exe", "Figma.exe", "WINWORD.EXE", "EXCEL.EXE", "POWERPNT.EXE", "OUTLOOK.EXE", "olk.exe",
        // chat, music, video
        "Discord.exe", "Slack.exe", "Teams.exe", "ms-teams.exe", "Telegram.exe", "WhatsApp.exe", "Zoom.exe", "Spotify.exe",
        "vlc.exe", "mpc-hc64.exe", "mpc-be64.exe", "PotPlayerMini64.exe", "mpv.exe", "Video.UI.exe",
        "Microsoft.Media.Player.exe", "wmplayer.exe", "kodi.exe", "plex.exe", "Plex.exe", "Stremio.exe", "Netflix.exe", "AIMP.exe",
        // launchers (the games they start are separate processes)
        "steamwebhelper.exe", "steam.exe", "EpicGamesLauncher.exe", "EpicWebHelper.exe", "Battle.net.exe", "EADesktop.exe",
        "GalaxyClient.exe", "upc.exe", "UbisoftConnect.exe", "RiotClientUx.exe", "RiotClientServices.exe",
        "Playnite.DesktopApp.exe", "Playnite.FullscreenApp.exe", "HoYoPlay.exe",
        "RockstarLauncher.exe", "LeagueClientUx.exe", "LeagueClientUxRender.exe", "wgc.exe", "Lutris.exe", "heroic.exe",
        // overlays, capture, tuning
        "obs64.exe", "obs32.exe", "NVIDIA Overlay.exe", "NVIDIA App.exe", "nvcontainer.exe", "RadeonSoftware.exe",
        "MSIAfterburner.exe", "RTSS.exe", "PresentMon.exe", "CapFrameX.exe", "ArmouryCrate.exe",
        "GameOverlayUI.exe", "NVIDIA Share.exe", "Medal.exe", "Overwolf.exe", "SteelSeriesGG.exe", "FPSMonitor.exe",
    ];

    /// <summary>
    /// Report FPS only for games (default). A process that is not in <see cref="ExcludeProcesses"/> counts as a game if
    /// 1) it is in <see cref="GameProcesses"/>, or 2) runs from a game library folder (<see cref="GamePathHints"/>), or
    /// 3) has game engine files next to its exe (Unity, Unreal, Godot...), or 4) presents fullscreen / independent flip
    /// ("Hardware: ..." present mode), or 5) presents steadily for <see cref="SteadyWindow"/> at <see cref="SteadyMinFps"/>
    /// or more, windowed or not. Electron / CEF apps are never games by rules 4 and 5.
    /// Once a process is a game it stays one until it exits.
    /// false = every process that presents frames (except <see cref="ExcludeProcesses"/>).
    /// </summary>
    public bool GamesOnly { get; set; } = true;

    /// <summary>
    /// Exe names always treated as games, e.g. a game you play in a small window. Case-insensitive.
    /// Values from appsettings.json are added to this list.
    /// </summary>
    public List<string> GameProcesses { get; set; } =
    [
        // HoYoverse games run with anti-cheat and admin rights; if their exe path cannot be read, the name still works.
        "GenshinImpact.exe", "YuanShen.exe", "StarRail.exe", "ZenlessZoneZero.exe", "BH3.exe",
    ];

    /// <summary>
    /// Rule 5 of <see cref="GamesOnly"/>: a process that presents frames this long without pauses is a game even windowed
    /// and from an unknown folder. Frames that arrive before the decision are not counted. Zero turns the rule off.
    /// </summary>
    public TimeSpan SteadyWindow { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Minimum average FPS over <see cref="SteadyWindow"/> for rule 5 (frames must also come in 80% of its seconds).</summary>
    public double SteadyMinFps { get; set; } = 15;

    /// <summary>Path fragments of game libraries: an exe under one of them is a game even when windowed. Case-insensitive.</summary>
    public List<string> GamePathHints { get; set; } =
    [
        @"\steamapps\common\", @"\Epic Games\", @"\GOG Galaxy\Games\", @"\GOG Games\", @"\XboxGames\", @"\ModifiableWindowsApps\",
        @"\Riot Games\", @"\Ubisoft Game Launcher\games\", @"\EA Games\", @"\Origin Games\", @"\Rockstar Games\",
        @"\HoYoPlay\games\", @"\miHoYo Launcher\games\", @"\Genshin Impact\", @"\Wargaming.net\GameCenter\Games\",
        @"\Battle.net\Games\", @"\Amazon Games\Library\", @"\itch\apps\",
    ];

    /// <summary>
    /// Also measure GPU busy time per frame (more ETW events, a bit more CPU). On since 0.5: the session report splits every
    /// frame into CPU-limited / GPU-limited from it (performance budget). Set false on very weak PCs.
    /// </summary>
    public bool TrackGpu { get; set; } = true;

    /// <summary>Delay before restarting PresentMon after it exits; doubles on each failure up to 5 minutes.</summary>
    public TimeSpan RestartDelay { get; set; } = TimeSpan.FromSeconds(5);

    public string ResolvedPresentMonPath =>
        Path.GetFullPath(Environment.ExpandEnvironmentVariables(PresentMonPath), AppContext.BaseDirectory);
}
