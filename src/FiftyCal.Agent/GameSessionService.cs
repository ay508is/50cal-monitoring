using FiftyCal.Fps;
using FiftyCal.Sessions;

namespace FiftyCal.Agent;

/// <summary>
/// Game session reports: on start turns sessions cut off by a crash into reports, on stop saves the running session.
/// The recorder itself gets samples as an IMetricSink and frames from the FPS tracker.
/// </summary>
public sealed class GameSessionService(GameSessionRecorder recorder, FrameTracker frames, ILogger<GameSessionService> logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        frames.AddObserver(recorder);
        try { recorder.Start(); }
        catch (Exception ex) { logger.LogError(ex, "Отчёты по игровым сессиям не запустились"); }
        if (recorder.DataDirectory is { } dir) logger.LogInformation("Отчёты по игровым сессиям: {Dir}", dir);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        recorder.Stop();
        return Task.CompletedTask;
    }
}
