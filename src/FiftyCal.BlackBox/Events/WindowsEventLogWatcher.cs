using System.Diagnostics.Eventing.Reader;
using System.Runtime.Versioning;

namespace FiftyCal.BlackBox.Events;

/// <summary>
/// Subscribes to events that can be detected while the system is still alive:
/// app crashes/hangs, GPU TDR, WHEA, storage errors, low memory.
/// (BugCheck and Kernel-Power 41 are written only after reboot and are picked up at next start.)
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsEventLogWatcher : IEventWatcher
{
    private static readonly EventKind[] LiveKinds =
    {
        EventKind.AppCrash, EventKind.AppHang, EventKind.ManagedCrash, EventKind.WerReport,
        EventKind.GpuTdr, EventKind.GpuDriverError, EventKind.WheaFatal, EventKind.WheaCorrected,
        EventKind.StorageError, EventKind.LowMemory,
    };

    private readonly List<EventLogWatcher> _watchers = new();

    public event Action<SystemEvent>? EventArrived;

    public List<string> Warnings { get; } = new();

    public void Start()
    {
        foreach (var group in EventCatalog.Queries.GroupBy(q => q.Log))
        {
            var parts = group.Select(q =>
            {
                var ids = q.EventIds.Length == 0 ? "" : " and (" + string.Join(" or ", q.EventIds.Select(i => $"EventID={i}")) + ")";
                return $"System[Provider[@Name='{q.Provider}']{ids}]";
            });
            var xpath = "*[" + string.Join(" or ", parts) + "]";
            try
            {
                var w = new EventLogWatcher(new EventLogQuery(group.Key, PathType.LogName, xpath));
                w.EventRecordWritten += (_, e) => OnRecord(e, group.Key);
                w.Enabled = true;
                _watchers.Add(w);
            }
            catch (Exception e) when (e is EventLogException or UnauthorizedAccessException)
            {
                Warnings.Add($"{group.Key}: {e.Message}");
            }
        }
    }

    private void OnRecord(EventRecordWrittenEventArgs e, string log)
    {
        if (e.EventRecord is null) return;
        using var record = e.EventRecord;
        var ev = WindowsEventLogSource.Convert(record, log);
        if (ev is not null && LiveKinds.Contains(ev.Kind)) EventArrived?.Invoke(ev);
    }

    public void Dispose()
    {
        foreach (var w in _watchers)
        {
            try { w.Enabled = false; } catch (EventLogException) { }
            w.Dispose();
        }
        _watchers.Clear();
    }
}
