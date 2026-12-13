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
    };

    private GameClassifier Make(FpsOptions? o = null) =>
        new(o ?? new FpsOptions(), pid => _paths.GetValueOrDefault(pid), path => path.Contains("SomeChat"));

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
