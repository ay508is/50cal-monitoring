using Avalonia.Threading;
using FiftyCal.Dashboard.Services;
using FiftyCal.Dashboard.ViewModels;
using FiftyCal.Games.Driver;
using FiftyCal.Games.Library;
using FiftyCal.Games.Settings;
using C = FiftyCal.Games.Driver.DriverSettingCatalog;

namespace FiftyCal.Dashboard.Tests;

/// <summary>Игры на ноутбуке пользователя для страницы «Игры»: лаунчеры, конфиг Unreal и профили драйвера в памяти.</summary>
internal static class DemoGames
{
    public static (GamesViewModel Vm, MemoryDriverStore Driver) Create(string root, string? sessionsDir = null, List<string>? toasts = null)
    {
        string Exe(string rel)
        {
            var full = Path.Combine(root, "games", rel.Replace('\\', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllBytes(full, [0]);
            return full;
        }
        InstalledGame G(string id, string name, string launcher, string dir, string? exe, string? engine) => new()
        {
            Id = id, Name = name, Launcher = launcher, InstallDir = Path.Combine(root, "games", dir), MainExe = exe is null ? null : Exe(exe), Engine = engine,
        };

        var games = new List<InstalledGame>
        {
            G("steam:1091500", "Cyberpunk 2077", Launchers.Steam, "Cyberpunk 2077", @"Cyberpunk 2077\bin\x64\Cyberpunk2077.exe", null),
            G("steam:1643320", "S.T.A.L.K.E.R. 2: Heart of Chornobyl", Launchers.Steam, "Stalker2", @"Stalker2\Stalker2\Binaries\Win64\Stalker2-Win64-Shipping.exe", EngineDetector.Unreal),
            G("steam:1245620", "ELDEN RING", Launchers.Steam, "ELDEN RING", @"ELDEN RING\Game\eldenring.exe", null),
            G("epic:Fortnite", "Fortnite", Launchers.Epic, "Fortnite", @"Fortnite\FortniteGame\Binaries\Win64\FortniteClient-Win64-Shipping.exe", EngineDetector.Unreal),
            G("uninstall:Genshin", "Genshin Impact", Launchers.HoYoPlay, "Genshin Impact", @"Genshin Impact\Genshin Impact game\GenshinImpact.exe", EngineDetector.Unity),
            G("xbox:Forza Horizon 5", "Forza Horizon 5", Launchers.Xbox, "Forza Horizon 5", @"Forza Horizon 5\ForzaHorizon5.exe", null),
            G("gog:1207664643", "The Witcher 3: Wild Hunt", Launchers.Gog, "Witcher 3", @"Witcher 3\bin\x64_dx12\witcher3.exe", null),
        };

        var profile = Path.Combine(root, "Users", "Artem");
        var cfg = Path.Combine(profile, "AppData", "Local", "Stalker2", "Saved", "Config", "Windows");
        Directory.CreateDirectory(cfg);
        File.WriteAllText(Path.Combine(cfg, "GameUserSettings.ini"), """
            [/Script/Stalker2.S2GameUserSettings]
            ResolutionSizeX=2560
            ResolutionSizeY=1600
            FullscreenMode=1
            bUseVSync=False
            FrameRateLimit=0.000000
            bUseDynamicResolution=False
            [ScalabilityGroups]
            sg.ResolutionQuality=58
            sg.ViewDistanceQuality=2
            sg.ShadowQuality=3
            sg.GlobalIlluminationQuality=2
            sg.ReflectionQuality=2
            sg.PostProcessQuality=3
            sg.TextureQuality=3
            sg.EffectsQuality=2
            sg.FoliageQuality=2
            sg.ShadingQuality=2
            sg.AntiAliasingQuality=3
            """);
        File.WriteAllText(Path.Combine(cfg, "Engine.ini"), "[SystemSettings]\nr.Streaming.PoolSize=3072\n");

        var driver = new MemoryDriverStore();
        driver.Add("Cyberpunk 2077", true, "cyberpunk2077.exe").PredefinedValues[C.PowerMode] = 1;
        driver.Add("S.T.A.L.K.E.R. 2: Heart of Chornobyl", true, "stalker2-win64-shipping.exe", "stalker2.exe");
        driver.Add("Fortnite", true, "fortniteclient-win64-shipping.exe");
        var tuner = new DriverTuner(new TuningJournal(Path.Combine(root, "tuning", "journal.json")));
        tuner.Apply(driver, games[1].MainExe!, games[1].Name, new Dictionary<uint, uint?> { [C.FrameRateLimit] = 141, [C.DlssSrPreset] = 0x00FFFFFF },
            DemoData.Now.AddDays(-2));
        var handler = new TuningHandler(tuner, () => driver, () => DemoData.Now);

        var vm = new GamesViewModel(t => toasts?.Add(t), new SessionScanner([sessionsDir ?? Path.Combine(root, "no-sessions")]),
            () => new LibraryScan(games, []), r => Task.FromResult(handler.Handle(r)), () => [new UserProfile(profile, "HKCU")]);
        return (vm, driver);
    }

    /// <summary>Крутит очередь UI, пока условие не выполнится (загрузка идёт через Task.Run и await).</summary>
    public static void Pump(Func<bool> done, int timeoutMs = 5000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!done() && DateTime.UtcNow < until)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }
        Dispatcher.UIThread.RunJobs();
        Assert.True(done(), "timed out");
    }
}
