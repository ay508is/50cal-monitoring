using FiftyCal.Fps;
using FiftyCal.Fps.PresentMon;

namespace FiftyCal.Fps.Tests;

public class TrackerTests
{
    private double _now = 100_000;
    private readonly HashSet<int> _alive = new() { 1, 2, 3 };

    private readonly Dictionary<int, WindowState> _windows = new();

    private FrameTracker Tracker(FpsOptions? o = null) =>
        new(o ?? new FpsOptions(), () => _now, pid => _alive.Contains(pid), () => new DateTimeOffset(2026, 12, 13, 22, 0, 0, TimeSpan.Zero),
            windowState: pid => _windows.GetValueOrDefault(pid, WindowState.Unknown));

    /// <summary>Feeds frames for <paramref name="seconds"/> at <paramref name="fps"/>, advancing the clock.</summary>
    private void Run(FrameTracker t, string app, int pid, double fps, double seconds, string mode = "Hardware: Independent Flip", string swap = "0x1")
    {
        var ms = 1000 / fps;
        for (double done = 0; done < seconds * 1000; done += ms)
        {
            _now += ms;
            t.Add(new FrameRecord(app, pid, swap, "DXGI", mode, _now, ms), _now);
        }
    }

    [Fact]
    public void ReportsFpsOfTheGame()
    {
        var t = Tracker();
        Run(t, "Game.exe", 1, 120, 3);
        var c = t.Current!;
        Assert.Equal("Game.exe", c.ProcessName);
        Assert.Equal(120, c.Fps, 0);
        Assert.Equal(8.3f, c.FrameTimeMs, 1);
        Assert.NotNull(c.Low1PercentFps);
        Assert.Equal("Hardware: Independent Flip", c.PresentMode);
    }

    private sealed class CountingObserver : FiftyCal.Core.Abstractions.IFrameObserver
    {
        public readonly Dictionary<string, int> Frames = new();
        public void OnFrame(string processName, int processId, double frameTimeMs) =>
            Frames[processName] = Frames.GetValueOrDefault(processName) + 1;
    }

    [Fact]
    public void ObserversGetEveryGameFrameButNotExcludedApps()
    {
        var t = Tracker();
        var o = new CountingObserver();
        t.AddObserver(o);
        Run(t, "Game.exe", 1, 100, 2);
        Run(t, "dwm.exe", 3, 100, 2);
        Assert.InRange(o.Frames["Game.exe"], 199, 201);
        Assert.False(o.Frames.ContainsKey("dwm.exe"));
    }

    [Fact]
    public void FullscreenGameBeatsWindowedVideo()
    {
        var t = Tracker();
        // Interleave: a browser at 60 FPS composed and a game at 50 FPS in independent flip.
        for (var i = 0; i < 100; i++)
        {
            _now += 20;
            t.Add(new FrameRecord("game.exe", 1, "0x1", "DXGI", "Hardware: Independent Flip", _now, 20), _now);
            t.Add(new FrameRecord("chrome.exe", 2, "0x2", "DXGI", "Composed: Flip", _now, 16.7), _now);
            t.Add(new FrameRecord("chrome.exe", 2, "0x2", "DXGI", "Composed: Flip", _now, 3.3), _now);
        }
        Assert.Equal("game.exe", t.Current!.ProcessName);
    }

    [Fact]
    public void ExcludedProcessesIgnored()
    {
        var t = Tracker();
        Run(t, "dwm.exe", 3, 165, 2);
        Assert.Null(t.Current);
        Assert.Empty(t.Snapshot());
    }

    [Fact]
    public void FrozenGameReportsZeroFpsWhileAlive()
    {
        var t = Tracker();
        Run(t, "Game.exe", 1, 100, 3);
        _now += 5000; // hang: no presents for 5 s
        Assert.Null(t.Current); // overlay shows nothing for stale data
        var p = Assert.Single(t.Snapshot());
        Assert.True(p.Frozen);
        Assert.Equal(0, p.Stats.Fps);

        var readings = new List<FiftyCal.Core.Models.SensorReading>();
        t.Contribute(DateTimeOffset.UtcNow, readings);
        var fps = readings.Single(r => r.Identifier == "/fps/game.exe/fps");
        Assert.Equal(0f, fps.Value);
        Assert.Equal("Game", fps.HardwareType);
        Assert.True(readings.Single(r => r.SensorName == "Frame time max").Value >= 5000);
    }

