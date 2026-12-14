using System.Diagnostics;
using System.Security.Principal;
using FiftyCal.Core.Abstractions;
using FiftyCal.Core.Models;
using FiftyCal.Core.Options;
using Microsoft.Extensions.Options;

namespace FiftyCal.Agent;

/// <summary>Главный цикл: раз в SampleIntervalMs опрашивает сенсоры и раздаёт снимок всем получателям.</summary>
public sealed class MonitoringWorker(
    ISensorSource source,
    IEnumerable<IMetricSink> sinks,
    IEnumerable<IReadingContributor> contributors,
    IOptions<MonitoringOptions> options,
    ILogger<MonitoringWorker> logger) : BackgroundService
{
    private readonly IMetricSink[] _sinks = sinks.ToArray();
    private readonly IReadingContributor[] _contributors = contributors.ToArray();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromMilliseconds(options.Value.EffectiveIntervalMs);

        // Служба должна опрашивать датчики и под полной нагрузкой (игра, стресс-тест): иначе в журнале дыры,
        // а стресс-тест останавливается «без данных». Сам опрос лёгкий, повышенный приоритет ничего не отнимает.
        try { Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.AboveNormal; }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or PlatformNotSupportedException or InvalidOperationException)
        {
            logger.LogDebug(ex, "Не удалось повысить приоритет службы");
        }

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
                var sample = AddContributed(source.Read());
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

    /// <summary>Appends readings from other components (FPS...) to the hardware sample.</summary>
    private MetricSample AddContributed(MetricSample sample)
    {
        if (_contributors.Length == 0) return sample;
        var readings = new List<SensorReading>(sample.Readings);
        foreach (var c in _contributors)
        {
            try { c.Contribute(sample.Timestamp, readings); }
            catch (Exception ex) { logger.LogError(ex, "Ошибка в {Contributor}", c.GetType().Name); }
        }
        return sample with { Readings = readings };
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
