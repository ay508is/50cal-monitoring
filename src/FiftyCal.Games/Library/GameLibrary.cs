using System.Text.Json;
using System.Xml.Linq;

namespace FiftyCal.Games.Library;

/// <summary>Where the scanners look. Defaults are the real Windows locations; tests point them at temp folders.</summary>
public sealed record LibraryEnvironment
{
    public IRegistryReader Registry { get; init; } = Registries.System;
    public string ProgramData { get; init; } = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
    /// <summary>Drive roots searched for XboxGames folders.</summary>
    public IReadOnlyList<string> DriveRoots { get; init; } = FixedDrives();
    /// <summary>Extra Steam roots (tests); the registry is used too.</summary>
    public IReadOnlyList<string> SteamRoots { get; init; } = [];
    /// <summary>Look for the main exe and engine in game folders (slower: walks up to 4 levels of each game).</summary>
    public bool DetectExeAndEngine { get; init; } = true;

    private static IReadOnlyList<string> FixedDrives()
    {
        try { return DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).Select(d => d.RootDirectory.FullName).ToList(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }
}

/// <summary>Result of a scan: games plus what went wrong (for the "Games" page and logs).</summary>
public sealed record LibraryScan(List<InstalledGame> Games, List<string> Problems);

/// <summary>
/// Finds installed games of all supported launchers. Each scanner is best effort: a broken manifest or a missing
/// registry key skips that entry, never the whole scan. Games are de-duplicated by install folder.
/// </summary>
public static class GameLibrary
{
    private const string Uninstall64 = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string Uninstall32 = @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string UninstallUser = @"HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    /// <summary>Steam "apps" that are runtimes and tools, not games.</summary>
    private static readonly string[] SteamTools =
        ["Steamworks Common Redistributables", "Steam Linux Runtime", "Proton", "SteamVR", "Steam Controller Configs", "Wallpaper Engine", "Spacewar"];

    public static LibraryScan Scan(LibraryEnvironment? env = null)
    {
        env ??= new LibraryEnvironment();
        var problems = new List<string>();
        var all = new List<InstalledGame>();
        void Run(string name, Func<IEnumerable<InstalledGame>> scan)
        {
            try { all.AddRange(scan()); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or System.Xml.XmlException or FormatException or ArgumentException)
            {
                problems.Add($"{name}: {e.Message}");
            }
        }
        Run(Launchers.Steam, () => Steam(env));
        Run(Launchers.Epic, () => Epic(env));
        Run(Launchers.Gog, () => Gog(env));
        Run(Launchers.Ubisoft, () => Ubisoft(env));
        Run(Launchers.Xbox, () => Xbox(env));
        Run("Uninstall", () => FromUninstall(env));

        var byDir = new Dictionary<string, InstalledGame>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in all)
        {
            var key = Normalize(g.InstallDir);
            if (key.Length == 0 || byDir.ContainsKey(key)) continue; // scanners run in priority order: launcher data beats Uninstall
            byDir[key] = g;
        }
        var games = byDir.Values.Select(g => env.DetectExeAndEngine ? Complete(g) : g)
            .OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        return new LibraryScan(games, problems);
    }

    private static InstalledGame Complete(InstalledGame g)
    {
        if (!Directory.Exists(g.InstallDir)) return g;
        var exe = g.MainExe is { } m && File.Exists(m) ? m : EngineDetector.FindMainExe(g.InstallDir, g.Name);
        return g with { MainExe = exe, Engine = g.Engine ?? EngineDetector.Detect(exe, g.InstallDir) };
    }

    // ---------------- Steam: libraryfolders.vdf + appmanifest_*.acf ----------------

    public static IEnumerable<InstalledGame> Steam(LibraryEnvironment env)
    {
        var roots = new List<string>(env.SteamRoots);
        if (env.Registry.Value(@"HKCU\SOFTWARE\Valve\Steam", "SteamPath") is { Length: > 0 } user) roots.Add(Normalize(user));
        if (env.Registry.Value(@"HKLM\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath") is { Length: > 0 } machine) roots.Add(machine);

        var libraries = new List<string>();
        foreach (var root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(root)) continue;
            libraries.Add(root);
            var vdf = VdfNode.TryLoad(Path.Combine(root, "steamapps", "libraryfolders.vdf"))?.Child("libraryfolders");
            if (vdf is null) continue;
            foreach (var (_, child) in vdf.Children)
                if (child["path"] is { Length: > 0 } p) libraries.Add(p);
            foreach (var (key, value) in vdf.Values) // old format: "1" "D:\\SteamLibrary"
                if (int.TryParse(key, out _) && value.Length > 2) libraries.Add(value);
        }

