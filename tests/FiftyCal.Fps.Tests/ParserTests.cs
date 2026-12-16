using FiftyCal.Fps;
using FiftyCal.Fps.PresentMon;

namespace FiftyCal.Fps.Tests;

public class ParserTests
{
    // Header of PresentMon 2.6.1 with --qpc_time_ms --no_track_input --no_track_gpu (default metrics).
    private const string Header =
        "Application,ProcessID,SwapChainAddress,PresentRuntime,SyncInterval,PresentFlags,AllowsTearing,PresentMode,CPUStartQPCTimeInMs,MsBetweenAppStart,MsCPUBusy,MsCPUWait,MsAnimationError,AnimationTime,MsFlipDelay";

    [Fact]
    public void IgnoresWarningsBeforeHeader()
    {
        var p = new PresentMonCsvParser();
        Assert.False(p.TryParse("warning: PresentMon requires elevated privilege", out _));
        Assert.False(p.TryParse("Game.exe,1,0x1,DXGI,0,0,1,Hardware: Independent Flip,1000,16.6,1,1,0,0,0", out _));
        Assert.False(p.HasHeader);
    }

    [Fact]
    public void ParsesDefaultMetricsRow()
    {
        var p = new PresentMonCsvParser();
        Assert.False(p.TryParse(Header, out _));
        Assert.True(p.HasHeader);
        Assert.True(p.TimeIsQpc);

        Assert.True(p.TryParse("Cyberpunk2077.exe,4242,0x000001F2A3B4C5D0,DXGI,0,512,1,Hardware: Independent Flip,123456.789,6.944,3.1,3.8,0.0,0.0,0.0", out var f));
        Assert.Equal("Cyberpunk2077.exe", f.Application);
        Assert.Equal(4242, f.ProcessId);
        Assert.Equal("DXGI", f.Runtime);
        Assert.Equal("Hardware: Independent Flip", f.PresentMode);
        Assert.Equal(123456.789, f.TimeMs, 3);
        Assert.Equal(6.944, f.FrameTimeMs, 3);
    }

    [Fact]
    public void PrefersMsBetweenPresentsAndConvertsSeconds()
    {
        var p = new PresentMonCsvParser();
        p.TryParse("Application,ProcessID,SwapChainAddress,PresentRuntime,PresentMode,TimeInSeconds,MsBetweenSimulationStart,MsBetweenPresents,MsBetweenDisplayChange", out _);
        Assert.False(p.TimeIsQpc);
        Assert.True(p.TryParse("game.exe,7,0x1,Vulkan,Composed: Flip,1.5,NA,8.33,NA", out var f));
        Assert.Equal(1500, f.TimeMs, 3);
        Assert.Equal(8.33, f.FrameTimeMs, 3);
    }

    [Fact]
    public void SkipsMalformedRowsAndNa()
    {
        var p = new PresentMonCsvParser();
        p.TryParse(Header, out _);
        Assert.False(p.TryParse("a,b", out _));
        Assert.False(p.TryParse("x.exe,abc,0x1,DXGI,0,0,1,Composed: Flip,1,16,1,1,0,0,0", out _));
        Assert.False(p.TryParse("x.exe,1,0x1,DXGI,0,0,1,Composed: Flip,1,NA,1,1,0,0,0", out _));
        Assert.Equal(3, p.BadLines);
        Assert.True(p.TryParse("x.exe,1,0x1,DXGI,0,0,1,NA,1,16,1,1,0,0,0", out var f));
        Assert.Null(f.PresentMode);
    }

    [Fact]
    public void ArgumentsExcludeNoiseAndUseQpcClock()
    {
        var args = PresentMonRunner.BuildArguments(new FpsOptions());
        Assert.Contains("--output_stdout", args);
        Assert.Contains("--qpc_time_ms", args);
        Assert.Contains("--no_track_gpu", args);
        var i = args.ToList().IndexOf("--session_name");
        Assert.Equal("FiftyCal_PresentMon", args[i + 1]);
        Assert.Contains("dwm.exe", args);
        Assert.DoesNotContain("--no_track_gpu", PresentMonRunner.BuildArguments(new FpsOptions { TrackGpu = true }));
    }

    // PresentMon 2.6.1 default CSV per its CsvOutput.cpp: the 1.x block (MsBetweenPresents, MsBetweenDisplayChange) comes first.
    private const string FullHeader =
        "Application,ProcessID,SwapChainAddress,PresentRuntime,SyncInterval,PresentFlags,AllowsTearing,PresentMode,TimeInSeconds,MsBetweenSimulationStart,MsBetweenPresents,MsBetweenDisplayChange,MsInPresentAPI,MsRenderPresentLatency,MsUntilDisplayed,CPUStartQPCTimeInMs,MsBetweenAppStart,MsCPUBusy,MsCPUWait,MsAnimationError,AnimationTime,MsFlipDelay";

    [Fact]
    public void ReadsDisplayChangeAndGeneratedFrames()
    {
        var p = new PresentMonCsvParser();
        p.TryParse(FullHeader, out _);
        // Native frame: presented every 13.9 ms, shown 3.5 ms after the previous display change.
        Assert.True(p.TryParse("ACShadows.exe,10,0x1,DXGI,0,0,1,Hardware: Independent Flip,1000.0,NA,13.9,3.5,0.1,5,20,5000.0,13.9,10,3.9,NA,NA,NA", out var native));
        Assert.Equal(13.9, native.FrameTimeMs, 3);
        Assert.Equal(3.5, native.DisplayMs, 3);
        Assert.Equal(5000.0, native.TimeMs, 3);
        // Generated instance of the same present: no new present, only a display change.
        Assert.True(p.TryParse("ACShadows.exe,10,0x1,DXGI,0,0,1,Hardware: Independent Flip,1000.0,NA,0,3.4,0,0,23,5000.0,0,0,0,NA,NA,NA", out var generated));
        Assert.Equal(0, generated.FrameTimeMs);
        Assert.Equal(3.4, generated.DisplayMs, 3);
        // Dropped frame: presented but never displayed.
        Assert.True(p.TryParse("Game.exe,11,0x2,DXGI,0,0,1,Composed: Flip,1.0,NA,5,NA,0,0,NA,6000.0,5,1,1,NA,NA,NA", out var dropped));
        Assert.True(double.IsNaN(dropped.DisplayMs));
    }
}
