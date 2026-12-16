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
    private readonly IGameCrashLocator _gameCrashes;
    private readonly TimeProvider _time;
    private readonly Func<DateTimeOffset> _bootTime;
    private readonly Func<SystemCapabilities> _capabilities;
    private readonly Func<string, KernelDumpInfo?> _readDump;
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
        Func<SystemCapabilities>? capabilities = null,
        Func<string, KernelDumpInfo?>? readDump = null,
        IGameCrashLocator? gameCrashes = null)
    {
        _gameCrashes = gameCrashes ?? new NoGameCrashes();
        _readDump = readDump ?? (path => KernelDumpReader.TryRead(path));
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
            return new BlackBoxRecorder(options, new WindowsEventLogSource(), new WindowsEventLogWatcher(), new DumpLocator(), logger,
                gameCrashes: options.WatchGameCrashReports ? new GameCrashLocator() : null);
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
        MaybeCheckGameCrashes();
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
    public Task<IncidentReportFiles> DumpAsync(string reason, SystemEvent? trigger = null, CancellationToken cancellationToken = default) =>
        DumpAsync(reason, trigger, null, cancellationToken);

    private async Task<IncidentReportFiles> DumpAsync(string reason, SystemEvent? trigger, GameCrash? gameCrash, CancellationToken cancellationToken)
    {
        await _reportLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var now = _time.GetUtcNow();
            var incidentTime = trigger?.Time ?? gameCrash?.Time ?? now;
            var samples = _ring.Snapshot();
            var ctx = new IncidentContext(
                trigger is null && gameCrash is null ? IncidentTrigger.Manual : IncidentTrigger.LiveEvent,
                incidentTime,
                reason,
                trigger,
                SystemRebooted: null,
                BootTime: _session?.BootTime,
                Events: QueryEvents(incidentTime - _options.EventLookBefore, now),
                Dumps: FindDumps(incidentTime - _options.EventLookBefore, now),
                Metrics: MetricsSummarizer.Summarize(samples.Where(s => s.Timestamp <= incidentTime + _options.LiveReportDelay).ToList(),
                    _options.MetricWindow, _options.Thresholds, _options.MaxSeriesPoints),
                DataGaps: Gaps(samples),
                GameCrashes: FindGameCrashes(incidentTime - _options.EventLookBefore, now));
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
        try { _lateDumpCts.Cancel(); } catch (ObjectDisposedException) { }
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
            DataGaps: Gaps(samples),
            GameCrashes: FindGameCrashes(lastSeen - _options.EventLookBefore, now));
        var files = Publish(ctx);
        if (rebooted && !ctx.Dumps.Any(d => d.Analysis is not null) && _options.LateDumpWait > TimeSpan.Zero)
            WatchForLateDump(ctx, files.Directory, lastSeen);
        return files;
    }

    /// <summary>
    /// After a BSOD Windows copies the minidump to C:\Windows\Minidump (and logs BugCheck 1001) during the next boot,
    /// often after the monitor service has already started. Keep looking for a while and rewrite the report when they appear.
    /// </summary>
    private void WatchForLateDump(IncidentContext ctx, string reportDir, DateTimeOffset lastSeen)
    {
        var token = _lateDumpCts.Token;
        var known = ctx.Events.Count(e => e.Kind == EventKind.BugCheck);
        LateDumpTask = Task.Run(async () =>
        {
            var deadline = _time.GetUtcNow() + _options.LateDumpWait;
            try
            {
                while (_time.GetUtcNow() < deadline)
                {
                    await Task.Delay(_options.LateDumpPollInterval, _time, token).ConfigureAwait(false);
                    var now = _time.GetUtcNow();
                    var dumps = FindDumps(lastSeen - _options.EventLookBefore, now);
                    var events = QueryEvents(lastSeen - _options.EventLookBefore, now);
                    var newDump = dumps.Any(d => d.Analysis is not null);
                    var newBugCheck = events.Count(e => e.Kind == EventKind.BugCheck) > known;
                    if (!newDump && !newBugCheck) continue;

                    await _reportLock.WaitAsync(token).ConfigureAwait(false);
                    try { Publish(ctx with { Events = events, Dumps = dumps }, reportDir); }
                    finally { _reportLock.Release(); }
                    _log.LogWarning("Black box: crash dump / BugCheck event appeared after start; report {Dir} updated", reportDir);
                    if (newDump) return;
                    known = events.Count(e => e.Kind == EventKind.BugCheck);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception e) { _log.LogError(e, "Black box: waiting for a late crash dump failed"); }
        });
    }

    /// <summary>Background check for a minidump that Windows writes after the monitor started (for tests).</summary>
    internal Task? LateDumpTask { get; private set; }

    private readonly CancellationTokenSource _lateDumpCts = new();

    private IncidentReportFiles Publish(IncidentContext ctx, string? existingDirectory = null)
    {
        var report = CrashCorrelator.Analyze(ctx, Environment.MachineName, RuntimeInformation.OSDescription, _time.GetUtcNow());
        var dir = _dataDir ?? throw new InvalidOperationException("Black box has no writable folder for reports.");
        var reports = Path.Combine(dir, "reports");
        ReportContext context;
        try { context = ReportContextLoader.Load(_options, ctx.IncidentTime, reports); }
        catch (Exception e)
        {
            // Context is extra: never lose the report because another feature's files could not be read.
            _log.LogWarning(e, "Black box: could not read alerts, game sessions or stress tests for the report");
            context = ReportContext.Empty with { Problems = ["Alerts, game sessions and stress tests could not be read: " + e.Message] };
        }
        var build = new ReportBuildOptions { AnswerLanguage = _options.AnswerLanguage, TimelineLookBefore = _options.AlertsLookBefore };
        var files = existingDirectory is not null
            ? ReportWriter.Rewrite(report, existingDirectory, context, build, _options.MarkdownBudgetBytes)
            : ReportWriter.Write(report, reports, context, build, _options.MarkdownBudgetBytes);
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

    // ---- Game engine crash reports: no Windows event announces them, so look for new ones every minute ----

    private DateTimeOffset _nextGameCrashCheck = DateTimeOffset.MinValue;
    private DateTimeOffset _gameCrashCheckedUpTo = DateTimeOffset.MinValue;
    private readonly HashSet<string> _reportedGameCrashes = new(StringComparer.OrdinalIgnoreCase);
    private int _gameCrashScanRunning;

    /// <summary>The running background scan for game crash reports (for tests).</summary>
    internal Task? GameCrashScanTask { get; private set; }

    private void MaybeCheckGameCrashes()
    {
        if (_gameCrashes is NoGameCrashes || _session is null || _options.GameCrashPollInterval <= TimeSpan.Zero) return;
        var now = _time.GetUtcNow();
        if (now < _nextGameCrashCheck) return;
        _nextGameCrashCheck = now + _options.GameCrashPollInterval;
        if (Interlocked.Exchange(ref _gameCrashScanRunning, 1) == 1) return;
        // First scan covers the time since this session started: crashes from before are part of the previous session's report.
        var from = _gameCrashCheckedUpTo == DateTimeOffset.MinValue ? _session.StartedAt : _gameCrashCheckedUpTo;
        GameCrashScanTask = Task.Run(async () =>
        {
            try
            {
                var found = _gameCrashes.Find(from - TimeSpan.FromMinutes(2), now)
                    .Where(c => c.Time >= _session!.StartedAt && _reportedGameCrashes.Add(c.Folder + "|" + c.Time.UtcTicks))
                    .ToList();
                _gameCrashCheckedUpTo = now;
                foreach (var crash in found)
                {
                    // A Windows app crash event for the same crash may already have produced a report: still write this one,
                    // it carries what the event lacks (engine error, GPU dump, battery), but not twice within the debounce.
                    _lastLiveReport = _time.GetUtcNow();
                    await DumpAsync($"Game crash report: {crash.DisplayName} {crash.CrashType}" + (crash.ErrorMessage is { } m ? $" ({m})" : ""), null, crash, CancellationToken.None).ConfigureAwait(false);
                }
            }
            catch (Exception e) { _log.LogWarning(e, "Black box: game crash report scan failed"); }
            finally { Interlocked.Exchange(ref _gameCrashScanRunning, 0); }
        });
    }

    private IReadOnlyList<GameCrash> FindGameCrashes(DateTimeOffset from, DateTimeOffset to)
    {
        try { return _gameCrashes.Find(from, to); }
        catch (Exception e) { _log.LogWarning(e, "Black box: game crash report search failed"); return Array.Empty<GameCrash>(); }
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
        IReadOnlyList<CrashDump> found;
        try { found = _dumps.Find(from, to); }
        catch (Exception e) { _log.LogWarning(e, "Black box: dump search failed"); return Array.Empty<CrashDump>(); }
        return found.Select(AnalyzeDump).ToList();
    }

    /// <summary>Reads the stop code and the faulting driver from kernel dumps. Never throws.</summary>
    private CrashDump AnalyzeDump(CrashDump d)
    {
        if (!d.IsKernelDump || d.Analysis is not null) return d;
        try
        {
            var info = _readDump(d.Path);
            if (info is null) _log.LogWarning("Black box: could not read crash dump {Path} (not a 64-bit kernel dump, or no access)", d.Path);
            return d with { Analysis = info };
        }
        catch (Exception e)
        {
            _log.LogWarning(e, "Black box: crash dump {Path} could not be parsed", d.Path);
            return d;
        }
    }
}
