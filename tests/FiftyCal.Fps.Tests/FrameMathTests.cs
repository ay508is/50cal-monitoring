using FiftyCal.Fps;

namespace FiftyCal.Fps.Tests;

public class FrameMathTests
{
    [Fact]
    public void SteadyFrames()
    {
        var frames = Enumerable.Repeat(10.0, 100).ToList();
        var s = FrameMath.Compute(frames, frames, 2, 8);
        Assert.Equal(100, s.Fps, 3);
        Assert.Equal(10, s.AvgFrameTimeMs, 3);
        Assert.Equal(100, s.Low1PercentFps!.Value, 3);
        Assert.Null(s.Low01PercentFps); // too few frames
        Assert.Equal(0, s.Stutters);
    }

    [Fact]
    public void OnePercentLowFromWorstFrames()
    {
        // 990 frames at 10 ms + 10 at 50 ms: the 99th percentile is still 10 ms, the 99.9th is 50 ms.
        var frames = Enumerable.Repeat(10.0, 990).Concat(Enumerable.Repeat(50.0, 10)).ToList();
        var s = FrameMath.Compute(frames, frames, 2, 8);
        Assert.Equal(100, s.Low1PercentFps!.Value, 3);
        Assert.Equal(20, s.Low01PercentFps!.Value, 3);
        Assert.Equal(10, s.Stutters);
        Assert.Equal(50, s.MaxFrameTimeMs);

        var worse = Enumerable.Repeat(10.0, 980).Concat(Enumerable.Repeat(40.0, 20)).ToList();
        Assert.Equal(25, FrameMath.Compute(worse, worse, 2, 8).Low1PercentFps!.Value, 3);
    }

    [Fact]
    public void StutterNeedsAbsoluteMargin()
    {
        // 240 FPS with 9 ms hiccups: over 2x the median, but only ~5 ms longer: not a stutter with an 8 ms margin.
        var frames = Enumerable.Repeat(4.17, 200).Concat(Enumerable.Repeat(9.0, 5)).ToList();
        Assert.Equal(0, FrameMath.Compute(frames, frames, 2, 8).Stutters);
        var hitch = frames.Append(30.0).ToList();
        Assert.Equal(1, FrameMath.Compute(hitch, hitch, 2, 8).Stutters);
    }

    [Fact]
    public void EmptyWindow()
    {
        var s = FrameMath.Compute(Array.Empty<double>(), Array.Empty<double>(), 2, 8);
        Assert.Equal(0, s.Frames);
        Assert.Null(s.Low1PercentFps);
    }
}
