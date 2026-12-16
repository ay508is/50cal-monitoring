using System.Globalization;
using FiftyCal.BlackBox.Events;

namespace FiftyCal.BlackBox.Analysis;

/// <summary>
/// Rule-based correlation of Windows events, crash dumps and the last metrics into
/// (1) recorded facts and (2) ranked hypotheses. Confidence values are heuristic (GUESS),
/// meant to order the hypotheses, not as real probabilities.
/// </summary>
public static class CrashCorrelator
{
    /// <summary>Version of the report format written to report.json (see <see cref="Reporting.IncidentDocument"/>).</summary>
    public const string SchemaVersion = Reporting.IncidentDocument.Version;

    // GUESS: well-known user-mode GPU driver modules (NVIDIA, AMD, Intel).
    private static readonly string[] GpuDriverModules =
    {
        "nvwgf2um", "nvd3dum", "nvoglv", "nvlddmkm", "nvcuda", "nvapi", "nvgpucomp",
        "atidxx", "amdxx", "atiumd", "amdvlk", "atio6axx", "amdihk", "amdenc",
        "igd10", "igd12", "igdumd", "igxelpicd", "igc64", "ig9icd", "igdusc", "intelocl",
    };

    private static readonly string[] GraphicsRuntimeModules = { "d3d11", "d3d12", "d3d12core", "dxgi", "vulkan-1", "opengl32", "d3d9" };

    // GUESS: overlays and hooks that get injected into games and sometimes crash them.
    private static readonly string[] OverlayModules =
    {
        "rtsshooks", "gameoverlayrenderer", "discordhook", "nvspcap", "overlay", "obs-vulkan", "graphics-hook", "epicgamesoverlay", "msiafterburner",
    };

