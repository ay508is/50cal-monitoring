namespace FiftyCal.BlackBox.Events;

/// <summary>Reads crash-relevant system events for a time window.</summary>
public interface IEventSource
{
    IReadOnlyList<SystemEvent> Query(DateTimeOffset from, DateTimeOffset to);
}

/// <summary>Live notifications about crash-relevant events while the monitor runs.</summary>
public interface IEventWatcher : IDisposable
{
    event Action<SystemEvent>? EventArrived;
    void Start();
}

/// <summary>Used on non-Windows systems and in tests: returns nothing.</summary>
public sealed class NullEventSource : IEventSource
{
    public IReadOnlyList<SystemEvent> Query(DateTimeOffset from, DateTimeOffset to) => Array.Empty<SystemEvent>();
}