    [Fact]
    public void FrozenGameStaysInReadingsWhenAnotherAppTakesOver()
    {
        var t = Tracker();
        Run(t, "Game.exe", 1, 100, 3);
        Assert.True(t.Snapshot()[0].IsPrimary); // the agent snapshots every second, so the game was primary
        _now += 3000;
        Run(t, "Other.exe", 2, 60, 1, "Hardware: Independent Flip", "0x2");
        var snap = t.Snapshot();
        Assert.Equal("Other.exe", snap[0].ProcessName);
        Assert.True(snap[0].IsPrimary);
        Assert.Equal("Game.exe", snap[1].ProcessName);
        Assert.True(snap[1].Frozen);
    }

    // Чужой ПК: Wallpaper Engine (steamapps\common) считался игрой и при паузе за игрой давал "FPS 0, завис".
    [Fact]
    public void PausedSecondaryAppIsNotReportedAsFrozen()
    {
        var t = Tracker();
        for (var i = 0; i < 200; i++)
        {
            _now += 14;
            t.Add(new FrameRecord("hoi4.exe", 1, "0x1", "DXGI", "Hardware: Independent Flip", _now, 14), _now);
            if (i < 50) t.Add(new FrameRecord("SomeTool.exe", 2, "0x2", "DXGI", "Hardware: Independent Flip", _now, 40), _now);
        }
        Assert.Equal("hoi4.exe", t.Current!.ProcessName);
        _now += 1000;
        Run(t, "hoi4.exe", 1, 70, 3);
        var snap = t.Snapshot();
        Assert.Equal("hoi4.exe", Assert.Single(snap).ProcessName);
    }

    [Fact]
    public void WindowedGameShowsFpsAfterSteadyWindow()
    {
        var t = Tracker();
        Run(t, "SilverPalace.exe", 1, 60, 5, "Composed: Copy with GPU GDI");
        Assert.Null(t.Current);
        Run(t, "SilverPalace.exe", 1, 60, 8, "Composed: Copy with GPU GDI");
        Assert.Equal("SilverPalace.exe", t.Current!.ProcessName);
        Assert.Equal(60, t.Current!.Fps, 0);
        Assert.Contains(t.TakeGameDecisions(), d => d.ProcessName == "SilverPalace.exe" && d.IsGame);
    }

    [Fact]
    public void WallpaperEngineIsNotAGame()
    {
        var t = new FrameTracker(new FpsOptions(), () => _now, _ => true, classifier: new GameClassifier(new FpsOptions(),
            imagePath: _ => @"C:\Program Files (x86)\Steam\steamapps\common\wallpaper_engine\wallpaper32.exe"));
        Run(t, "wallpaper32.exe", 5, 30, 2, "Composed: Flip");
        Assert.Empty(t.Snapshot());
    }

    // DLSS 4 multi frame generation (flip metering): the game presents 70 times a second, the screen shows 4× more.
    [Fact]
    public void FrameGenerationGivesNativeAndDisplayedFps()
    {
        var t = Tracker();
        const double native = 1000.0 / 70;
        for (var i = 0; i < 300; i++)
        {
            _now += native;
            t.Add(new FrameRecord("ACShadows.exe", 1, "0x1", "DXGI", "Hardware: Independent Flip", _now, native, native / 4), _now);
            for (var g = 0; g < 3; g++)
                t.Add(new FrameRecord("ACShadows.exe", 1, "0x1", "DXGI", "Hardware: Independent Flip", _now, 0, native / 4), _now);
        }
        var p = t.Snapshot()[0];
        Assert.Equal(70, p.Stats.Fps, 0);
        Assert.Equal(280, p.DisplayedFps!.Value, 0);
        Assert.True(p.FrameGeneration);
        var c = t.Current!;
        Assert.Equal(70, c.Fps, 0);
        Assert.Equal(280, c.DisplayedFps!.Value, 0);
        Assert.True(c.FrameGeneration);
    }

    [Fact]
    public void NoFrameGenerationWhenDisplayedMatchesPresents()
    {
        var t = Tracker();
        for (var i = 0; i < 200; i++)
        {
            _now += 10;
            t.Add(new FrameRecord("Game.exe", 1, "0x1", "DXGI", "Hardware: Independent Flip", _now, 10, i % 10 == 0 ? double.NaN : 10), _now);
        }
        var p = t.Snapshot()[0];
        Assert.False(p.FrameGeneration);
        Assert.Equal(100, p.DisplayedFps!.Value, 0);
    }