    public static IncidentReport Analyze(IncidentContext ctx, string machine, string osVersion, DateTimeOffset now)
    {
        using var _ = InvariantCulture.Scope();
        var facts = new List<string>();
        var hyp = new HypothesisSet();

        var ev = ctx.Events;
        var bugChecks = ev.Where(e => e.Kind == EventKind.BugCheck).ToList();
        var kp41 = ev.Where(e => e.Kind == EventKind.KernelPowerUnexpected).ToList();
        var unexpected6008 = ev.Where(e => e.Kind == EventKind.UnexpectedShutdown).ToList();
        var planned = ev.Where(e => e.Kind == EventKind.PlannedShutdown).ToList();
        var wheaFatal = ev.Where(e => e.Kind == EventKind.WheaFatal).ToList();
        var wheaCorrected = ev.Where(e => e.Kind == EventKind.WheaCorrected).ToList();
        var tdr = ev.Where(e => e.Kind is EventKind.GpuTdr or EventKind.GpuDriverError).ToList();
        var liveKernel = ev.Where(e => e.Kind == EventKind.WerReport && (e.Get("EventName") ?? "").Contains("LiveKernelEvent", StringComparison.OrdinalIgnoreCase)).ToList();
        var appCrashes = ev.Where(e => e.Kind is EventKind.AppCrash or EventKind.ManagedCrash).ToList();
        var appHangs = ev.Where(e => e.Kind == EventKind.AppHang).ToList();
        var storage = ev.Where(e => e.Kind == EventKind.StorageError).ToList();
        var lowMem = ev.Where(e => e.Kind == EventKind.LowMemory).ToList();
        var flagged = ctx.Metrics.Flagged.ToList();
        var thermal = flagged.Where(s => s.SensorType == "Temperature").ToList();
        var games = ctx.GameCrashes ?? Array.Empty<GameCrash>();
        var gameGpu = games.Where(g => g.IsGpuCrash).ToList();

        // ---- Facts ----
        facts.Add(ctx.Trigger switch
        {
            IncidentTrigger.PreviousSessionEndedUnexpectedly => $"The previous monitoring session did not end cleanly; last metrics recorded at {Fmt(ctx.IncidentTime)}.",
            IncidentTrigger.LiveEvent => $"Report triggered by a live event at {Fmt(ctx.IncidentTime)}: {ctx.Reason}.",
            _ => $"Manual snapshot at {Fmt(ctx.IncidentTime)}: {ctx.Reason}.",
        });
        if (ctx.SystemRebooted is { } rebooted)
            facts.Add(rebooted
                ? $"Windows restarted after the incident (boot time {Fmt(ctx.BootTime)})."
                : "Windows did NOT restart: only the monitoring process stopped.");

        uint? stopCode = null;
        foreach (var b in bugChecks)
        {
            var code = ParseBugCheckCode(b);
            stopCode ??= code;
            var desc = code is { } c ? $"{BugCheckCatalog.Format(c)} {BugCheckCatalog.Describe(c).Name}" : "unknown code";
            facts.Add($"BSOD recorded (BugCheck 1001) at {Fmt(b.Time)}: {desc}.{DumpSuffix(b)}");
        }
        foreach (var k in kp41)
        {
            var code = ParseUInt(k.Get("BugcheckCode"));
            if (code is > 0) stopCode ??= (uint)code;
            var power = ParseUInt(k.Get("PowerButtonTimestamp"));
            facts.Add($"Kernel-Power 41 at {Fmt(k.Time)}: system rebooted without clean shutdown; BugcheckCode={(code is > 0 ? BugCheckCatalog.Format((uint)code) : "0")}" +
                      (power is > 0 ? ", power button was held (PowerButtonTimestamp set)" : "") +
                      (ParseUInt(k.Get("SleepInProgress")) is > 0 ? ", during sleep/hibernate transition" : "") + ".");
        }
        foreach (var e in unexpected6008) facts.Add($"EventLog 6008 at {Fmt(e.Time)}: previous system shutdown was unexpected.");
        if (wheaFatal.Count > 0) facts.Add($"{wheaFatal.Count} fatal WHEA hardware error(s): {string.Join("; ", wheaFatal.Take(3).Select(Short))}.");
        if (wheaCorrected.Count > 0) facts.Add($"{wheaCorrected.Count} corrected WHEA hardware error(s) in the window: {string.Join("; ", wheaCorrected.Take(3).Select(Short))}.");
        if (tdr.Count > 0) facts.Add($"{tdr.Count} GPU driver timeout/error event(s) (Display 4101 / GPU driver): {string.Join("; ", tdr.Take(3).Select(Short))}.");
        foreach (var l in liveKernel) facts.Add($"Live kernel event {l.Get("P1") ?? "?"} at {Fmt(l.Time)} (WER).");
        foreach (var a in appCrashes.Take(5)) facts.Add(DescribeAppCrash(a));
        var gamePower = games.ToDictionary(g => g, g => PowerSourceAt(g.Time, ev, ctx.Metrics));
        foreach (var g in games.Take(3)) facts.AddRange(GameCrashFacts(g, gamePower[g]));
        foreach (var h in appHangs.Take(3)) facts.Add($"Application hang at {Fmt(h.Time)}: {EventText.Describe(h)}.");
        if (storage.Count > 0) facts.Add($"{storage.Count} storage error event(s): {string.Join("; ", storage.Take(3).Select(Short))}.");
        if (lowMem.Count > 0) facts.Add($"Windows reported low virtual memory (Resource-Exhaustion 2004) at {Fmt(lowMem[0].Time)}.");
        foreach (var d in ctx.Dumps) facts.Add($"Crash dump: {d.Path} ({d.Kind}, {d.Created.ToLocalTime():yyyy-MM-dd HH:mm:ss}, {d.SizeBytes / 1024} KB).");
        // Kernel dumps read by the monitor itself. A minidump/MEMORY.DMP means a BSOD; a LiveKernelReport is a recovered kernel event (no BSOD).
        var bsodDumps = ctx.Dumps.Where(d => d.Analysis is { BugCheckCode: > 0 } && d.Kind is DumpKind.KernelMinidump or DumpKind.KernelFullDump).ToList();
        var liveDumps = ctx.Dumps.Where(d => d.Analysis is { BugCheckCode: > 0 } && d.Kind == DumpKind.LiveKernelReport).ToList();
        foreach (var d in bsodDumps.Concat(liveDumps)) facts.AddRange(DumpFacts(d));
        foreach (var f in GroupFlags(flagged)) facts.Add($"Sensor: {f}.");
        foreach (var u in ctx.Metrics.Sensors.Where(s => s.Unreliable is not null))
            facts.Add($"Unreliable reading (ignored in analysis): {u.Label}: {u.Unreliable}.");
        if (ctx.Metrics.SampleCount == 0) facts.Add("No metrics were recorded before the incident.");
        foreach (var d in bsodDumps) stopCode ??= d.Analysis!.BugCheckCode;
        var gaps = ctx.DataGaps ?? Array.Empty<string>();


        // ---- Incident type ----
        var powerButton = kp41.Any(k => ParseUInt(k.Get("PowerButtonTimestamp")) is > 0);
        var type = ctx.Trigger == IncidentTrigger.Manual && ctx.TriggerEvent is null ? IncidentType.ManualSnapshot
            : stopCode is not null || bugChecks.Count > 0 ? IncidentType.Bsod
            : powerButton ? IncidentType.FreezeThenPowerButton
            : kp41.Count > 0 || unexpected6008.Count > 0 ? IncidentType.PowerLossOrHardReset
            : wheaFatal.Count > 0 ? IncidentType.HardwareError
            : ctx.TriggerEvent?.Kind is EventKind.GpuTdr or EventKind.GpuDriverError || (tdr.Count > 0 && appCrashes.Count == 0) ? IncidentType.GpuDriverTimeout
            : gameGpu.Count > 0 ? IncidentType.GpuDriverTimeout
            : ctx.TriggerEvent?.Kind == EventKind.AppHang ? IncidentType.AppHang
            : appCrashes.Count > 0 || games.Count > 0 ? IncidentType.AppCrash
            : appHangs.Count > 0 ? IncidentType.AppHang
            : ctx.Trigger == IncidentTrigger.PreviousSessionEndedUnexpectedly && planned.Count > 0 ? IncidentType.PlannedShutdown
            : ctx.Trigger == IncidentTrigger.PreviousSessionEndedUnexpectedly && ctx.SystemRebooted == false ? IncidentType.MonitorStoppedOnly
            : IncidentType.Unknown;

        // ---- Hypotheses ----
        if (stopCode is { } sc)
        {
            var info = BugCheckCatalog.Describe(sc);
            var conf = info.Category == CauseCategory.Unknown ? 0.3 : 0.6;
            var evidence = new List<string> { $"Stop code {BugCheckCatalog.Format(sc)} {info.Name}" };
            if (info.Category == CauseCategory.Gpu && (tdr.Count > 0 || liveKernel.Count > 0)) { conf += 0.15; evidence.Add("GPU timeouts were logged before the BSOD"); }
            if (info.Category == CauseCategory.CpuOrPlatform && wheaFatal.Count > 0) { conf += 0.15; evidence.Add("WHEA fatal error logged"); }
            var steps = new List<string> { info.Hint };
            var namedDriver = bsodDumps.Any(d => d.Analysis!.FaultingModule is { IsWindowsComponent: false } || d.Analysis.StackDrivers.Count > 0);
            if (ctx.Dumps.Any(d => d.Kind is DumpKind.KernelMinidump or DumpKind.KernelFullDump) && !namedDriver)
                steps.Add("Open the minidump in WinDbg and run `!analyze -v` to get the exact faulting driver (MODULE_NAME / IMAGE_NAME).");
            hyp.Add(new Hypothesis($"bsod-{info.Category}".ToLowerInvariant(), $"BSOD {info.Name}: {CategoryText(info.Category)}", info.Category, conf, evidence, steps));
        }

        AddDumpDriverHypotheses(bsodDumps, liveDumps, hyp);

        if (type is IncidentType.PowerLossOrHardReset or IncidentType.FreezeThenPowerButton)
        {
            if (powerButton)
            {
                hyp.Add(new("freeze", "System froze (no BSOD) and was switched off with the power button", CauseCategory.CpuOrPlatform, 0.55,
                    new[] { "Kernel-Power 41 with PowerButtonTimestamp set and BugcheckCode 0" },
                    new[] { "Hard freezes are usually unstable CPU/RAM overclock or undervolt (incl. XMP/EXPO), GPU driver, or overheating. Revert to stock settings and test.", "Check that the latest chipset driver and BIOS are installed." }));
            }
            else
            {
                var lastGpuLoad = LastOf(ctx.Metrics, "Load", "GPU Core");
                var heavy = lastGpuLoad is >= 85 || LastOf(ctx.Metrics, "Load", "CPU Total") is >= 85;
                if (thermal.Count > 0)
                    hyp.Add(new("thermal-shutdown", "Thermal shutdown: a component overheated and the board cut power", CauseCategory.Thermal, 0.55,
                        GroupFlags(thermal),
                        new[] { "Clean dust, check fans and pump, reapply thermal paste, improve case airflow.", "Compare temperatures in the last seconds with the component's maximum (TjMax)." }));
                if (heavy)
                    hyp.Add(new("psu-overload", "Power supply shut down under heavy load (overcurrent/overpower protection or failing PSU)", CauseCategory.Power, 0.45,
                        new[] { "Sudden power-off without BSOD", $"Heavy load right before it (GPU load {Fmt(lastGpuLoad)}%, CPU load {Fmt(LastOf(ctx.Metrics, "Load", "CPU Total"))}%)" },
                        new[] { "Check PSU wattage vs. GPU+CPU peak power (modern GPUs have short power spikes far above average).", "Use separate PCIe power cables, not daisy-chained; check the 12VHPWR/12V-2x6 connector is fully seated.", "Try power limit -10..20% on the GPU; if crashes stop, the PSU is the likely cause." }));
                if (thermal.Count == 0 && gaps.Any(g => g.StartsWith("CPU temperature", StringComparison.Ordinal)))
                    hyp.Add(new("thermal-unknown", "CPU overheating cannot be ruled out: CPU temperature was not recorded", CauseCategory.Thermal, 0.25,
                        new[] { "Sudden power-off without BSOD", "No CPU temperature readings" },
                        new[] { $"Install the PawnIO driver ({FiftyCal.Core.Diagnostics.SystemCapabilities.PawnIoUrl}) and run the monitor as administrator, so the next incident has CPU temperatures." }));
                hyp.Add(new("power-loss", "Sudden power loss or hard reset without BSOD", CauseCategory.Power, heavy || thermal.Count > 0 ? 0.3 : 0.4,
                    new[] { "Kernel-Power 41 with BugcheckCode 0 and no BugCheck event" },
                    new[] { "Rule out the outlet, power strip, UPS and power cable.", "Unstable CPU/RAM overclock can also reset the system instantly; test at stock settings.", "If it happens when idle or in sleep, check BIOS power settings and the PSU." }));
            }
        }

        if (wheaFatal.Count > 0)
            hyp.Add(new("whea-fatal", "Hardware error reported by CPU/RAM/PCIe (WHEA fatal)", CauseCategory.CpuOrPlatform, 0.7,
                wheaFatal.Take(3).Select(Short).ToList(),
                new[] { "Remove CPU/RAM overclock and undervolt (incl. XMP/EXPO, Curve Optimizer, PBO).", "Check CPU temperatures and update BIOS.", "If the error source is PCIe, reseat the GPU/NVMe and check the riser cable." }));
        else if (wheaCorrected.Count >= 3)
            hyp.Add(new("whea-corrected", "Hardware is on the edge of stability (repeated corrected WHEA errors)", CauseCategory.CpuOrPlatform, 0.35,
                new[] { $"{wheaCorrected.Count} corrected WHEA errors" },
                new[] { "Often caused by too aggressive undervolt or memory timings; relax them." }));

        if (tdr.Count > 0 || liveKernel.Count > 0 || (type == IncidentType.GpuDriverTimeout && gameGpu.Count == 0))
        {
            var conf = 0.5;
            var evidence = tdr.Take(3).Select(Short).Concat(liveKernel.Take(2).Select(Short)).ToList();
            var gpuHot = thermal.Where(t => MetricsSummarizer.IsGpu(t.HardwareType)).ToList();
            if (gpuHot.Count > 0) { conf += 0.15; evidence.AddRange(GroupFlags(gpuHot)); }
            hyp.Add(new("gpu-timeout", "GPU stopped responding (driver timeout, TDR)", CauseCategory.Gpu, conf, evidence,
                new[] { "Remove GPU overclock/undervolt and test at stock.", "Clean-install the GPU driver (DDU), or try the previous driver version.", "Check GPU temperatures and power connector; a failing PSU can also cause TDRs." }));
        }

        AddAppCrashHypotheses(appCrashes, hyp);
        AddGameCrashHypotheses(games, gamePower, tdr.Count + liveKernel.Count, thermal.Where(t => MetricsSummarizer.IsGpu(t.HardwareType)).ToList(), hyp);

        // When only the monitor stopped (or a planned shutdown), sensor flags are observations, not causes of anything.
        // The same for a single app crash/hang with no hardware-level evidence: one process dying is a software event;
        // temperatures and loads are reported as facts, not offered as its cause.
        var hardwareEvidence = bugChecks.Count > 0 || kp41.Count > 0 || unexpected6008.Count > 0 || wheaFatal.Count > 0
            || wheaCorrected.Count >= 3 || tdr.Count > 0 || liveKernel.Count > 0 || storage.Count > 0 || lowMem.Count > 0 || gameGpu.Count > 0;
        var nothingFailed = type is IncidentType.MonitorStoppedOnly or IncidentType.PlannedShutdown
            || (type is IncidentType.AppCrash or IncidentType.AppHang && !hardwareEvidence);
        if (nothingFailed) { thermal = new(); flagged = new(); }

        var memFlag = flagged.Where(f => f.Flag!.StartsWith("RAM", StringComparison.Ordinal)).ToList();
        if (lowMem.Count > 0 || memFlag.Count > 0)
            hyp.Add(new("out-of-memory", "System ran out of RAM / page file", CauseCategory.Memory, lowMem.Count > 0 ? 0.6 : 0.4,
                lowMem.Select(Short).Concat(memFlag.Select(Ev)).ToList(),
                new[] { "Close background apps, enable a system-managed page file on an SSD, or add RAM." }));
        var vram = flagged.Where(f => f.Flag!.StartsWith("VRAM", StringComparison.Ordinal)).ToList();
        if (vram.Count > 0)
            hyp.Add(new("vram-full", "Video memory was full", CauseCategory.Gpu, 0.3, vram.Select(Ev).ToList(),
                new[] { "Lower texture quality/resolution or disable VRAM-heavy features." }));

        if (storage.Count > 0)
            hyp.Add(new("storage", "Disk or disk controller errors", CauseCategory.Storage, type == IncidentType.Bsod ? 0.45 : 0.35,
                storage.Take(3).Select(Short).ToList(),
                new[] { "Check SMART (CrystalDiskInfo), update SSD firmware and storage driver, reseat cables." }));

        if (thermal.Count > 0 && type is not (IncidentType.PowerLossOrHardReset or IncidentType.FreezeThenPowerButton))
            hyp.Add(new("overheating", "Overheating may have contributed", CauseCategory.Thermal, 0.3, GroupFlags(thermal),
                new[] { "Improve cooling and check fans; temperatures near the limit make hardware unstable." }));

        var rails = flagged.Where(f => f.SensorType == "Voltage").ToList();
        if (rails.Count > 0)
            hyp.Add(new("psu-rails", "PSU voltage out of spec (weak signal: motherboard sensors are often inaccurate)", CauseCategory.Power, 0.2,
                rails.Select(Ev).ToList(), new[] { "Confirm with a multimeter or in BIOS before replacing the PSU." }));

        if (type == IncidentType.MonitorStoppedOnly)
            hyp.Add(new("monitor-only", "The monitor process was terminated (killed, crashed or updated); no signs of a system failure", CauseCategory.Software, 0.7,
                new[] { "Windows did not restart", "No crash, hang, BSOD or hardware error events in the window" },
                new[] { "Nothing to fix on the PC. If you did not stop the monitor yourself, check the monitor's own log." }));
        if (type == IncidentType.PlannedShutdown)
            hyp.Add(new("planned", "Normal shutdown/restart (e.g. Windows Update) that did not stop the monitor cleanly", CauseCategory.Software, 0.6,
                planned.Take(2).Select(Short).ToList(), Array.Empty<string>()));

        var ranked = hyp.Ranked();
        var summary = BuildSummary(type, ctx, ranked);
        var notes = new List<string>
        {
            "Facts are what Windows and the sensors recorded. Hypotheses are heuristic guesses ranked by a rule-based score (0..1), not measured probabilities.",
            "Times in the timeline and tables are seconds relative to T0; facts quote local time with UTC offset. BugCheck/Kernel-Power events are written by Windows after the reboot, so they come after T0.",
            "Metrics come from the black box journal, flushed to disk every few seconds, so the last 1-2 seconds before a power loss may be missing.",
        };

        if (gaps.Count > 0)
            notes.Add("Some sensors gave no data (see 'Data gaps'). Missing data is unknown, not normal: do not rule out causes that depend on it, e.g. CPU overheating when CPU temperature is missing.");

        return new IncidentReport(SchemaVersion, now, machine, osVersion, ctx.Trigger, ctx.Reason, type, ctx.IncidentTime,
            summary, facts.Distinct().ToList(), ranked, ctx.Events, ctx.Dumps, ctx.Metrics, gaps, notes, ctx.SystemRebooted, ctx.BootTime, games);
    }

