using System.Diagnostics;
using System.Security.Principal;
using FiftyCal.Core.Abstractions;
using FiftyCal.Core.Options;
using Microsoft.Extensions.Options;

namespace FiftyCal.Agent;

/// <summary>Главный цикл: раз в SampleIntervalMs опрашивает сенсоры и раздаёт снимок всем получателям.</summary>
public sealed class MonitoringWorker(
    ISensorSource source,
    IEnumerable<IMetricSink> sinks,
    IOptions<MonitoringOptions> options,
    ILogger<MonitoringWorker> logger) : BackgroundService
{
    private readonly IMetricSink[] _sinks = sinks.ToArray();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromMilliseconds(options.Value.EffectiveIntervalMs);

        if (OperatingSystem.IsWindows() && !IsElevated())
            logger.LogWarning("Запущено без прав администратора: часть сенсоров (температуры CPU, напряжения, SMART) будет недоступна.");

        // Открытие драйверов LHM может занять пару секунд, не блокируем старт хоста.
        await Task.Run(source.Open, stoppingToken);
        logger.LogInformation("Мониторинг запущен, интервал {Interval} мс, получателей: {Sinks}", interval.TotalMilliseconds, _sinks.Length);

        using var timer = new PeriodicTimer(interval);
        var slowTickThreshold = interval * 0.8;
        do
        {
            var sw = Stopwatch.StartNew();
            try
            {
                var sample = source.Read();
                foreach (var sink in _sinks)
                    await sink.WriteAsync(sample, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Одна неудачная выборка не должна ронять службу.
                logger.LogError(ex, "Ошибка при опросе сенсоров");
            }

            if (sw.Elapsed > slowTickThreshold)
                logger.LogWarning("Опрос занял {Elapsed} мс, это почти весь интервал", sw.ElapsedMilliseconds);
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public override void Dispose()
    {
        source.Dispose();
        base.Dispose();
    }

    private static bool IsElevated()
    {
        if (!OperatingSystem.IsWindows())
            return false;
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
}