    [Fact]
    public void ExitedGameDisappears()
    {
        var t = Tracker();
        Run(t, "Game.exe", 1, 100, 2);
        _alive.Remove(1);
        _now += 4000;
        Assert.Empty(t.Snapshot());
    }

    [Fact]
    public void FreezeHoldEnds()
    {
        var t = Tracker(new FpsOptions { FreezeHold = TimeSpan.FromSeconds(10) });
        Run(t, "Game.exe", 1, 100, 2);
        _now += 11_000;
        Assert.Empty(t.Snapshot());
    }

    [Fact]
    public void BusiestSwapChainRepresentsProcess()
    {
        var t = Tracker();
        for (var i = 0; i < 200; i++)
        {
            _now += 5;
            t.Add(new FrameRecord("Game.exe", 1, "0xA", "DXGI", "Hardware: Independent Flip", _now, 5), _now);
            if (i % 50 == 0) t.Add(new FrameRecord("Game.exe", 1, "0xB", "DXGI", "Composed: Flip", _now, 250), _now);
        }
        Assert.Equal(200, t.Current!.Fps, 0);
    }

    [Fact]
    public void ReadingsLimitedToMaxProcesses()
    {
        var t = Tracker(new FpsOptions { MaxReportedProcesses = 1, GamesOnly = false });
        for (var i = 0; i < 100; i++)
        {
            _now += 10;
            t.Add(new FrameRecord("a.exe", 1, "0x1", "DXGI", "Hardware: Independent Flip", _now, 10), _now);
            t.Add(new FrameRecord("b.exe", 2, "0x2", "DXGI", "Composed: Flip", _now, 10), _now);
        }
        var readings = new List<FiftyCal.Core.Models.SensorReading>();
        t.Contribute(DateTimeOffset.UtcNow, readings);
        Assert.All(readings, r => Assert.Equal("a.exe", r.HardwareName));
        Assert.Equal(8, readings.Count); // FPS, FPS displayed, lows, frame times, stutters
    }

    [Fact]
    public void BrowsersAndWindowedAppsGetNoFps()
    {
        var t = Tracker();
        Run(t, "opera.exe", 2, 60, 2, "Hardware: Independent Flip", "0x2"); // excluded even fullscreen
        Run(t, "Notepad++.exe", 3, 60, 2, "Composed: Flip", "0x3");          // windowed, not in a game folder
        Assert.Null(t.Current);
        Assert.Empty(t.Snapshot());
    }

    [Theory]
    [InlineData(WindowState.Minimized)]
    [InlineData(WindowState.Background)]
    public void MinimizedOrUnfocusedGameIsNeverFrozen(WindowState state)
    {
        var t = Tracker();
        Run(t, "Game.exe", 1, 100, 3);
        _windows[1] = state;
        _now += 5000;
        Assert.Empty(t.Snapshot());
        var readings = new List<FiftyCal.Core.Models.SensorReading>();
        t.Contribute(DateTimeOffset.UtcNow, readings);
        Assert.Empty(readings);

        // Back in focus and presenting again: reported as usual.
        _windows[1] = WindowState.Foreground;
        Run(t, "Game.exe", 1, 100, 1);
        Assert.False(Assert.Single(t.Snapshot()).Frozen);
    }

    [Fact]
    public void LateBatchedDeliveryStillGivesSteadyFps()
    {
        // Real PresentMon: ETW hands frames over about once a second, each frame 1-2 s old when it arrives.
        var t = Tracker();
        double frameTime = _now;
        var seen = new List<float>();
        for (var batch = 0; batch < 10; batch++)
        {
            _now = frameTime + 1000 + 1800; // the batch of the next second arrives 1.8 s after its last frame
            for (var i = 0; i < 180; i++)
            {
                frameTime += 1000.0 / 180;
                t.Add(new FrameRecord("Game.exe", 1, "0x1", "DXGI", "Hardware: Independent Flip", frameTime, 1000.0 / 180), frameTime);
            }
            // The overlay polls several times between batches.
            for (var poll = 0; poll < 4; poll++)
            {
                seen.Add(t.Current?.Fps ?? -1);
                _now += 200;
            }
        }
        Assert.True(seen.All(f => f is >= 175 and <= 185), string.Join(' ', seen));
    }
}