    /// <summary>Facts read from one kernel dump: stop code, parameters, and which driver the faulting address belongs to.</summary>
    private static IEnumerable<string> DumpFacts(CrashDump d)
    {
        var a = d.Analysis!;
        var file = d.Path[(d.Path.LastIndexOfAny(['\\', '/']) + 1)..];
        var what = d.Kind == DumpKind.LiveKernelReport ? "Live kernel report (Windows recovered, no BSOD)" : "Crash dump";
        var when = a.CrashTime is { } t ? $", crash time {Fmt(t)}" : "";
        yield return $"{what} {file} (read by the monitor): stop code {a.BugCheckCodeText} {a.BugCheckName}, parameters " +
                     $"{string.Join(", ", a.Parameters.Select(p => $"0x{p:X}"))}{when}, Windows build {a.OsBuild}, {a.DumpType} dump, {a.LoadedModules} drivers loaded.";
        if (a.FaultingModule is { } f)
            yield return $"In {file}, {f.Source} 0x{f.Address:X} lies inside {f.Module}+0x{f.Offset:X}" +
                         (f.IsWindowsComponent ? " (a Windows component; the driver that called it is not named by this address)." : $"{DriverLabel(f)}.");
        if (a.StackDrivers.Count > 0)
            yield return $"Non-Windows drivers on the crashing thread's stack in {file} (raw scan, most frequent first): " +
                         string.Join("; ", a.StackDrivers.Select(s => s.Module + DriverLabel(s))) + ".";
        foreach (var l in a.Limitations) yield return $"{file}: {l}";
    }

