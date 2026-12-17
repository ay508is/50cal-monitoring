using FiftyCal.Core.Abstractions;
using FiftyCal.Core.Benchmark;

namespace FiftyCal.Sessions.Tests;

public sealed class BenchmarkTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fiftycal-bench-" + Guid.NewGuid().ToString("N"));
    private DateTimeOffset _now = new(2026, 12, 17, 18, 0, 0, TimeSpan.Zero);
    private string? _game = "Game.exe";

    private BenchmarkRecorder Recorder() => new(_dir, () => _game, () => _now)
    {
        GraphicsProvider = _ => new FiftyCal.Core.Games.GameGraphics { Settings = [new("Shadows", "3 (Epic)")] },
    };

    private void Frames(BenchmarkRecorder rec, int seconds, double fps)
    {
        for (var i = 0; i < seconds; i++)
        {
            _now = _now.AddSeconds(1);
            for (var k = 0; k < fps; k++)
            {
                rec.OnFrame("Game.exe", 1, 1000 / fps);
                rec.OnFrameDetail("Game.exe", 1, new FrameDetail(1000 / fps, 3, 1000 / fps * 0.95));
                rec.OnFrame("Other.exe", 2, 50);
            }
            rec.Tick();
        }
    }

    [Fact]
    public void Runs_for_the_set_time_saves_and_compares_with_the_previous_run()
    {
        var rec = Recorder();
        rec.Duration = TimeSpan.FromSeconds(30);
        var st = rec.Toggle();
        Assert.Equal(BenchmarkProtocol.Running, st.State);
        Assert.Equal("Game.exe", st.Game);
        Frames(rec, 10, 100);
        Assert.Equal(100, rec.Status().AvgFps);
        Frames(rec, 25, 100);
        var done = rec.Status();
        Assert.Equal(BenchmarkProtocol.Done, done.State);
        Assert.Equal(30, done.ElapsedSeconds);
        Assert.Null(done.AvgFpsChangePercent);

        var first = Assert.Single(BenchmarkRecorder.LoadAll([_dir], "Game.exe"));
        Assert.Equal(100, first.Frames.AvgFps);
        Assert.Equal("timer", first.StopReason);
        Assert.Equal(1, first.FramePacing!.GpuLimitedShare);
        SpinWait.SpinUntil(() => false, 50);

        rec.Toggle();
        Frames(rec, 20, 110);
        var second = rec.Toggle(); // stopped by hand
        Assert.Equal(BenchmarkProtocol.Done, second.State);
        Assert.Equal(10, second.AvgFpsChangePercent);
        Assert.Equal("manual", BenchmarkRecorder.LoadAll([_dir], "Game.exe")[0].StopReason);
        // Not a game session report: the sessions scan ignores the benchmarks folder.
        Assert.Empty(SessionStore.Scan([_dir]));
    }

    [Fact]
    public void No_game_too_short_and_game_closed()
    {
        var rec = Recorder();
        _game = null;
        Assert.Equal("no-game", rec.Toggle().ErrorCode);
        _game = "Game.exe";
        rec.Toggle();
        Frames(rec, 5, 100);
        Assert.Equal("too-short", rec.Toggle().ErrorCode);

        rec.Toggle();
        Frames(rec, 15, 60);
        _game = null;
        rec.Tick();
        Assert.Equal(BenchmarkProtocol.Done, rec.Status().State);
        Assert.Equal("game-closed", BenchmarkRecorder.LoadAll([_dir], "Game.exe").Single().StopReason);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }
}
