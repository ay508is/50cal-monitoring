using System.Diagnostics;
using FiftyCal.Core.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FiftyCal.Fps.PresentMon;

/// <summary>
/// Runs Intel PresentMon (console, MIT license) as a child process and feeds its CSV stream into <see cref="FrameTracker"/>.
/// PresentMon reads the same ETW events Windows uses for presentation (DXGI, D3D9, DxgKrnl, Win32k): no injection into
/// the game, works with DirectX 9-12, Vulkan and OpenGL, anti-cheat safe. Needs administrator rights (or the
/// "Performance Log Users" group); the agent service runs as LocalSystem, so that is normally given.
/// Restarts PresentMon with a growing delay if it exits.
/// </summary>
public sealed class PresentMonRunner(
    FrameTracker tracker,
    IOptions<FpsOptions> options,
    ILogger<PresentMonRunner> logger) : BackgroundService
{
    public const string GapKey = "fps";
    private static readonly TimeSpan MaxRestartDelay = TimeSpan.FromMinutes(5);

    private readonly FpsOptions _options = options.Value;
    private Process? _process;

    /// <summary>Command line for PresentMon (without the exe). Public for tests and for running it by hand when debugging.</summary>
    public static IReadOnlyList<string> BuildArguments(FpsOptions o)
    {
        var args = new List<string>
        {
            "--output_stdout", "--no_console_stats",
            "--session_name", o.SessionName, "--stop_existing_session",
            "--qpc_time_ms",      // timestamps on the QPC clock = Stopwatch in our process
            "--no_track_input",   // click-to-photon latency: not needed, saves events
        };
        if (!o.TrackGpu) args.Add("--no_track_gpu");
        foreach (var name in o.ExcludeProcesses.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            args.Add("--exclude");
            args.Add(name);
        }
        return args;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            logger.LogInformation("FPS: capture is turned off (Fps:Enabled = false)");
            return;
        }
        if (!OperatingSystem.IsWindows())
        {
            DataGaps.Set(GapKey, "FPS / frame times: not recorded (PresentMon works only on Windows).");
            logger.LogInformation("FPS: PresentMon works only on Windows, FPS capture is off");
            return;
        }

        var exe = _options.ResolvedPresentMonPath;
        if (!File.Exists(exe))
        {
            DataGaps.Set(GapKey, $"FPS / frame times: not recorded, PresentMon.exe was not found at {exe}. Rebuild the agent (the build downloads it) or set Fps:PresentMonPath.");
            logger.LogWarning("FPS: PresentMon not found at {Path}; FPS will not be recorded. Rebuild the agent or set Fps:PresentMonPath", exe);
            return;
        }

        var delay = _options.RestartDelay;
        _ = Task.Run(() => LogGameChangesAsync(stoppingToken), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            var started = Stopwatch.StartNew();
            var (frames, exitCode, stderr) = await RunOnceAsync(exe, stoppingToken).ConfigureAwait(false);
            if (stoppingToken.IsCancellationRequested) break;

            if (frames > 0 || started.Elapsed > TimeSpan.FromMinutes(1)) delay = _options.RestartDelay;
            var reason = Describe(exitCode, stderr);
            DataGaps.Set(GapKey, $"FPS / frame times: PresentMon stopped ({reason}); FPS data may be missing around this time.");
            logger.LogWarning("FPS: PresentMon exited with code {Code} after {Elapsed:0} s ({Reason}); restarting in {Delay} s",
                exitCode, started.Elapsed.TotalSeconds, reason, delay.TotalSeconds);
            try { await Task.Delay(delay, stoppingToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
            delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, MaxRestartDelay.Ticks));
        }
    }

    private async Task<(long Frames, int? ExitCode, string Stderr)> RunOnceAsync(string exe, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(exe)!,
        };
        foreach (var a in BuildArguments(_options)) psi.ArgumentList.Add(a);

        var stderr = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var p = new Process { StartInfo = psi };
        p.ErrorDataReceived += (_, e) =>
        {
            if (string.IsNullOrWhiteSpace(e.Data)) return;
            stderr.Enqueue(e.Data);
            while (stderr.Count > 20) stderr.TryDequeue(out string? _);
        };

        try
        {
            if (!p.Start()) return (0, null, "could not start");
        }
        catch (Exception e)
        {
            return (0, null, e.Message);
        }
        _process = p;
        p.BeginErrorReadLine();
        logger.LogInformation("FPS: PresentMon started (pid {Pid}, session {Session})", p.Id, _options.SessionName);

        var parser = new PresentMonCsvParser();
        long frames = 0;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var line = await p.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false);
                if (line is null) break; // PresentMon exited
                if (!parser.TryParse(line, out var frame)) continue;
                var time = parser.TimeIsQpc && double.IsFinite(frame.TimeMs) ? frame.TimeMs : tracker.NowMs;
                tracker.Add(frame, time);
                if (frames++ == 0)
                {
                    DataGaps.Clear(GapKey);
                    logger.LogInformation("FPS: receiving frames from PresentMon");
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            logger.LogError(e, "FPS: reading PresentMon output failed");
        }
        finally
        {
            if (ct.IsCancellationRequested || !p.HasExited) Stop(p);
            _process = null;
        }

        int? code = null;
        try
        {
            if (!p.HasExited) await p.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromSeconds(5)).Token).ConfigureAwait(false);
            code = p.HasExited ? p.ExitCode : null;
        }
        catch (Exception) { }
        if (parser.BadLines > 0) logger.LogDebug("FPS: {Bad} unparsable PresentMon lines", parser.BadLines);
        return (frames, code, string.Join(" | ", stderr));
    }

    private void Stop(Process p)
    {
        try { if (!p.HasExited) p.Kill(entireProcessTree: true); }
        catch (Exception e) { logger.LogDebug(e, "FPS: killing PresentMon failed"); }

        // Killing PresentMon leaves its ETW session running; ask PresentMon to stop it, as PresentMon does itself on Ctrl+C.
        try
        {
            var psi = new ProcessStartInfo(p.StartInfo.FileName) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            psi.ArgumentList.Add("--terminate_existing_session");
            psi.ArgumentList.Add("--session_name");
            psi.ArgumentList.Add(_options.SessionName);
            using var t = Process.Start(psi);
            if (t is not null && !t.WaitForExit(3000)) t.Kill();
        }
        catch (Exception e) { logger.LogDebug(e, "FPS: stopping the ETW session failed"); }
    }

    private async Task LogGameChangesAsync(CancellationToken ct)
    {
        string? last = null;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                // Why each process that presents frames was or was not taken for a game: the first thing to look at
                // when a game shows no FPS and no session ("ignored: windowed, not in a game folder").
                foreach (var d in tracker.TakeGameDecisions())
                    logger.LogInformation("FPS: {Process} (pid {Pid}) {Verdict}: {Reason}; {Path}",
                        d.ProcessName, d.ProcessId, d.IsGame ? "is a game" : "ignored", d.Reason, d.Path ?? "exe path not readable");
                var p = tracker.Snapshot().FirstOrDefault(s => s.IsPrimary);
                var key = p is null ? null : $"{p.ProcessName}:{p.ProcessId}";
                if (key == last) continue;
                last = key;
                if (p is null) logger.LogInformation("FPS: no game presenting frames");
                else logger.LogInformation("FPS: tracking {Process} (pid {Pid}, {Runtime}, {Mode}), {Fps:0} FPS",
                    p.ProcessName, p.ProcessId, p.Runtime ?? "?", p.PresentMode ?? "?", p.Stats.Fps);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { logger.LogDebug(e, "FPS: game change logging stopped"); }
    }

    internal static string Describe(int? exitCode, string stderr)
    {
        if (stderr.Contains("elevat", StringComparison.OrdinalIgnoreCase) || stderr.Contains("access", StringComparison.OrdinalIgnoreCase)
            || stderr.Contains("Performance Log Users", StringComparison.OrdinalIgnoreCase))
            return "needs administrator rights or the Performance Log Users group: " + Trim(stderr);
        if (stderr.Length > 0) return Trim(stderr);
        return exitCode is { } c ? $"exit code {c}" : "unknown reason";
    }

    private static string Trim(string s) => s.Length <= 300 ? s : s[..300] + "...";

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
        var p = _process;
        if (p is not null) Stop(p);
    }
}