    private static string DriverLabel(DumpCulprit c)
    {
        var parts = new List<string>();
        if (c.Description is not null) parts.Add(c.Description);
        if (c.InstalledCompany is not null) parts.Add(c.InstalledCompany);
        if (c.InstalledVersion is not null) parts.Add($"installed version {c.InstalledVersion}");
        return parts.Count == 0 ? "" : $" ({string.Join(", ", parts)})";
    }

    private static void AddDumpDriverHypotheses(List<CrashDump> bsodDumps, List<CrashDump> liveDumps, HypothesisSet hyp)
    {
        foreach (var d in bsodDumps.Concat(liveDumps))
        {
            var a = d.Analysis!;
            var live = d.Kind == DumpKind.LiveKernelReport;
            var what = live ? $"Kernel event {a.BugCheckCodeText} {a.BugCheckName} (recovered, no BSOD)" : $"BSOD {a.BugCheckName}";
            var file = d.Path[(d.Path.LastIndexOfAny(['\\', '/']) + 1)..];
            if (a.FaultingModule is { IsWindowsComponent: false } f)
            {
                // The stop code itself points into this driver: the strongest signal a minidump gives without a debugger.
                hyp.Add(new($"dump-driver:{f.Module.ToLowerInvariant()}", $"{what} was caused by {f.Module}{DriverLabel(f)}", CategoryOf(f.Module), live ? 0.7 : 0.85,
                    new[] { $"{file}: {f.Source} = 0x{f.Address:X}, inside {f.Module}+0x{f.Offset:X}" },
                    DriverCatalog.Advice(f.Module).Append($"Confirm with WinDbg `!analyze -v` on {d.Path} if the advice does not help.").ToList()));
                continue;
            }
            // No address in the stop code (or it is in Windows itself): fall back to the stack. Weaker: stale values happen.
            var top = a.StackDrivers.FirstOrDefault();
            if (top is null) continue;
            var evidence = new List<string> { $"{file}: {top.Source}" };
            if (a.FaultingModule is { } nt) evidence.Add($"The stop code points into {nt.Module} (Windows), so the caller is the suspect");
            hyp.Add(new($"dump-driver:{top.Module.ToLowerInvariant()}", $"{what}: {top.Module}{DriverLabel(top)} was active on the crashing thread", CategoryOf(top.Module), live ? 0.5 : 0.6,
                evidence, DriverCatalog.Advice(top.Module).Append($"Confirm with WinDbg `!analyze -v` on {d.Path}: a raw stack scan can name a driver that was only passing through.").ToList()));
        }
    }

