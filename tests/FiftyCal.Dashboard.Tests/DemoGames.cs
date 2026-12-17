using Avalonia.Threading;
using FiftyCal.Dashboard.Services;
using FiftyCal.Dashboard.ViewModels;
using FiftyCal.Games.Driver;
using FiftyCal.Games.Library;
using FiftyCal.Games.Settings;
using FiftyCal.Games.Advisor;
using FiftyCal.Core.Games;
using FiftyCal.Sessions;
using C = FiftyCal.Games.Driver.DriverSettingCatalog;

namespace FiftyCal.Dashboard.Tests;

/// <summary>Игры на ноутбуке пользователя для страницы «Игры»: лаунчеры, конфиг Unreal и профили драйвера в памяти.</summary>
internal static class DemoGames
{
    public static (GamesViewModel Vm, MemoryDriverStore Driver) Create(string root, string? sessionsDir = null, List<string>? toasts = null, bool running = false)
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

        if (sessionsDir is not null) WriteStalkerSessions(sessionsDir);
        var vm = new GamesViewModel(t => toasts?.Add(t), new SessionScanner([sessionsDir ?? Path.Combine(root, "no-sessions")]),
            () => new LibraryScan(games, []), r => Task.FromResult(handler.Handle(r)), () => [new UserProfile(profile, "HKCU")],
            new GameGoals(Path.Combine(root, "games.json")), new ConfigBackups(Path.Combine(root, "config-backups")), _ => running);
        // Совместимость и кэш шейдеров: правдоподобный ноутбук, без обращения к настоящей системе.
        var cacheDir = Path.Combine(root, "shader-cache");
        Directory.CreateDirectory(cacheDir);
        File.WriteAllBytes(Path.Combine(cacheDir, "a.nvph"), new byte[2048]);
        vm.Compat = (g, last) =>
        [
            new FiftyCal.Games.Compatibility.CompatFinding("runtimes-ok", "ok", FiftyCal.Games.Advisor.Loc.Of("Нужные библиотеки на месте: {0}.", "Visual C++ 2015–2022 x64")),
            new FiftyCal.Games.Compatibility.CompatFinding("overlays", "info", FiftyCal.Games.Advisor.Loc.Of(
                "Запущено несколько программ, рисующих поверх игр: {0}. Вместе они иногда конфликтуют (падение при запуске, чёрный экран, статтеры). Если игра ведёт себя странно, закройте их по одной.",
                "Discord, MSI Afterburner, RivaTuner Statistics Server")),
        ];
        vm.ShaderCaches = _ =>
        [
            new("NVIDIA DirectX", cacheDir, 3912, 1840, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(-60), true),
            new("Windows D3D12", cacheDir, 214, 96, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(-30), true),
        ];
        vm.ClearCaches = c => c.Sum(x => x.SizeMb);
        return (vm, driver);
    }

    /// <summary>Два вечера в S.T.A.L.K.E.R. 2 на «Эпик»-тенях: видеокарта загружена на 98%, FPS ниже цели 60 — советчику есть что сказать.</summary>
    private static void WriteStalkerSessions(string dir)
    {
        var graphics = new GameGraphics
        {
            Engine = EngineDetector.Unreal, ConfigFile = @"%USERPROFILE%\AppData\Local\Stalker2\Saved\Config\Windows\GameUserSettings.ini",
            Settings =
            [
                new("V-Sync", "False"), new("View distance", "2 (High)"), new("Shadows", "3 (Epic)"), new("Global illumination", "2 (High)"),
                new("Reflections", "2 (High)"), new("Post-processing", "3 (Epic)"), new("Textures", "3 (Epic)"), new("Effects", "2 (High)"),
                new("Foliage", "2 (High)"), new("Anti-aliasing", "3 (Epic)"),
            ],
        };
        // Два замера по Ctrl+Shift+B в одном месте: тени «Эпик» → «Средне».
        var bench = Path.Combine(dir, "_benchmarks", "Stalker2-Win64-Shipping");
        Directory.CreateDirectory(bench);
        foreach (var (minutes, fps, low, shadows) in new[] { (-30, 50.4, 36.1, "3 (Epic)"), (-22, 58.6, 41.2, "1 (Medium)") })
        {
            var run = new BenchmarkRun
            {
                Id = $"bench{minutes}", Game = "Stalker2-Win64-Shipping.exe", Start = DemoData.Now.AddMinutes(minutes), DurationSeconds = 60,
                Frames = new FrameSummary { Frames = (long)(fps * 60), AvgFps = fps, Low1Fps = low },
                Graphics = graphics with { Settings = graphics.Settings.Select(x => x.Name == "Shadows" ? x with { Value = shadows } : x).ToList() },
            };
            File.WriteAllText(Path.Combine(bench, run.Id + ".json"), System.Text.Json.JsonSerializer.Serialize(run, GameSession.Json));
        }
        var store = new SessionStore(dir);
        foreach (var (days, minutes, avg, low) in new[] { (7, 64, 51.0, 37.0), (6, 88, 49.0, 35.0) })
        {
            var start = DemoData.Now.AddDays(-days);
            store.Save(new GameSession
            {
                Id = start.UtcDateTime.ToString("yyyyMMdd-HHmmss") + "-stalker2", Game = "Stalker2-Win64-Shipping.exe",
                Start = start, End = start.AddMinutes(minutes), DurationSeconds = minutes * 60, EndReason = EndReasons.GameClosed,
                GpuName = "NVIDIA GeForce RTX 5070 Laptop GPU",
                Frames = new FrameSummary { Frames = (long)(avg * minutes * 60), AvgFps = avg, Low1Fps = low, StuttersPerMinute = 3.4, MaxFps1s = 66 },
                Hardware = new HardwareSummary { GpuLoad = new Stat(88, 98, 100, minutes * 60), VramUsedMb = new Stat(5200, 6900, 7300, minutes * 60), VramTotalMb = 8151 },
                Graphics = graphics,
            });
        }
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
