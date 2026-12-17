using FiftyCal.Games.Library;

namespace FiftyCal.Games.Tests;

public class LibraryTests
{
    private static LibraryEnvironment Env(TempDir t, MemoryRegistry? reg = null, bool detect = false) => new()
    {
        Registry = reg ?? new MemoryRegistry(), ProgramData = t.Path("ProgramData"), DriveRoots = [t.Path("drive")], DetectExeAndEngine = detect,
    };

    [Fact]
    public void Vdf_reads_nested_blocks_escapes_and_comments()
    {
        var v = VdfNode.Parse("""
            // comment
            "libraryfolders"
            {
                "0" { "path" "C:\\Program Files (x86)\\Steam" "apps" { "730" "123" } }
                "1" { "path" "D:\\SteamLibrary" }
            }
            """);
        var lf = v.Child("libraryfolders")!;
        Assert.Equal(@"C:\Program Files (x86)\Steam", lf.Child("0")!["path"]);
        Assert.Equal("123", lf.Child("0")!.Child("apps")!["730"]);
        Assert.Equal(@"D:\SteamLibrary", lf.Child("1")!["path"]);
    }

    [Fact]
    public void Steam_finds_games_in_all_libraries_and_skips_tools()
    {
        using var t = new TempDir();
        var main = t.Dir("Steam");
        var second = t.Dir("SteamLibrary");
        t.Make(@"Steam\steamapps\libraryfolders.vdf", $$"""
            "libraryfolders" { "0" { "path" "{{main.Replace("\\", "\\\\")}}" } "1" { "path" "{{second.Replace("\\", "\\\\")}}" } }
            """);
        t.Make(@"Steam\steamapps\appmanifest_1091500.acf", """ "AppState" { "appid" "1091500" "name" "Cyberpunk 2077" "installdir" "Cyberpunk 2077" } """);
        t.Dir(@"Steam\steamapps\common\Cyberpunk 2077");
        t.Make(@"SteamLibrary\steamapps\appmanifest_228980.acf", """ "AppState" { "appid" "228980" "name" "Steamworks Common Redistributables" "installdir" "Steamworks Shared" } """);
        t.Dir(@"SteamLibrary\steamapps\common\Steamworks Shared");
        t.Make(@"SteamLibrary\steamapps\appmanifest_570.acf", """ "AppState" { "appid" "570" "name" "Dota 2" "installdir" "dota 2 beta" } """);
        t.Dir(@"SteamLibrary\steamapps\common\dota 2 beta");
        // Manifest of a game whose folder is gone: skipped.
        t.Make(@"SteamLibrary\steamapps\appmanifest_1.acf", """ "AppState" { "appid" "1" "name" "Gone" "installdir" "Gone" } """);

        var reg = new MemoryRegistry().Set(@"HKCU\SOFTWARE\Valve\Steam", "SteamPath", main.Replace('\\', '/'));
        var games = GameLibrary.Steam(Env(t, reg)).OrderBy(g => g.Name).ToList();

        Assert.Equal(["Cyberpunk 2077", "Dota 2"], games.Select(g => g.Name));
        Assert.Equal("steam:1091500", games[0].Id);
        Assert.All(games, g => Assert.Equal(Launchers.Steam, g.Launcher));
    }

