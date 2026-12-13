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
    private FlightJournal? _journal;
    private string? _dataDir;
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

    /// <summary>Folder actually used for the journal, marker and reports (primary or fallback); null = memory only.</summary>
    public string? DataDirectory => _dataDir;

    /// <summary>Snapshot of the in-memory ring, oldest first.</summary>
    public IReadOnlyList<MetricSample> Recent => _ring.Snapshot();

    /// <summary>
    /// Checks how the previous session ended, writes a report if it was cut off, then starts a new session.
    /// Returns the report of the previous session, if one was written.
    /// </summary>
    public IncidentReportFiles? Start()
    {
        var primary = _options.ResolvedDataDirectory;
        var fallback = _options.ResolvedFallbackDataDirectory;
        var candidates = new[] { primary, fallback }.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        // 1. Pick a folder we can write to. Never throw: without any folder the black box still works in memory.
        _session = new SessionState(Guid.NewGuid().ToString("N"), _time.GetUtcNow(), _bootTime(), SessionState.Running, Machine: Environment.MachineName);
        foreach (var dir in candidates)
        {
            if (TryUseDirectory(dir)) break;
        }
        if (_dataDir is null)
            _log.LogError("Black box: no writable folder ({Dirs}); working in memory only, crashes that restart Windows will not be reported", string.Join(", ", candidates));
        else if (!string.Equals(_dataDir, primary, StringComparison.OrdinalIgnoreCase))
            _log.LogWarning("Black box: {Primary} is not writable (probably created by an administrator run); using {Fallback}", primary, _dataDir);

        // 2. Report previous sessions that ended badly, in every folder we know about.
        IncidentReportFiles? previous = null;
        foreach (var dir in candidates)
        {
            try { previous = AnalyzePreviousSessionIn(dir, candidates) ?? previous; }
            catch (Exception e) { _log.LogError(e, "Black box: failed to analyze the previous session in {Dir}", dir); }
        }

        // 3. Start the new journal (after the analysis, which reads the old one).
        if (_dataDir is not null)
        {
            try
            {
                _journal = new FlightJournal(Path.Combine(_dataDir, "journal"), _options.JournalSegmentSamples, _options.JournalFlushInterval);
                _journal.Reset();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _journal = null;
                _log.LogError(e, "Black box: cannot create the journal in {Dir}; metrics kept in memory only", _dataDir);
            }
        }

        if (_watcher is not null)
        {
            _watcher.EventArrived += OnLiveEvent;
            try { _watcher.Start(); }
            catch (Exception e) { _log.LogWarning(e, "Black box: live event subscription failed"); }
        }
        return previous;
    }

    /// <summary>Uses the folder if the session marker can be written there. The previous marker is read first.</summary>
    private bool TryUseDirectory(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _log.LogWarning("Black box: cannot create {Dir}: {Error}", dir, e.Message);
            return false;
        }

        // Keep the previous marker for analysis: write ours under a temporary name first to test access.
        var marker = Path.Combine(dir, "session.json");
        _pendingPrevious[dir] = SessionMarker.Read(marker);
        var error = SessionMarker.TryWrite(Path.Combine(dir, "session.probe.json"), _session!);
        if (error is not null)
        {
            _log.LogWarning("Black box: {Dir} is not writable: {Error}", dir, error.Message);
            return false;
        }
        try { File.Delete(Path.Combine(dir, "session.probe.json")); } catch (Exception) { }
        error = SessionMarker.TryWrite(marker, _session!);
        if (error is not null)
        {
            _log.LogWarning("Black box: cannot write the session marker in {Dir}: {Error}", dir, error.Message);
            return false;
        }
        _dataDir = dir;
        return true;
    }

    private readonly Dictionary<string, SessionState?> _pendingPrevious = new(StringComparer.OrdinalIgnoreCase);

    private IncidentReportFiles? AnalyzePreviousSessionIn(string dir, string[] allDirs)
    {
        var prev = _pendingPrevious.TryGetValue(dir, out var p) ? p : SessionMarker.Read(Path.Combine(dir, "session.json"));
        if (prev is not { State: SessionState.Running } || prev.SessionId == _session?.SessionId) return null;
        if (HandledSessions.Contains(allDirs, prev.SessionId)) return null;
        if (_dataDir is null)
        {
            _log.LogWarning("Black box: previous session {Id} ended unexpectedly, but there is no writable folder for the report", prev.SessionId);
            return null;
        }

        var files = AnalyzePreviousSession(prev, Path.Combine(dir, "journal"));
        HandledSessions.Add(_dataDir, prev.SessionId);
        return files;
    }

    public void Record(MetricSample sample)
    {
        _ring.Add(sample);
        if (_journalBroken || _journal is null) return;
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

    /// <summary>Marks the session as cleanly ended. Call on normal shutdown. Never throws.</summary>
    public void Stop()
    {
        try
        {
            if (_watcher is not null) _watcher.EventArrived -= OnLiveEvent;
            _watcher?.Dispose();
        }
        catch (Exception e) { _log.LogWarning(e, "Black box: stopping the event watcher failed"); }

        try { _journal?.Dispose(); }
        catch (Exception e) { _log.LogWarning(e, "Black box: closing the journal failed"); }

        if (_session is not null && _dataDir is not null)
        {
            var error = SessionMarker.TryWrite(Path.Combine(_dataDir, "session.json"), _session with { State = SessionState.Clean, EndedAt = _time.GetUtcNow() });
            if (error is not null)
                _log.LogWarning("Black box: could not mark the session as cleanly ended: {Error}", error.Message);
        }
        _session = null;
    }

    public void Dispose()
    {
        Stop();
        _reportLock.Dispose();
    }

    private IncidentReportFiles AnalyzePreviousSession(SessionState prev, string journalDir)
    {
        var samples = FlightJournal.ReadAll(journalDir);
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
        var dir = _dataDir ?? throw new InvalidOperationException("Black box has no writable folder for reports.");
        var files = ReportWriter.Write(report, Path.Combine(dir, "reports"));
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
