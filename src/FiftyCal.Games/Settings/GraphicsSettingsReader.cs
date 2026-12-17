using FiftyCal.Core.Games;
using FiftyCal.Games.Library;

namespace FiftyCal.Games.Settings;

/// <summary>A Windows user whose settings may hold the game's config: profile folder and registry root ("HKCU" or "HKU\&lt;SID&gt;").</summary>
public sealed record UserProfile(string ProfileDir, string RegistryRoot)
{
    public string LocalAppData => Path.Combine(ProfileDir, "AppData", "Local");

    /// <summary>The user running this process (Bullet Monitor).</summary>
    public static UserProfile Current => new(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "HKCU");

    /// <summary>
    /// Users with a loaded registry hive (logged on), for the service that runs as SYSTEM: HKU\S-1-5-21-... plus the
    /// profile folder from ProfileList.
    /// </summary>
    public static List<UserProfile> LoggedOn(IRegistryReader registry)
    {
        var list = new List<UserProfile>();
        foreach (var sid in registry.SubKeys("HKU"))
        {
            if (!sid.StartsWith("S-1-5-21-", StringComparison.Ordinal) || sid.EndsWith("_Classes", StringComparison.OrdinalIgnoreCase)) continue;
            var dir = registry.Value(@"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\" + sid, "ProfileImagePath");
            if (dir is { Length: > 0 } && Directory.Exists(dir)) list.Add(new UserProfile(dir, @"HKU\" + sid));
        }
        return list;
    }
}

/// <summary>
/// Reads graphics settings from the game's own config: Unreal Engine (GameUserSettings.ini + Engine.ini [SystemSettings])
/// and Unity (PlayerPrefs in the registry). Read only: nothing here changes a game.
/// </summary>
public static class GraphicsSettingsReader
{
    private static readonly string[] UnrealPlatforms = ["Windows", "WindowsNoEditor", "WinGDK", "WindowsClient", "WindowsServer"];

    private static readonly string[] Levels = ["Low", "Medium", "High", "Epic", "Cinematic"];

    /// <summary>Scalability groups in the order they matter for FPS.</summary>
    private static readonly (string Key, string Label)[] ScalabilityGroups =
    [
        ("sg.ResolutionQuality", "Resolution scale, %"),
        ("sg.ViewDistanceQuality", "View distance"),
        ("sg.ShadowQuality", "Shadows"),
        ("sg.GlobalIlluminationQuality", "Global illumination"),
        ("sg.ReflectionQuality", "Reflections"),
        ("sg.PostProcessQuality", "Post-processing"),
        ("sg.TextureQuality", "Textures"),
        ("sg.EffectsQuality", "Effects"),
        ("sg.FoliageQuality", "Foliage"),
        ("sg.ShadingQuality", "Shading"),
        ("sg.AntiAliasingQuality", "Anti-aliasing"),
    ];

    private static readonly (string Key, string Label)[] UnrealGeneral =
    [
        ("ResolutionSizeX", "Resolution width"),
        ("ResolutionSizeY", "Resolution height"),
        ("FullscreenMode", "Window mode"),
        ("bUseVSync", "V-Sync"),
        ("FrameRateLimit", "Frame rate limit"),
        ("bUseDynamicResolution", "Dynamic resolution"),
    ];

    private const int MaxEngineIniEntries = 30;

    /// <summary>Section and key in GameUserSettings.ini of a setting by its report name ("Shadows" → ScalabilityGroups, sg.ShadowQuality).</summary>
    public static (string Section, string Key)? UnrealKey(string label)
    {
        foreach (var (key, l) in ScalabilityGroups)
            if (l == label) return ("ScalabilityGroups", key);
        foreach (var (key, l) in UnrealGeneral)
            if (l == label) return (UnrealConfigWriter.DefaultSettingsSection, key);
        return null;
    }

    /// <summary>The GameUserSettings.ini the game uses now (newest of the known folders), or null.</summary>
    public static string? UnrealSettingsFile(string exePath, IReadOnlyList<UserProfile> users) =>
        EngineDetector.UnrealProjectName(exePath) is { } project && UnrealConfigDirs(project, users).FirstOrDefault() is { } dir
            ? Path.Combine(dir, "GameUserSettings.ini") : null;

    public static GameGraphics Read(string? exePath, string? engine, IReadOnlyList<UserProfile> users, IRegistryReader? registry = null)
    {
        registry ??= Registries.System;
        if (exePath is null) return new GameGraphics { Engine = engine, Notes = ["Main exe of the game not found: config not read"] };
        engine ??= EngineDetector.Detect(exePath);
        return engine switch
        {
            EngineDetector.Unreal => Unreal(exePath, users),
            EngineDetector.Unity => Unity(exePath, users, registry),
            null => new GameGraphics { Notes = ["Engine not recognised: the game's own graphics config is not read"] },
            _ => new GameGraphics { Engine = engine, Notes = [$"Reading {engine} configs is not supported yet"] },
        };
    }

    // ---------------- Unreal Engine ----------------

    /// <summary>Config folders where an Unreal game may keep GameUserSettings.ini, newest first.</summary>
    public static List<string> UnrealConfigDirs(string project, IReadOnlyList<UserProfile> users)
    {
        var dirs = new List<string>();
        foreach (var u in users)
        {
            foreach (var root in new[]
                     {
                         Path.Combine(u.LocalAppData, project, "Saved", "Config"),
                         Path.Combine(u.ProfileDir, "Documents", "My Games", project, "Saved", "Config"),
                         Path.Combine(u.ProfileDir, "OneDrive", "Documents", "My Games", project, "Saved", "Config"),
                     })
            {
                foreach (var p in UnrealPlatforms)
                {
                    var d = Path.Combine(root, p);
                    if (File.Exists(Path.Combine(d, "GameUserSettings.ini"))) dirs.Add(d);
                }
            }
        }
        return dirs.OrderByDescending(d => SafeTime(Path.Combine(d, "GameUserSettings.ini"))).ToList();
    }

    public static GameGraphics Unreal(string exePath, IReadOnlyList<UserProfile> users)
    {
        var project = EngineDetector.UnrealProjectName(exePath);
        if (project is null)
            return new GameGraphics { Engine = EngineDetector.Unreal, Notes = ["Unreal project folder not found next to the exe"] };
        var dir = UnrealConfigDirs(project, users).FirstOrDefault();
        if (dir is null)
            return new GameGraphics { Engine = EngineDetector.Unreal, Notes = [$"No GameUserSettings.ini for '{project}' yet (the game writes it on first exit)"] };

        var file = Path.Combine(dir, "GameUserSettings.ini");
        var ini = IniFile.TryLoad(file);
        var settings = new List<NameValue>();
        if (ini is not null)
        {
            foreach (var (key, label) in UnrealGeneral)
                if (ini.Get(null, key) is { } v) settings.Add(new NameValue(label, UnrealGeneralValue(key, v)));
            foreach (var (key, label) in ScalabilityGroups)
                if (ini.Get("ScalabilityGroups", key) is { } v) settings.Add(new NameValue(label, key == "sg.ResolutionQuality" ? v : LevelName(v)));
        }
        var engineIni = IniFile.TryLoad(Path.Combine(dir, "Engine.ini"));
        if (engineIni is not null)
            foreach (var (key, value) in engineIni.Section("SystemSettings").Take(MaxEngineIniEntries))
                settings.Add(new NameValue("Engine.ini " + key, value));

        return new GameGraphics { Engine = EngineDetector.Unreal, ConfigFile = Private(file, users), Settings = settings };
    }

    public static string LevelName(string value) =>
        int.TryParse(value, out var i) && i >= 0 && i < Levels.Length ? $"{i} ({Levels[i]})" : value;

    private static string UnrealGeneralValue(string key, string v) => key switch
    {
        "FullscreenMode" => v switch { "0" => "0 (Fullscreen)", "1" => "1 (Borderless window)", "2" => "2 (Windowed)", _ => v },
        "FrameRateLimit" when double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var f) && f <= 0 => "none",
        _ => v,
    };

    // ---------------- Unity: HKCU\Software\<Company>\<Product> ----------------

    private static readonly (string Prefix, string Label)[] UnityKeys =
    [
        ("Screenmanager Resolution Width", "Resolution width"),
        ("Screenmanager Resolution Height", "Resolution height"),
        ("Screenmanager Fullscreen mode", "Window mode"),
        ("UnityGraphicsQuality", "Quality level index"),
    ];

    public static GameGraphics Unity(string exePath, IReadOnlyList<UserProfile> users, IRegistryReader registry)
    {
        if (EngineDetector.UnityAppInfo(exePath) is not { } info)
            return new GameGraphics { Engine = EngineDetector.Unity, Notes = ["Unity app.info not found: company/product unknown"] };
        foreach (var u in users)
        {
            var key = $@"{u.RegistryRoot}\Software\{info.Company}\{info.Product}";
            var names = registry.ValueNames(key);
            if (names.Count == 0) continue;
            var settings = new List<NameValue>();
            foreach (var (prefix, label) in UnityKeys)
            {
                var name = names.FirstOrDefault(n => n.StartsWith(prefix + "_h", StringComparison.OrdinalIgnoreCase) || n.Equals(prefix, StringComparison.OrdinalIgnoreCase));
                if (name is null || registry.Value(key, name) is not { } v) continue;
                if (prefix == "Screenmanager Fullscreen mode")
                    v = v switch { "0" => "0 (Exclusive fullscreen)", "1" => "1 (Borderless fullscreen)", "2" => "2 (Maximized window)", "3" => "3 (Windowed)", _ => v };
                settings.Add(new NameValue(label, v));
            }
            return new GameGraphics
            {
                Engine = EngineDetector.Unity, ConfigFile = $@"{(u.RegistryRoot == "HKCU" ? "HKCU" : "HKU\\%USER%")}\Software\{info.Company}\{info.Product}",
                Settings = settings,
                Notes = settings.Count < names.Count ? ["Other Unity PlayerPrefs are game-specific and not decoded"] : [],
            };
        }
        return new GameGraphics { Engine = EngineDetector.Unity, Notes = ["No Unity PlayerPrefs for this game yet"] };
    }

    // ---------------- helpers ----------------

    /// <summary>Hides the user name: C:\Users\Artem\AppData\... → %USERPROFILE%\AppData\...</summary>
    public static string Private(string path, IReadOnlyList<UserProfile> users)
    {
        foreach (var u in users)
            if (u.ProfileDir.Length > 3 && path.StartsWith(u.ProfileDir, StringComparison.OrdinalIgnoreCase))
                return "%USERPROFILE%" + path[u.ProfileDir.Length..];
        return path;
    }

    private static DateTime SafeTime(string file)
    {
        try { return File.GetLastWriteTimeUtc(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return DateTime.MinValue; }
    }
}