    [Fact]
    public void Epic_reads_manifests_and_skips_non_games_and_incomplete()
    {
        using var t = new TempDir();
        var game = t.Dir("Epic\\Fortnite");
        t.Make(@"Epic\Fortnite\FortniteGame\Binaries\Win64\FortniteClient-Win64-Shipping.exe", size: 10);
        var manifests = @"ProgramData\Epic\EpicGamesLauncher\Data\Manifests\";
        string J(string s) => s.Replace("\\", "\\\\");
        t.Make(manifests + "a.item", $$"""{"DisplayName":"Fortnite","InstallLocation":"{{J(game)}}","LaunchExecutable":"FortniteGame/Binaries/Win64/FortniteClient-Win64-Shipping.exe","AppName":"Fortnite","AppCategories":["public","games","applications"]}""");
        t.Make(manifests + "b.item", $$"""{"DisplayName":"Unreal Engine","InstallLocation":"{{J(game)}}","AppName":"UE_5.4","AppCategories":["engines"]}""");
        t.Make(manifests + "c.item", $$"""{"DisplayName":"Half","InstallLocation":"{{J(game)}}","AppName":"X","bIsIncompleteInstall":true}""");
        t.Make(manifests + "broken.item", "{ not json");

        var games = GameLibrary.Epic(Env(t)).ToList();

        var g = Assert.Single(games);
        Assert.Equal("Fortnite", g.Name);
        Assert.Equal("epic:Fortnite", g.Id);
        Assert.EndsWith("FortniteClient-Win64-Shipping.exe", g.MainExe);
    }

