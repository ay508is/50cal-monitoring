using FiftyCal.BlackBox;

namespace FiftyCal.Agent;

/// <summary>Starts the black box (and analyzes an unclean previous session) on startup, marks a clean end on stop.</summary>
public sealed class BlackBoxService(BlackBoxRecorder recorder, ILogger<BlackBoxService> logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        // Event log queries can take a moment; do not block host startup.
        return Task.Run(() =>
        {
            try
            {
                var previous = recorder.Start();
                if (previous is not null)
                    logger.LogWarning("Предыдущая сессия завершилась аварийно. Отчёт: {Path}", previous.MarkdownPath);
            }
            catch (Exception ex)
            {
                // Чёрный ящик не должен ронять мониторинг.
                logger.LogError(ex, "Не удалось запустить чёрный ящик");
            }
        }, cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        try { recorder.Stop(); }
        catch (Exception ex) { logger.LogError(ex, "Ошибка при остановке чёрного ящика"); }
        return Task.CompletedTask;
    }
}
