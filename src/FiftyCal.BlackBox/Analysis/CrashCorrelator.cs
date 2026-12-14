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
            : ctx.TriggerEvent?.Kind == EventKind.AppHang ? IncidentType.AppHang
            : appCrashes.Count > 0 ? IncidentType.AppCrash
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

        if (tdr.Count > 0 || liveKernel.Count > 0 || type == IncidentType.GpuDriverTimeout)
        {
            var conf = 0.5;
            var evidence = tdr.Take(3).Select(Short).Concat(liveKernel.Take(2).Select(Short)).ToList();
            var gpuHot = thermal.Where(t => MetricsSummarizer.IsGpu(t.HardwareType)).ToList();
            if (gpuHot.Count > 0) { conf += 0.15; evidence.AddRange(GroupFlags(gpuHot)); }
            hyp.Add(new("gpu-timeout", "GPU stopped responding (driver timeout, TDR)", CauseCategory.Gpu, conf, evidence,
                new[] { "Remove GPU overclock/undervolt and test at stock.", "Clean-install the GPU driver (DDU), or try the previous driver version.", "Check GPU temperatures and power connector; a failing PSU can also cause TDRs." }));
        }

        AddAppCrashHypotheses(appCrashes, hyp);

        // When only the monitor stopped (or a planned shutdown), sensor flags are observations, not causes of anything.
        // The same for a single app crash/hang with no hardware-level evidence: one process dying is a software event;
        // temperatures and loads are reported as facts, not offered as its cause.
        var hardwareEvidence = bugChecks.Count > 0 || kp41.Count > 0 || unexpected6008.Count > 0 || wheaFatal.Count > 0
            || wheaCorrected.Count >= 3 || tdr.Count > 0 || liveKernel.Count > 0 || storage.Count > 0 || lowMem.Count > 0;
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
            summary, facts.Distinct().ToList(), ranked, ctx.Events, ctx.Dumps, ctx.Metrics, gaps, notes, ctx.SystemRebooted, ctx.BootTime);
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