    /// <summary>Facts read from a game engine's own crash report (Unreal crash context, NVIDIA Aftermath dump, game log).</summary>
    private enum PowerState { Unknown, Ac, Battery }

    private sealed record PowerVerdict(PowerState State, string? Evidence);

    /// <summary>
    /// Was the laptop on the charger at <paramref name="t"/>? From the monitor's own data, not from the game: Windows
    /// Kernel-Power 105 (power source change, AcOnline) and the battery charge/discharge rate sensor.
    /// </summary>
    private static PowerVerdict PowerSourceAt(DateTimeOffset t, IReadOnlyList<SystemEvent> events, MetricsWindow metrics)
    {
        var change = events.Where(e => e.Kind == EventKind.PowerSourceChange && e.Time <= t.AddSeconds(5) && e.Get("AcOnline") is not null)
            .OrderBy(e => e.Time).LastOrDefault();
        if (change is not null)
        {
            var ac = change.Get("AcOnline")!.Equals("true", StringComparison.OrdinalIgnoreCase);
            return new(ac ? PowerState.Ac : PowerState.Battery,
                $"Windows Kernel-Power 105 at {Fmt(change.Time)}: power source changed to {(ac ? "charger (AC)" : "battery")}");
        }
        // The sensor must cover the crash: a window that ended long before says nothing about it.
        if (metrics.To is not { } to || to < t.AddMinutes(-1) || metrics.From is { } from && from > t.AddMinutes(1))
            return new(PowerState.Unknown, null);
        var rates = metrics.Sensors.Where(x => x.HardwareType.Equals("Battery", StringComparison.OrdinalIgnoreCase) && x.SensorType == "Power").ToList();
        if (rates.Count == 0) return new(PowerState.Unknown, null);
        // LibreHardwareMonitor renames the battery rate sensor by its sign: "Discharge Rate", "Charge Rate", or "Charge/Discharge Rate" at 0 W.
        if (rates.FirstOrDefault(x => x.Name.Equals("Discharge Rate", StringComparison.OrdinalIgnoreCase) && x.Max > 0.5f) is { } d)
            return new(PowerState.Battery, $"Battery sensor: discharging up to {d.Max:0.#} W around the crash");
        if (rates.All(x => x.Name.Equals("Charge Rate", StringComparison.OrdinalIgnoreCase)
                           || x.Name.Equals("Charge/Discharge Rate", StringComparison.OrdinalIgnoreCase) && x.Max <= 0.5f))
            return new(PowerState.Ac, $"Battery sensor: not discharging around the crash ({string.Join(", ", rates.Select(x => $"{x.Name} max {x.Max:0.#} W"))})");
        return new(PowerState.Unknown, null);
    }

    private static IEnumerable<string> GameCrashFacts(GameCrash g, PowerVerdict power)
    {
        var name = g.DisplayName;
        var head = $"{g.Engine} crash report of {name} at {Fmt(g.Time)}: crash type {g.CrashType}" +
                   (g.ErrorMessage is { } msg ? $", error \"{Short(msg, 200)}\"" : "") +
                   (g.SecondsSinceStart is { } sec ? $", {sec:0} s after the game started" : "") +
                   (g.EngineVersion is { } ev ? $", engine {ev}" : "") + ".";
        yield return head;
        var gpu = new[]
        {
            g.Rhi is { } rhi ? $"graphics API {rhi}" : null,
            g.GpuName is { } gn ? $"GPU {gn}" : null,
            g.GpuDriverVersion is { } dv ? $"driver {dv}" + (g.GpuDriverDate is { } dd ? $" dated {dd}" : "") : null,
            g.Aftermath == true ? "NVIDIA Aftermath GPU crash tracking on" : null,
        }.Where(x => x is not null).ToList();
        if (gpu.Count > 0) yield return $"{name} at the crash: {string.Join(", ", gpu)}.";
        if (g.OnBattery == true)
            yield return power.State switch
            {
                PowerState.Ac => $"{name}: the engine flagged IsRunningOnBattery=true, but the monitor recorded the charger as connected ({power.Evidence}). The engine flag is a false positive: Unreal reads the battery charge flag, which also says 'battery' when a full battery is not charging on AC (e.g. Lenovo Conservation mode).",
                PowerState.Battery => $"{name}: the laptop was running on battery at the crash (engine flag IsRunningOnBattery=true, confirmed: {power.Evidence}).",
                _ => $"{name}: the engine flagged IsRunningOnBattery=true (unconfirmed: Unreal reads the battery charge flag, which is also set on AC when a full battery is not charging; the monitor has no power source data for this time).",
            };
        else if (power.State == PowerState.Battery)
            yield return $"{name}: the laptop was running on battery at the crash ({power.Evidence}).";
        if (g.ThreadStuck == true) yield return $"{name}: the engine reported a stuck thread (Misc.IsStuck=true), typical when the CPU waits for a GPU that stopped responding.";
        if (g.IsOutOfMemory) yield return $"{name}: the engine reported running out of memory.";
        foreach (var d in g.GpuDumps.Take(2))
            yield return $"NVIDIA Aftermath GPU crash dump written: {d}. The GPU state in it is encrypted; NVIDIA Nsight Graphics decodes it only together with the game's own shader debug data, so it is for the game's developer.";
        if (g.CallStack.Count > 0) yield return $"{name} call stack (top): {string.Join(" <- ", g.CallStack.Take(6))}.";
        if (g.LogLines.Count > 0) yield return $"{name} log, last error lines before the crash: {string.Join(" | ", g.LogLines.TakeLast(6))}";
    }

    private static string Short(string s, int max)
    {
        var flat = string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return flat.Length <= max ? flat : flat[..(max - 1)] + "…";
    }

    private static void AddGameCrashHypotheses(IReadOnlyList<GameCrash> games, IReadOnlyDictionary<GameCrash, PowerVerdict> power, int windowsGpuEvents, List<SensorSummary> gpuHot, HypothesisSet hyp)
    {
        foreach (var g in games.Take(3))
        {
            var name = g.DisplayName;
            var evidence = new List<string> { $"{g.Engine} crash report: crash type {g.CrashType}" + (g.ErrorMessage is { } m ? $", \"{Short(m, 120)}\"" : "") };
            if (g.IsGpuCrash)
            {
                var conf = 0.6;
                if (g.GpuDumps.Count > 0) evidence.Add("NVIDIA Aftermath GPU crash dump written by the game");
                if (g.ThreadStuck == true) { conf += 0.05; evidence.Add("Engine reported a stuck thread (waiting for the GPU)"); }
                if (windowsGpuEvents > 0) { conf += 0.1; evidence.Add("Windows also logged GPU driver timeout/errors"); }
                if (gpuHot.Count > 0) { conf += 0.05; evidence.AddRange(GroupFlags(gpuHot)); }
                var steps = new List<string>
                {
                    $"Clean-install the GPU driver (NVIDIA installer: Custom > Perform a clean installation, or DDU in Safe Mode); if the crashes began after a driver update, roll back one version.{(g.GpuDriverVersion is { } v ? $" Driver at the crash: {v}{(g.GpuDriverDate is { } d ? $" ({d})" : "")}." : "")}",
                    "Remove any GPU overclock or undervolt (MSI Afterburner curves, NVIDIA App automatic tuning) and test at stock.",
                    "In the game, lower the GPU load: turn off frame generation and ray tracing, cap FPS (e.g. 60), try DX11 or Vulkan if offered.",
                    "Close overlays and other programs that render on the GPU (Discord/Steam/NVIDIA overlays, RTSS, Wallpaper Engine) and test again.",
                    $"Check {g.Game ?? name}'s known issues for this driver and engine version, and send the crash report with the .nv-gpudmp file to its developer: only they can decode it.",
                };
                if (power[g].State == PowerState.Battery || g.GpuName?.Contains("Laptop", StringComparison.OrdinalIgnoreCase) == true)
                    steps.Add("On a laptop, set the GPU mode to discrete only (dGPU / MUX switch) in the vendor's control app, so the display does not switch between GPUs during the game.");
                hyp.Add(new($"game-gpu-crash:{g.Key}", $"{name}: the GPU stopped executing the game's work (GPU crash / device removed), reported by the game engine",
                    CauseCategory.Gpu, conf, evidence, steps));
            }
            else if (g.IsOutOfMemory)
            {
                hyp.Add(new($"game-oom:{g.Key}", $"{name} ran out of memory", CauseCategory.Memory, 0.6, evidence.Append("Engine crash context: out of memory").ToList(),
                    new[] { "Enable a system-managed page file on an SSD, close background apps, lower texture quality." }));
            }
            else
            {
                if (g.CallStack.Count > 0) evidence.Add($"Call stack top: {g.CallStack[0]}");
                hyp.Add(new($"game-crash:{g.Key}", $"{name} crashed in its own code ({g.CrashType}); the engine caught it, so Windows logged no application error",
                    CauseCategory.Software, 0.55, evidence,
                    new[] { "Verify the game files (Steam: Properties > Installed files > Verify), update the game, remove mods.", "Send the crash report to the developer; search for the error text together with the game name." }));
            }

            // The engine's battery flag alone is not trusted (false positives on AC with a full battery): it needs the monitor's
            // own power data, and without it the hypothesis stays low.
            var p = power[g];
            var onBattery = p.State == PowerState.Battery || (p.State == PowerState.Unknown && g.OnBattery == true);
            if (onBattery)
                hyp.Add(new("on-battery", p.State == PowerState.Battery
                        ? "The laptop was on battery when the game crashed: on battery CPU and GPU power is cut hard and power states switch often, which makes GPU hangs more likely"
                        : "The laptop may have been on battery when the game crashed (only the engine's flag says so, which is often wrong on AC)",
                    CauseCategory.Power, p.State == PowerState.Battery ? (g.IsGpuCrash ? 0.5 : 0.3) : 0.15,
                    p.State == PowerState.Battery ? new[] { p.Evidence! } : new[] { $"{name}: engine crash context IsRunningOnBattery=true, not confirmed by Windows or the battery sensor" },
                    new[]
                    {
                        "Check the real power source at the crash time: `powercfg /batteryreport` (Recent usage: Source AC or Battery).",
                        "Play with the charger connected and Windows power mode set to Best performance; if the crashes stop, power-limited battery mode is the trigger.",
                        "NVIDIA Control Panel > Manage 3D settings > Power management mode = Prefer maximum performance (for this game).",
                        "Update the laptop BIOS and the vendor's control app: they manage GPU switching and power limits.",
                    }));
        }
    }

    private static CauseCategory CategoryOf(string module) => DriverCatalog.KindOf(module) switch
    {
        DriverKind.Gpu => CauseCategory.Gpu,
        DriverKind.Storage => CauseCategory.Storage,
        DriverKind.Windows => CauseCategory.Software,
        _ => CauseCategory.Driver,
    };

    private static void AddAppCrashHypotheses(List<SystemEvent> crashes, HypothesisSet hyp)
    {
        var native = crashes.Where(c => c.Kind == EventKind.AppCrash).Take(3).ToList();
        var managed = crashes.Where(c => c.Kind == EventKind.ManagedCrash).ToList();

        foreach (var a in native)
        {
            // The .NET Runtime 1025/1026 event for the same process carries the real reason (message + stack).
            var app = a.Get("AppName") ?? "application";
            var related = managed.FirstOrDefault(m =>
                Math.Abs((m.Time - a.Time).TotalSeconds) <= 30 &&
                string.Equals(EventText.ParseManaged(m).GetValueOrDefault("Application"), app, StringComparison.OrdinalIgnoreCase));
            if (related is not null) managed.Remove(related);
            AddAppCrashHypothesis(app, a, related, hyp);
        }
        foreach (var m in managed.Take(3))
            AddAppCrashHypothesis(EventText.ParseManaged(m).GetValueOrDefault("Application") ?? ".NET application", null, m, hyp);
    }

    private static void AddAppCrashHypothesis(string app, SystemEvent? native, SystemEvent? managed, HypothesisSet hyp)
    {
        var rawModule = native?.Get("ModuleName") ?? "";
        var module = rawModule.Equals("unknown", StringComparison.OrdinalIgnoreCase) ? "" : rawModule.ToLowerInvariant();
        var modNoExt = Path.GetFileNameWithoutExtension(module);
        var code = ExceptionCodes.Parse(native?.Get("ExceptionCode"));
        var m = managed is null ? new Dictionary<string, string>() : EventText.ParseManaged(managed);

        var evidence = new List<string>();
        if (native is not null) evidence.Add($"Application Error 1000: {EventText.Describe(native)}");
        if (managed is not null) evidence.Add($".NET Runtime {managed.EventId}: {EventText.Describe(managed)}");
        var key = app.ToLowerInvariant();

        var failFast = code == ExceptionCodes.FailFast || (managed is not null && EventText.IsFailFast(managed));
        var unhandledClr = code == 0xE0434352 || (managed?.EventId == 1026 && !failFast);

        if (module.Length > 0 && GpuDriverModules.Any(x => modNoExt.StartsWith(x, StringComparison.Ordinal)))
            hyp.Add(new($"app-gpu-driver:{key}", $"{app} crashed inside the GPU driver ({rawModule})", CauseCategory.Gpu, 0.6, evidence,
                new[] { "Clean-install the GPU driver (DDU) or try another version.", "Remove GPU overclock/undervolt.", "Disable overlays (Steam, Discord, RTSS) to rule them out." }));
        else if (module.Length > 0 && OverlayModules.Any(x => modNoExt.Contains(x, StringComparison.Ordinal)))
            hyp.Add(new($"app-overlay:{key}", $"{app} crashed in an injected overlay/hook ({rawModule})", CauseCategory.Software, 0.6, evidence,
                new[] { "Disable that overlay or update it." }));
        else if (failFast)
            hyp.Add(new($"app-failfast:{key}", $"The .NET app {app} terminated itself via FailFast (a deliberate exit by the program, not a hardware fault)", CauseCategory.Software, 0.8, evidence,
                new[]
                {
                    m.TryGetValue("Message", out var msg) && msg.Length > 0 ? $"FailFast message: \"{EventText.Flatten(msg, 200)}\". Look it up in {app}'s own log or documentation." : $"See {app}'s own log for why it gave up.",
                    $"If it keeps happening, update or reinstall {app}.",
                }));
        else if (unhandledClr)
            hyp.Add(new($"app-dotnet:{key}", $"{app} crashed with an unhandled .NET exception (a bug or bad data in the program)", CauseCategory.Software, 0.75, evidence,
                new[]
                {
                    m.TryGetValue("Exception Info", out var ex) ? $"Exception: {EventText.Flatten(ex, 200)}. Search for it together with the app name, or send it to the developer." : $"The exception type and stack are in the .NET Runtime 1026 event; send them to {app}'s developer.",
                    $"Update {app}; check its own log and configuration files.",
                }));
        else if (code == 0xC0000409)
            hyp.Add(new($"app-abort:{key}", $"{app} terminated itself after a failed internal check (code c0000409)", CauseCategory.Software, 0.7, evidence,
                new[] { $"Usually a bug in {app}, a mod, or an injected DLL: update it, remove mods and overlays." }));
        else if (module.Length > 0 && GraphicsRuntimeModules.Contains(modNoExt))
            hyp.Add(new($"app-graphics:{key}", $"{app} crashed in the graphics runtime ({rawModule})", CauseCategory.Gpu, 0.5, evidence,
                new[] { "Update the GPU driver and the game; try switching DX12/DX11/Vulkan in the game settings." }));
        else if (code == 0xC000001D)
            hyp.Add(new($"app-cpu:{key}", $"{app} hit an illegal CPU instruction: often CPU instability", CauseCategory.CpuOrPlatform, 0.5, evidence,
                new[] { "Test with CPU at stock settings; check for known CPU stability issues and BIOS updates." }));
        else if (code == 0xC0000006)
            hyp.Add(new($"app-disk:{key}", $"{app} could not read its files from disk", CauseCategory.Storage, 0.5, evidence,
                new[] { "Verify game files and check the drive's health." }));
        else if (modNoExt is "ntdll" or "kernelbase" or "ucrtbase" or "msvcp140" or "vcruntime140" or "kernel32")
            hyp.Add(new($"app-runtime:{key}", $"{app} crashed in a Windows system library ({rawModule}): most likely a bug or corrupted data in the program itself", CauseCategory.Software, 0.6, evidence,
                new[] { "Verify game files, update the game and Visual C++ runtimes, remove mods.", "If many different programs crash like this, test RAM." }));
        else if (module.Length > 0 && module.Equals(app, StringComparison.OrdinalIgnoreCase))
            hyp.Add(new($"app-self:{key}", $"Bug in {app} itself", CauseCategory.Software, 0.65, evidence,
                new[] { "Update the game, verify files, remove mods; search for the exception code together with the game name." }));
        else if (module.Length > 0)
            hyp.Add(new($"app-module:{key}", $"{app} crashed in {rawModule}", CauseCategory.Software, 0.5, evidence,
                new[] { $"Find which program or driver {rawModule} belongs to, then update or remove it." }));
        else
            hyp.Add(new($"app-unknown:{key}", $"{app} crashed; Windows did not record the faulting module", CauseCategory.Software, 0.5, evidence,
                new[] { $"Check {app}'s own log.", $"To capture a crash dump next time, enable WER LocalDumps for {app}." }));
    }

    private static string BuildSummary(IncidentType type, IncidentContext ctx, IReadOnlyList<Hypothesis> ranked)
    {
        var what = type switch
        {
            IncidentType.Bsod => "Blue screen (BSOD)",
            IncidentType.PowerLossOrHardReset => "Sudden power-off / hard reset without BSOD",
            IncidentType.FreezeThenPowerButton => "System freeze, then forced power-off",
            IncidentType.HardwareError => "Fatal hardware error",
            IncidentType.GpuDriverTimeout => "GPU driver timeout",
            IncidentType.AppCrash => "Application crash",
            IncidentType.AppHang => "Application hang",
            IncidentType.MonitorStoppedOnly => "Monitor stopped unexpectedly (no system crash)",
            IncidentType.PlannedShutdown => "Planned shutdown/restart",
            IncidentType.ManualSnapshot => "Manual snapshot",
            _ => "Unexpected end with no clear system evidence",
        };
        var top = ranked.FirstOrDefault();
        return top is null
            ? $"{what} at {Fmt(ctx.IncidentTime)}. No specific cause found."
            : $"{what} at {Fmt(ctx.IncidentTime)}. Most likely (guess, score {top.Confidence:0.00}): {top.Title}.";
    }

    private static string CategoryText(CauseCategory c) => c switch
    {
        CauseCategory.Gpu => "GPU or GPU driver",
        CauseCategory.Driver => "a faulty driver",
        CauseCategory.Memory => "RAM or memory corruption",
        CauseCategory.Storage => "disk, disk driver or controller",
        CauseCategory.CpuOrPlatform => "CPU/platform hardware or unstable overclock",
        CauseCategory.Power => "power delivery",
        CauseCategory.Thermal => "overheating",
        CauseCategory.Software => "system software",
        _ => "unknown cause, needs dump analysis",
    };

    /// <summary>BugCheck 1001 data: param1 like "0x00000116 (0xffff..., ...)"; some builds name it BugcheckCode.</summary>
    internal static uint? ParseBugCheckCode(SystemEvent e)
    {
        var raw = e.Get("BugcheckCode") ?? e.Get("param1") ?? e.Message;
        if (string.IsNullOrEmpty(raw)) return null;
        var idx = raw.IndexOf("0x", StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return ParseUInt(raw) is { } d ? (uint)d : null;
        var hex = new string(raw.Skip(idx + 2).TakeWhile(Uri.IsHexDigit).ToArray());
        return ulong.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v) ? (uint)v : null;
    }

    internal static ulong? ParseUInt(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return ulong.TryParse(s.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var h) ? h : null;
        return ulong.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var d) ? d : null;
    }

    private static float? LastOf(MetricsWindow m, string sensorType, string name) =>
        m.Sensors.Where(s => s.SensorType == sensorType && s.Name == name && s.Unreliable is null)
            .Select(s => (float?)s.Last).Max();

    private static string Ev(SensorSummary s) => $"{s.Flag} [{s.Hardware} / {s.Name}]";

    private static string DescribeAppCrash(SystemEvent a) =>
        a.Kind == EventKind.ManagedCrash
            ? $".NET Runtime {a.EventId} at {Fmt(a.Time)}: {EventText.Describe(a)}."
            : $"Application crash at {Fmt(a.Time)}: {EventText.Describe(a)}.";

    /// <summary>
    /// One line per device and kind: "CPU temperature reached 99.4 °C (limit 95) [Ryzen: CCDs Max 99.4, Tctl/Tdie 97.5]"
    /// instead of one line per CPU temperature sensor.
    /// </summary>
    private static List<string> GroupFlags(IEnumerable<SensorSummary> flagged) =>
        flagged.GroupBy(f => (f.Hardware, f.SensorType))
            .Select(g =>
            {
                var items = g.OrderByDescending(f => f.Max).ToList();
                return items.Count == 1
                    ? Ev(items[0])
                    : $"{items[0].Flag} [{g.Key.Hardware}: {string.Join(", ", items.Select(f => $"{f.Name} {f.Max:0.#}"))}]";
            })
            .ToList();

    private static string DumpSuffix(SystemEvent b)
    {
        var path = b.Get("param2");
        return string.IsNullOrEmpty(path) ? "" : $" Dump: {path}.";
    }

    private static string Short(SystemEvent e) => $"{e.Provider} {e.EventId} at {e.Time.ToLocalTime():HH:mm:ss}: {EventText.Describe(e)}";

    internal static string? Trim(string? s, int max = 160)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return s.Length <= max ? s : s[..max] + "…";
    }

    private static string Fmt(DateTimeOffset? t) => t?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture) ?? "?";
    private static string Fmt(float? v) => v?.ToString("0", CultureInfo.InvariantCulture) ?? "?";

    private sealed class HypothesisSet
    {
        private readonly Dictionary<string, Hypothesis> _items = new();
        public int Count => _items.Count;

        public void Add(Hypothesis h)
        {
            if (_items.TryGetValue(h.Id, out var existing))
                h = existing with
                {
                    Confidence = Math.Max(existing.Confidence, h.Confidence),
                    Evidence = existing.Evidence.Concat(h.Evidence).Distinct().ToList(),
                };
            _items[h.Id] = h with
            {
                Confidence = Math.Round(Math.Clamp(h.Confidence, 0, 0.95), 2),
                Evidence = h.Evidence.Distinct().ToList(),
                NextSteps = h.NextSteps.Distinct().ToList(),
            };
        }

        public IReadOnlyList<Hypothesis> Ranked() => _items.Values.OrderByDescending(h => h.Confidence).ToList();
    }
}
