using System.Runtime.InteropServices;
using FiftyCal.BlackBox.Analysis;
using FiftyCal.BlackBox.Buffer;
using FiftyCal.BlackBox.Events;
using FiftyCal.BlackBox.Reporting;
using FiftyCal.Core.Abstractions;
using FiftyCal.Core.Diagnostics;
using FiftyCal.Core.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FiftyCal.BlackBox;

/// <summary>
/// The black box. Usage from the agent:
///   Start() once at startup (analyzes an unclean previous session, if any);
///   Record()/WriteAsync() on every sampling tick;
///   DumpAsync() whenever a report is wanted;
///   Stop() on clean shutdown.
/// Live events (app crash, GPU TDR, WHEA...) produce reports automatically.
/// </summary>
public sealed class BlackBoxRecorder : IMetricSink, IDisposable
{
    /// <summary>Events that produce a report on their own while running. Others are only included as context.</summary>
    private static readonly HashSet<EventKind> ReportableLiveKinds = new()
    {
        EventKind.AppCrash, EventKind.AppHang, EventKind.ManagedCrash, EventKind.GpuTdr, EventKind.WheaFatal, EventKind.LowMemory,
    };

    private readonly BlackBoxOptions _options;
    private readonly IEventSource _events;
    private readonly IEventWatcher? _watcher;
    private readonly IDumpLocator _dumps;
    private readonly TimeProvider _time;
    private readonly Func<DateTimeOffset> _bootTime;
    private readonly Func<SystemCapabilities> _capabilities;
    private readonly ILogger _log;
    private readonly RingBuffer<MetricSample> _ring;
    private readonly FlightJournal _journal;
    private readonly SemaphoreSlim _reportLock = new(1, 1);
    private SessionState? _session;
    private DateTimeOffset _lastLiveReport = DateTimeOffset.MinValue;
    private bool _journalBroken;

    public BlackBoxRecorder(
        BlackBoxOptions options,
        IEventSource events,
        IEventWatcher? watcher,
        IDumpLocator dumps,
        ILogger<BlackBoxRecorder>? logger = null,
        TimeProvider? time = null,
        Func<DateTimeOffset>? bootTime = null,
        Func<SystemCapabilities>? capabilities = null)
    {
        _capabilities = capabilities ?? SystemCapabilities.Detect;
        _options = options;
        _events = events;
        _watcher = watcher;
        _dumps = dumps;
        _time = time ?? TimeProvider.System;
        _bootTime = bootTime ?? (() => _time.GetUtcNow() - TimeSpan.FromMilliseconds(Environment.TickCount64));
        _log = (ILogger?)logger ?? NullLogger.Instance;
        _ring = new RingBuffer<MetricSample>(options.RingCapacity);
        _journal = new FlightJournal(options.JournalDirectory, options.JournalSegmentSamples, options.JournalFlushInterval);
    }

    /// <summary>Creates a recorder with the real Windows event sources (or no-op sources on other systems).</summary>
    public static BlackBoxRecorder Create(BlackBoxOptions options, ILogger<BlackBoxRecorder>? logger = null)
    {
        if (OperatingSystem.IsWindows())
            return new BlackBoxRecorder(options, new WindowsEventLogSource(), new WindowsEventLogWatcher(), new DumpLocator(), logger);
        return new BlackBoxRecorder(options, new NullEventSource(), null, new DumpLocator(Array.Empty<(string, string, DumpKind, bool)>()), logger);
    }

    /// <summary>Raised after a report has been written.</summary>
    public event Action<IncidentReportFiles>? IncidentRecorded;

    /// <summary>Snapshot of the in-memory ring, oldest first.</summary>
    public IReadOnlyList<MetricSample> Recent => _ring.Snapshot();

    /// <summary>
    /// Checks how the previous session ended, writes a report if it was cut off, then starts a new session.
    /// Returns the report of the previous session, if one was written.
    /// </summary>
    public IncidentReportFiles? Start()
    {
        Directory.CreateDirectory(_options.ResolvedDataDirectory);
        IncidentReportFiles? previous = null;

        var prev = SessionMarker.Read(_options.SessionFile);
        if (prev is { State: SessionState.Running })
        {
            try { previous = AnalyzePreviousSession(prev); }
            catch (Exception e) { _log.LogError(e, "Black box: failed to analyze the previous session"); }
        }

        _journal.Reset();
        _session = new SessionState(Guid.NewGuid().ToString("N"), _time.GetUtcNow(), _bootTime(), SessionState.Running, Machine: Environment.MachineName);
        SessionMarker.Write(_options.SessionFile, _session);

        if (_watcher is not null)
        {
            _watcher.EventArrived += OnLiveEvent;
            try { _watcher.Start(); }
            catch (Exception e) { _log.LogWarning(e, "Black box: live event subscription failed"); }
        }
        return previous;
    }

    public void Record(MetricSample sample)
    {
        _ring.Add(sample);
        if (_journalBroken) return;
        try { _journal.Append(sample); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _journalBroken = true; // keep working in memory; do not spam the log every tick
            _log.LogError(e, "Black box: journal write failed, continuing in memory only");
        }
    }