    [Fact]
    public void Gog_ubisoft_and_uninstall_entries_come_from_the_registry()
    {
        using var t = new TempDir();
        var witcher = t.Dir("GOG\\Witcher 3");
        var ac = t.Dir("Ubisoft\\AC Mirage");
        var bf = t.Dir("EA\\Battlefield 2042");
        var genshin = t.Dir("HoYoPlay\\Genshin Impact");
        var reg = new MemoryRegistry()
            .Set(@"HKLM\SOFTWARE\WOW6432Node\GOG.com\Games\1207664643", "gameName", "The Witcher 3")
            .Set(@"HKLM\SOFTWARE\WOW6432Node\GOG.com\Games\1207664643", "path", witcher)
            .Set(@"HKLM\SOFTWARE\WOW6432Node\GOG.com\Games\1495134320", "gameName", "DLC")
            .Set(@"HKLM\SOFTWARE\WOW6432Node\GOG.com\Games\1495134320", "path", witcher)
            .Set(@"HKLM\SOFTWARE\WOW6432Node\GOG.com\Games\1495134320", "dependsOn", "1207664643")
            .Set(@"HKLM\SOFTWARE\WOW6432Node\Ubisoft\Launcher\Installs\5595", "InstallDir", ac.Replace('\\', '/') + "/")
            .Set(@"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Uplay Install 5595", "DisplayName", "Assassin's Creed Mirage")
            .Set(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{BF}", "DisplayName", "Battlefield 2042")
            .Set(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{BF}", "Publisher", "Electronic Arts")
            .Set(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{BF}", "InstallLocation", bf)
            .Set(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{EA}", "DisplayName", "EA app")
            .Set(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{EA}", "Publisher", "Electronic Arts")
            .Set(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{EA}", "InstallLocation", bf)
            .Set(@"HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Genshin", "DisplayName", "Genshin Impact")
            .Set(@"HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Genshin", "Publisher", "COGNOSPHERE PTE. LTD.")
            .Set(@"HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Genshin", "InstallLocation", genshin)
            .Set(@"HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Notepad", "DisplayName", "Notepad++")
            .Set(@"HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Notepad", "InstallLocation", genshin);

        var scan = GameLibrary.Scan(Env(t, reg));

        Assert.Empty(scan.Problems);
        Assert.Equal(["Assassin's Creed Mirage", "Battlefield 2042", "Genshin Impact", "The Witcher 3"], scan.Games.Select(g => g.Name));
        Assert.Equal(Launchers.Ubisoft, scan.Games[0].Launcher);
        Assert.Equal(Launchers.Ea, scan.Games[1].Launcher);
        Assert.Equal(Launchers.HoYoPlay, scan.Games[2].Launcher);
        Assert.Equal(Launchers.Gog, scan.Games[3].Launcher);
    }

    [Fact]
    public void Xbox_reads_microsoft_game_config()
    {
        using var t = new TempDir();
        t.Make(@"drive\XboxGames\Forza Horizon 5\Content\MicrosoftGame.config", """
            <?xml version="1.0" encoding="utf-8"?>
            <Game configVersion="1"><Identity Name="Microsoft.SunriseBaseGame" /><ExecutableList><Executable Name="ForzaHorizon5.exe" Id="Game" /></ExecutableList>
            <ShellVisuals DefaultDisplayName="Forza Horizon 5" /></Game>
            """);
        t.Make(@"drive\XboxGames\Forza Horizon 5\Content\ForzaHorizon5.exe", size: 5);

        var g = Assert.Single(GameLibrary.Xbox(Env(t)));
        Assert.Equal("Forza Horizon 5", g.Name);
        Assert.EndsWith("ForzaHorizon5.exe", g.MainExe);
    }

    [Fact]
    public void Same_folder_from_two_sources_is_one_game_and_launcher_data_wins()
    {
        using var t = new TempDir();
        var dir = t.Dir("Games\\X");
        var reg = new MemoryRegistry()
            .Set(@"HKLM\SOFTWARE\WOW6432Node\GOG.com\Games\1", "gameName", "X (GOG)")
            .Set(@"HKLM\SOFTWARE\WOW6432Node\GOG.com\Games\1", "path", dir + Path.DirectorySeparatorChar)
            .Set(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\X", "DisplayName", "X (uninstall)")
            .Set(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\X", "Publisher", "Rockstar Games")
            .Set(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\X", "InstallLocation", dir);

        var g = Assert.Single(GameLibrary.Scan(Env(t, reg)).Games);
        Assert.Equal("X (GOG)", g.Name);
    }

    [Fact]
    public void Main_exe_skips_helpers_and_prefers_unreal_shipping_binary()
    {
        using var t = new TempDir();
        t.Make(@"G\Launcher.exe", size: 100);
        t.Make(@"G\unins000.exe", size: 5000);
        t.Make(@"G\Engine\Binaries\Win64\CrashReportClient.exe", size: 9000);
        t.Make(@"G\MyGame\Binaries\Win64\MyGame-Win64-Shipping.exe", size: 50);
        t.Dir(@"G\MyGame\Content\Paks");

        var exe = EngineDetector.FindMainExe(t.Path("G"));

        Assert.EndsWith("MyGame-Win64-Shipping.exe", exe);
        Assert.Equal(EngineDetector.Unreal, EngineDetector.Detect(exe));
        Assert.Equal("MyGame", EngineDetector.UnrealProjectName(exe!));
        Assert.Equal("MyGame", EngineDetector.UnrealProjectName(t.Path("G", "Launcher.exe")));
    }

    [Fact]
    public void Main_exe_without_engine_hints_is_the_biggest_or_the_one_named_like_the_game()
    {
        using var t = new TempDir();
        t.Make(@"G\small.exe", size: 10);
        t.Make(@"G\big.exe", size: 1000);
        t.Make(@"G\bin\Hollow Knight.exe", size: 20);
        t.Make(@"G\Hollow Knight_Data\app.info", "Team Cherry\nHollow Knight");

        Assert.EndsWith("big.exe", EngineDetector.FindMainExe(t.Path("G")));
        Assert.EndsWith("Hollow Knight.exe", EngineDetector.FindMainExe(t.Path("G"), "Hollow Knight"));
    }

    [Fact]
    public void Unity_is_detected_and_app_info_read()
    {
        using var t = new TempDir();
        var exe = t.Make(@"G\Hollow Knight.exe", size: 10);
        t.Make(@"G\UnityPlayer.dll", size: 1);
        t.Make(@"G\Hollow Knight_Data\app.info", "Team Cherry\nHollow Knight\n");

        Assert.Equal(EngineDetector.Unity, EngineDetector.Detect(exe));
        Assert.Equal(("Team Cherry", "Hollow Knight"), EngineDetector.UnityAppInfo(exe));
    }
}
