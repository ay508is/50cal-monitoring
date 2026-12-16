using FiftyCal.Fps;

namespace FiftyCal.Fps.Tests;

public class ClassifierTests
{
    private readonly Dictionary<int, string> _paths = new()
    {
        [1] = @"D:\SteamLibrary\steamapps\common\Cyberpunk 2077\bin\x64\Cyberpunk2077.exe",
        [2] = @"C:\Users\a\AppData\Local\Programs\Microsoft VS Code\Code.exe",
        [3] = @"C:\Users\a\AppData\Local\SomeChat\SomeChat.exe",
        [4] = @"C:\Program Files\Some Game\game.exe",
        [5] = @"C:\Program Files\HoYoPlay\games\Genshin Impact game\GenshinImpact.exe",
        [6] = @"D:\Silver Palace\Game\SilverPalace.exe",
        [7] = @"D:\Games\Wuthering Waves\Client\Binaries\Win64\Client-Win64-Shipping.exe",
        [8] = @"C:\Program Files\Notes\notes.exe",
    };

    // Engine files are looked up on disk; tests fake them by folder.
    private static string? FakeEngine(string path) => path.Contains("Silver Palace") ? "Unity" : GameClassifier.GameEngine(path);

    private GameClassifier Make(FpsOptions? o = null) =>
        new(o ?? new FpsOptions(), pid => _paths.GetValueOrDefault(pid), path => path.Contains("SomeChat"), FakeEngine);

    /// <summary>Feeds <paramref name="seconds"/> of frames at <paramref name="fps"/>; returns the last decision.</summary>
    private static bool Present(GameClassifier c, string app, int pid, string mode, double fps, double seconds, ref double now)
    {
        var result = false;
        for (double t = 0; t < seconds * 1000; t += 1000 / fps)
        {
            now += 1000 / fps;
            result = c.IsGame(app, pid, mode, now);
        }
        return result;
    }

    [Fact]
    public void GenshinFromHoYoPlayIsGameInBltMode() =>
        // Genshin presents with a DX11 blt swap chain: "Composed: Copy with GPU GDI" even in fullscreen.
        Assert.True(Make(new FpsOptions { GameProcesses = [] }).IsGame("GenshinImpact.exe", 5, "Composed: Copy with GPU GDI"));

    [Fact]
    public void GenshinByNameEvenWhenPathIsNotReadable() =>
        Assert.True(Make().IsGame("GenshinImpact.exe", 99, "Composed: Copy with GPU GDI"));

    [Fact]
    public void GameEngineFilesMakeAWindowedGame()
    {
        var c = Make();
        Assert.True(c.IsGame("SilverPalace.exe", 6, "Composed: Flip"));
        Assert.True(c.IsGame("Client-Win64-Shipping.exe", 7, "Composed: Flip"));
        var d = c.TakeDecisions();
        Assert.Contains(d, x => x.ProcessName == "SilverPalace.exe" && x.IsGame && x.Reason.Contains("Unity"));
        Assert.Contains(d, x => x.ProcessName == "Client-Win64-Shipping.exe" && x.IsGame && x.Reason.Contains("Unreal"));
    }

    [Fact]
    public void SteadyWindowedPresenterBecomesAGame()
    {
        var c = Make();
        double now = 1000;
        Assert.False(c.IsGame("game.exe", 4, "Composed: Flip", now));
        Assert.True(Present(c, "game.exe", 4, "Composed: Flip", 60, 11, ref now));
        Assert.Contains(c.TakeDecisions(), d => d.IsGame && d.Reason.Contains("steadily"));
        Assert.True(c.IsGame("game.exe", 4, "Composed: Flip", now + 60_000)); // sticky
    }

    [Fact]
    public void SteadyRuleSkipsWebAppsAndBursts()
    {
        var c = Make();
        double now = 1000;
        Assert.False(Present(c, "SomeChat.exe", 3, "Composed: Flip", 60, 15, ref now));
        // An app that redraws in short bursts (a second of animation every 3 s) is not a game.
        for (var i = 0; i < 6; i++)
        {
            Assert.False(Present(c, "notes.exe", 8, "Composed: Flip", 60, 1, ref now));
            now += 2000;
        }
        Assert.Contains(c.TakeDecisions(), d => d.ProcessName == "notes.exe" && !d.IsGame && d.Reason.Contains("not steady"));
    }

    [Fact]
    public void SteadyRuleCanBeTurnedOff()
    {
        var c = Make(new FpsOptions { SteadyWindow = TimeSpan.Zero });
        double now = 1000;
        Assert.False(Present(c, "game.exe", 4, "Composed: Flip", 60, 20, ref now));
    }

    [Fact]
    public void GameLibraryFolderIsGameEvenWindowed() =>
        Assert.True(Make().IsGame("Cyberpunk2077.exe", 1, "Composed: Flip"));

    [Fact]
    public void ExcludedAppsAreNeverGames() =>
        Assert.False(Make().IsGame("Code.exe", 2, "Hardware: Independent Flip"));

    [Fact]
    public void ElectronAppIsNotAGameEvenFullscreen() =>
        Assert.False(Make().IsGame("SomeChat.exe", 3, "Hardware: Independent Flip"));

    [Fact]
    public void FullscreenUnknownExeIsGameAndStaysOne()
    {
        var c = Make();
        Assert.False(c.IsGame("game.exe", 4, "Composed: Flip"));
        Assert.True(c.IsGame("game.exe", 4, "Hardware: Independent Flip"));
        Assert.True(c.IsGame("game.exe", 4, "Composed: Flip")); // alt-tab: still the game
    }

    [Fact]
    public void AllowListWins()
    {
        var c = Make(new FpsOptions { GameProcesses = ["game.exe"] });
        Assert.True(c.IsGame("game.exe", 4, "Composed: Flip"));
    }

    [Fact]
    public void GamesOnlyOffCountsEverythingButExcluded()
    {
        var c = Make(new FpsOptions { GamesOnly = false });
        Assert.True(c.IsGame("Notepad.exe", 9, "Composed: Flip"));
        Assert.False(c.IsGame("chrome.exe", 10, "Composed: Flip"));
    }

    [Fact]
    public void ReusedPidIsReclassified()
    {
        var c = Make();
        Assert.True(c.IsGame("game.exe", 4, "Hardware: Legacy Flip"));
        Assert.False(c.IsGame("Notepad++.exe", 4, "Composed: Flip"));
    }
}
