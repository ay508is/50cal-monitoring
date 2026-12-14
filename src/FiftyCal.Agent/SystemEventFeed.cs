using FiftyCal.BlackBox.Events;
using FiftyCal.Core.Alerts;
using FiftyCal.Core.Live;

namespace FiftyCal.Agent;

/// <summary>
/// Живые системные события для предупреждений: WHEA, TDR, ошибки GPU-драйвера и диска, нехватка памяти.
/// Подписывается на журнал Windows сам (отдельно от чёрного ящика) и держит последние 15 минут,
/// а <see cref="LiveFeedService"/> кладёт их в каждый снимок: оверлей и окно увидят их, даже если подключились позже.
/// </summary>
public sealed class SystemEventFeed(ILogger<SystemEventFeed> logger) : IHostedService, IDisposable
{
    private const int MaxEvents = 30;
    private static readonly HashSet<EventKind> Kinds =
        [EventKind.WheaCorrected, EventKind.WheaFatal, EventKind.GpuTdr, EventKind.GpuDriverError, EventKind.StorageError, EventKind.LowMemory];

    private readonly object _lock = new();
    private readonly List<SystemEventSnapshot> _events = [];
    private IEventWatcher? _watcher;

    /// <summary>События за последние 15 минут, старые первыми; null, если их нет.</summary>
    public IReadOnlyList<SystemEventSnapshot>? Recent(DateTimeOffset now)
    {
        lock (_lock)
        {
            _events.RemoveAll(e => now - e.Time > AlertEngine.EventMaxAge);
            return _events.Count == 0 ? null : _events.ToArray();
        }
    }

    /// <summary>Для тестов и не-Windows: добавить событие вручную.</summary>
    public void Add(SystemEvent e)
    {
        if (!Kinds.Contains(e.Kind)) return;
        var text = e.Message?.Split('\n', 2)[0].Trim();
        if (text is { Length: > 300 }) text = text[..300];
        var snap = new SystemEventSnapshot { Time = e.Time.ToUniversalTime(), Kind = e.Kind.ToString(), Source = $"{e.Provider} {e.EventId}", Text = text };
        lock (_lock)
        {
            _events.Add(snap);
            if (_events.Count > MaxEvents) _events.RemoveAt(0);
        }
        logger.LogWarning("Системное событие для предупреждений: {Kind} {Source}: {Text}", snap.Kind, snap.Source, snap.Text);
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows()) return Task.CompletedTask;
        return Task.Run(() =>
        {
            try
            {
                var w = new WindowsEventLogWatcher();
                w.EventArrived += Add;
                w.Start();
                foreach (var warning in w.Warnings) logger.LogWarning("Журнал событий для предупреждений: {Warning}", warning);
                _watcher = w;
            }
            catch (Exception ex)
            {
                // Без подписки остаются предупреждения по датчикам.
                logger.LogWarning(ex, "Не удалось подписаться на журнал событий Windows для предупреждений");
            }
        }, cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        Dispose();
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        _watcher?.Dispose();
        _watcher = null;
    }
}