        foreach (var lib in libraries.Select(Normalize).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var apps = Path.Combine(lib, "steamapps");
            if (!Directory.Exists(apps)) continue;
            foreach (var acf in Directory.EnumerateFiles(apps, "appmanifest_*.acf"))
            {
                var state = VdfNode.TryLoad(acf)?.Child("AppState");
                if (state?["appid"] is not { Length: > 0 } id || state["installdir"] is not { Length: > 0 } folder) continue;
                var name = state["name"] ?? folder;
                if (SteamTools.Any(t => name.StartsWith(t, StringComparison.OrdinalIgnoreCase))) continue;
                var dir = Path.Combine(apps, "common", folder);
                if (!Directory.Exists(dir)) continue;
                yield return new InstalledGame { Id = "steam:" + id, Name = name, Launcher = Launchers.Steam, InstallDir = dir };
            }
        }
    }

    // ---------------- Epic: %ProgramData%\Epic\EpicGamesLauncher\Data\Manifests\*.item (JSON) ----------------

    public static IEnumerable<InstalledGame> Epic(LibraryEnvironment env)
    {
        var dir = Path.Combine(env.ProgramData, "Epic", "EpicGamesLauncher", "Data", "Manifests");
        if (!Directory.Exists(dir)) yield break;
        foreach (var file in Directory.EnumerateFiles(dir, "*.item"))
        {
            InstalledGame? game = null;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllBytes(file));
                var r = doc.RootElement;
                if (Bool(r, "bIsIncompleteInstall")) continue;
                if (r.TryGetProperty("AppCategories", out var cats) && cats.ValueKind == JsonValueKind.Array
                    && !cats.EnumerateArray().Any(c => c.ValueKind == JsonValueKind.String && c.GetString() == "games"))
                    continue; // Unreal Editor, plugins
                if (Str(r, "InstallLocation") is not { Length: > 0 } install || !Directory.Exists(install)) continue;
                var exe = Str(r, "LaunchExecutable") is { Length: > 0 } rel ? Path.Combine(install, rel) : null;
                game = new InstalledGame
                {
                    Id = "epic:" + (Str(r, "AppName") ?? Path.GetFileNameWithoutExtension(file)),
                    Name = Str(r, "DisplayName") ?? Path.GetFileName(install),
                    Launcher = Launchers.Epic,
                    InstallDir = install,
                    MainExe = exe is not null && File.Exists(exe) ? exe : null,
                };
            }
            catch (JsonException) { }
            catch (IOException) { }
            if (game is not null) yield return game;
        }
    }

    // ---------------- GOG: HKLM\SOFTWARE\WOW6432Node\GOG.com\Games\<id> ----------------

    public static IEnumerable<InstalledGame> Gog(LibraryEnvironment env)
    {
        const string root = @"HKLM\SOFTWARE\WOW6432Node\GOG.com\Games";
        foreach (var id in env.Registry.SubKeys(root))
        {
            var key = root + "\\" + id;
            if (env.Registry.Value(key, "dependsOn") is { Length: > 0 }) continue; // DLC
            if (env.Registry.Value(key, "path") is not { Length: > 0 } path || !Directory.Exists(path)) continue;
            var exe = env.Registry.Value(key, "exe");
            yield return new InstalledGame
            {
                Id = "gog:" + id,
                Name = env.Registry.Value(key, "gameName") ?? Path.GetFileName(path),
                Launcher = Launchers.Gog,
                InstallDir = path,
                MainExe = exe is { Length: > 0 } && File.Exists(exe) ? exe : null,
            };
        }
    }

    // ---------------- Ubisoft Connect: HKLM\SOFTWARE\WOW6432Node\Ubisoft\Launcher\Installs\<id> ----------------

    public static IEnumerable<InstalledGame> Ubisoft(LibraryEnvironment env)
    {
        const string root = @"HKLM\SOFTWARE\WOW6432Node\Ubisoft\Launcher\Installs";
        foreach (var id in env.Registry.SubKeys(root))
        {
            if (env.Registry.Value(root + "\\" + id, "InstallDir") is not { Length: > 0 } raw) continue;
            var dir = Normalize(raw);
            if (!Directory.Exists(dir)) continue;
            var name = env.Registry.Value(Uninstall32 + "\\Uplay Install " + id, "DisplayName")
                       ?? env.Registry.Value(Uninstall64 + "\\Uplay Install " + id, "DisplayName")
                       ?? Path.GetFileName(dir);
            yield return new InstalledGame { Id = "ubisoft:" + id, Name = name, Launcher = Launchers.Ubisoft, InstallDir = dir };
        }
    }

    // ---------------- Xbox / Game Pass: <drive>\XboxGames\<Game>\Content\MicrosoftGame.config ----------------

    public static IEnumerable<InstalledGame> Xbox(LibraryEnvironment env)
    {
        foreach (var drive in env.DriveRoots)
        {
            var root = Path.Combine(drive, "XboxGames");
            if (!Directory.Exists(root)) continue;
            foreach (var gameDir in SafeDirs(root))
            {
                var content = Path.Combine(gameDir, "Content");
                var config = Path.Combine(content, "MicrosoftGame.config");
                if (!File.Exists(config)) continue;
                string? name = null, exeName = null;
                try
                {
                    var x = XDocument.Load(config);
                    name = x.Descendants().FirstOrDefault(e => e.Name.LocalName == "ShellVisuals")?.Attribute("DefaultDisplayName")?.Value;
                    exeName = x.Descendants().FirstOrDefault(e => e.Name.LocalName == "Executable")?.Attribute("Name")?.Value;
                }
                catch (System.Xml.XmlException) { }
                catch (IOException) { }
                // Display names can be resource ids like "ms-resource:..." in some packages: fall back to the folder.
                if (name is null || name.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)) name = Path.GetFileName(gameDir);
                var exe = exeName is { Length: > 0 } ? Path.Combine(content, exeName) : null;
                yield return new InstalledGame
                {
                    Id = "xbox:" + Path.GetFileName(gameDir), Name = name, Launcher = Launchers.Xbox, InstallDir = content,
                    MainExe = exe is not null && File.Exists(exe) ? exe : null,
                };
            }
        }
    }

    // ---------------- EA app, Battle.net, HoYoPlay, Riot, Rockstar: Windows "Uninstall" entries by publisher ----------------

    private static readonly (string Publisher, string Launcher, string[] SkipNames)[] Publishers =
    [
        ("Electronic Arts", Launchers.Ea, ["EA app", "Origin", "EA Desktop"]),
        ("Blizzard Entertainment", Launchers.BattleNet, ["Battle.net"]),
        ("miHoYo", Launchers.HoYoPlay, ["HoYoPlay", "launcher"]),
        ("COGNOSPHERE", Launchers.HoYoPlay, ["HoYoPlay", "launcher"]),
        ("HoYoverse", Launchers.HoYoPlay, ["HoYoPlay", "launcher"]),
        ("Riot Games", Launchers.Riot, ["Riot Client", "Riot Vanguard"]),
        ("Rockstar Games", Launchers.Rockstar, ["Rockstar Games Launcher", "Rockstar Games Social Club"]),
    ];

    public static IEnumerable<InstalledGame> FromUninstall(LibraryEnvironment env)
    {
        foreach (var root in new[] { Uninstall64, Uninstall32, UninstallUser })
        {
            foreach (var sub in env.Registry.SubKeys(root))
            {
                var key = root + "\\" + sub;
                var publisher = env.Registry.Value(key, "Publisher") ?? "";
                var match = Publishers.FirstOrDefault(p => publisher.Contains(p.Publisher, StringComparison.OrdinalIgnoreCase));
                if (match.Launcher is null) continue;
                var name = env.Registry.Value(key, "DisplayName");
                if (name is null || match.SkipNames.Any(s => name.Equals(s, StringComparison.OrdinalIgnoreCase) || name.EndsWith(" " + s, StringComparison.OrdinalIgnoreCase)))
                    continue;
                var dir = env.Registry.Value(key, "InstallLocation")?.Trim('"');
                if (dir is not { Length: > 0 } || !Directory.Exists(dir)) continue;
                var icon = env.Registry.Value(key, "DisplayIcon")?.Split(',')[0].Trim('"');
                yield return new InstalledGame
                {
                    Id = "uninstall:" + sub, Name = name, Launcher = match.Launcher, InstallDir = dir,
                    MainExe = icon is not null && icon.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(icon)
                              && !Path.GetFileName(icon).StartsWith("unins", StringComparison.OrdinalIgnoreCase) ? icon : null,
                };
            }
        }
    }

    // ---------------- helpers ----------------

    internal static string Normalize(string path)
    {
        try { return Path.GetFullPath(path.Trim().Trim('"')).TrimEnd('\\', '/'); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return ""; }
    }

    private static IEnumerable<string> SafeDirs(string dir)
    {
        try { return Directory.EnumerateDirectories(dir).ToList(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool Bool(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
}
