using System.Text.Json;
using FiftyCal.Core.Benchmark;
using FiftyCal.Fps;
using FiftyCal.Sessions;

namespace FiftyCal.Agent;

/// <summary>
/// A/B benchmark: the overlay hotkey (Ctrl+Shift+B) or Bullet Monitor sends "toggle" over <see cref="BenchmarkProtocol.PipeName"/>;
/// the service measures every frame of the running game for 60 s (or until the second press) and saves the run with the
/// game's graphics settings into the sessions folder (_benchmarks), where the "Games" page compares runs.
/// </summary>
public sealed class BenchmarkService(GameSessionRecorder sessions, FrameTracker frames, GameTuningService tuning, InventoryService inventory,
    Microsoft.Extensions.Options.IOptions<SessionOptions> options, ILogger<BenchmarkService> logger) : BackgroundService
{
    private BenchmarkRecorder? _recorder;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await Task.Yield();
        var root = sessions.DataDirectory ?? options.Value.ResolvedDataDirectory;
        var recorder = _recorder = new BenchmarkRecorder(root, () => sessions.Current?.Game)
        {
            GraphicsProvider = tuning.ReadGraphics,
            GpuDriverProvider = () => inventory.ReadNow()?.Gpus is { Count: > 0 } gpus
                && (gpus.FirstOrDefault(g => !g.Name.Contains("Intel", StringComparison.OrdinalIgnoreCase)) ?? gpus[0]) is var g ? $"{g.Name} {g.Display}" : null,
        };
        recorder.Saved += (run, path) => logger.LogInformation("Замер {Game}: {Seconds:0} с, {Fps} FPS, 1% low {Low}; {Path}",
            run.Game, run.DurationSeconds, run.Frames.AvgFps, run.Frames.Low1Fps, path);
        frames.AddObserver(recorder);

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        var ticks = Task.Run(async () =>
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false)) recorder.Tick();
        }, ct);

        await LocalPipe.ServeAsync(BenchmarkProtocol.PipeName, line =>
        {
            BenchmarkRequest request;
            try { request = JsonSerializer.Deserialize<BenchmarkRequest>(line, BenchmarkProtocol.Json) ?? new(); }
            catch (JsonException) { request = new(); }
            var status = recorder.Handle(request);
            if (request.Op == BenchmarkProtocol.Toggle)
                logger.LogInformation("Замер: {State} {Game} {Error}", status.State, status.Game, status.Error);
            return JsonSerializer.Serialize(status, BenchmarkProtocol.Json);
        }, logger, ct);
        try { await ticks; } catch (OperationCanceledException) { }
    }
}