    ValueTask IMetricSink.WriteAsync(MetricSample sample, CancellationToken cancellationToken)
    {
        Record(sample);
        return ValueTask.CompletedTask;
    }

    /// <summary>Writes a report from the current in-memory ring and recent events.</summary>
    public async Task<IncidentReportFiles> DumpAsync(string reason, SystemEvent? trigger = null, CancellationToken cancellationToken = default)
    {
        await _reportLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var now = _time.GetUtcNow();
            var incidentTime = trigger?.Time ?? now;
            var samples = _ring.Snapshot();
            var ctx = new IncidentContext(
                trigger is null ? IncidentTrigger.Manual : IncidentTrigger.LiveEvent,
                incidentTime,
                reason,
                trigger,
                SystemRebooted: null,
                BootTime: _session?.BootTime,
                Events: QueryEvents(incidentTime - _options.EventLookBefore, now),
                Dumps: FindDumps(incidentTime - _options.EventLookBefore, now),
                Metrics: MetricsSummarizer.Summarize(samples, _options.MetricWindow, _options.Thresholds, _options.MaxSeriesPoints),
                DataGaps: Gaps(samples));
            return Publish(ctx);
        }
        finally
        {
            _reportLock.Release();
        }
    }

    /// <summary>Marks the session as cleanly ended. Call on normal shutdown.</summary>
    public void Stop()
    {
        if (_watcher is not null) _watcher.EventArrived -= OnLiveEvent;
        _watcher?.Dispose();
        _journal.Dispose();
        if (_session is not null)
        {
            SessionMarker.Write(_options.SessionFile, _session with { State = SessionState.Clean, EndedAt = _time.GetUtcNow() });
            _session = null;
        }
    }

    public void Dispose()
    {
        Stop();
        _reportLock.Dispose();
    }

    private IncidentReportFiles AnalyzePreviousSession(SessionState prev)
    {
        var samples = FlightJournal.ReadAll(_options.JournalDirectory);
        var lastSeen = samples.Count > 0 ? samples[^1].Timestamp : prev.StartedAt;
        var now = _time.GetUtcNow();
        var boot = _bootTime();
        // Small tolerance: boot time from tick count is approximate.
        var rebooted = boot > lastSeen - TimeSpan.FromSeconds(5);

        var ctx = new IncidentContext(
            IncidentTrigger.PreviousSessionEndedUnexpectedly,
            lastSeen,
            "previous monitoring session did not end cleanly",
            TriggerEvent: null,
            SystemRebooted: rebooted,
            BootTime: boot,
            Events: QueryEvents(lastSeen - _options.EventLookBefore, now),
            Dumps: FindDumps(lastSeen - _options.EventLookBefore, now),
            Metrics: MetricsSummarizer.Summarize(samples, _options.MetricWindow, _options.Thresholds, _options.MaxSeriesPoints),
            DataGaps: Gaps(samples));
        return Publish(ctx);
    }

    private IncidentReportFiles Publish(IncidentContext ctx)
    {
        var report = CrashCorrelator.Analyze(ctx, Environment.MachineName, RuntimeInformation.OSDescription, _time.GetUtcNow());
        var files = ReportWriter.Write(report, _options.ReportsDirectory);
        _log.LogWarning("Black box: incident report written: {Summary} -> {Path}", report.Summary, files.MarkdownPath);
        try { IncidentRecorded?.Invoke(files); }
        catch (Exception e) { _log.LogError(e, "Black box: IncidentRecorded handler failed"); }
        return files;
    }

    private void OnLiveEvent(SystemEvent e)
    {
        if (!ReportableLiveKinds.Contains(e.Kind)) return;
        var now = _time.GetUtcNow();
        // GUESS: 30 s debounce, one incident often produces a burst of events (1000 + 1001 + 4101...).
        if (now - _lastLiveReport < TimeSpan.FromSeconds(30)) return;
        _lastLiveReport = now;

        _ = Task.Run(async () =>
        {
            try
            {
                // Wait for follow-up events (WER report, dump) and a few samples after the event.
                await Task.Delay(_options.LiveReportDelay, _time).ConfigureAwait(false);
                await DumpAsync($"{e.Kind}: {e.Provider} {e.EventId}", e).ConfigureAwait(false);
            }
            catch (Exception ex) { _log.LogError(ex, "Black box: live report failed"); }
        });
    }

    private List<string> Gaps(IReadOnlyList<MetricSample> samples)
    {
        var gaps = new List<string>(MetricsSummarizer.DetectGaps(samples));
        try { gaps.AddRange(_capabilities().Gaps()); }
        catch (Exception e) { _log.LogWarning(e, "Black box: capability check failed"); }
        return gaps;
    }

    private IReadOnlyList<SystemEvent> QueryEvents(DateTimeOffset from, DateTimeOffset to)
    {
        try { return _events.Query(from, to); }
        catch (Exception e) { _log.LogWarning(e, "Black box: event log query failed"); return Array.Empty<SystemEvent>(); }
    }

    private IReadOnlyList<CrashDump> FindDumps(DateTimeOffset from, DateTimeOffset to)
    {
        try { return _dumps.Find(from, to); }
        catch (Exception e) { _log.LogWarning(e, "Black box: dump search failed"); return Array.Empty<CrashDump>(); }
    }
}
