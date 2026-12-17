using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using FiftyCal.BlackBox.Analysis;
using FiftyCal.BlackBox.Events;

namespace FiftyCal.BlackBox.Reporting;

public sealed record IncidentReportFiles(string Directory, string MarkdownPath, string JsonPath, IncidentReport Report, IncidentDocument Document);

/// <summary>
/// Writes an incident in the "50cal report" format v2 (docs/report-format.md):
///  - report.json: <see cref="IncidentDocument"/>, the source of truth, snake_case;
///  - report.md: generated from it, fixed English headings in a fixed order, sized to fit one chat message.
/// </summary>
public static class ReportWriter
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DictionaryKeyPolicy = null, // event data keys stay as Windows wrote them
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
    };

    public static IncidentReportFiles Write(IncidentReport report, string reportsDirectory, ReportContext? context = null, ReportBuildOptions? options = null, int budgetBytes = DefaultBudget)
    {
        var doc = ReportDocumentBuilder.Build(report, context, options);
        var name = $"{report.IncidentTime.ToLocalTime():yyyy-MM-dd_HH-mm-ss}_{doc.Incident.Type}";
        var dir = Path.Combine(reportsDirectory, name);
        for (var i = 2; Directory.Exists(dir); i++) dir = Path.Combine(reportsDirectory, $"{name}_{i}");
        return Save(report, doc, dir, budgetBytes);
    }

    /// <summary>Replaces report.md/report.json in an existing report folder (the report got more data later).</summary>
    public static IncidentReportFiles Rewrite(IncidentReport report, string directory, ReportContext? context = null, ReportBuildOptions? options = null, int budgetBytes = DefaultBudget) =>
        Save(report, ReportDocumentBuilder.Build(report, context, options), directory, budgetBytes);

    private static IncidentReportFiles Save(IncidentReport report, IncidentDocument doc, string dir, int budgetBytes)
    {
        Directory.CreateDirectory(dir);
        var md = Path.Combine(dir, "report.md");
        var json = Path.Combine(dir, "report.json");
        File.WriteAllText(json, ToJson(doc), new UTF8Encoding(false));
        File.WriteAllText(md, ToMarkdown(doc, budgetBytes), new UTF8Encoding(false));
        return new IncidentReportFiles(dir, md, json, report, doc);
    }

    public const int DefaultBudget = 24_000;

    public static string ToJson(IncidentDocument doc) => JsonSerializer.Serialize(doc, JsonOptions);

    /// <summary>report.md of a report without context from other features (tests, quick previews).</summary>
    public static string ToMarkdown(IncidentReport r) => ToMarkdown(ReportDocumentBuilder.Build(r));

    /// <summary>
    /// report.md from report.json. If it is over <paramref name="budgetBytes"/>, parts are cut in this order:
    /// key series, timeline before T-300s, Information-level events, normal sensor rows over 12, timeline over 40 rows.
    /// Every cut is listed under "Data gaps". Summary, Suspected causes, Evidence and abnormal metrics are never cut.
    /// </summary>
    public static string ToMarkdown(IncidentDocument d, int budgetBytes = DefaultBudget)
    {
        string text = "";
        for (var level = 0; level <= MaxCut; level++)
        {
            text = Render(d, level);
            if (Encoding.UTF8.GetByteCount(text) <= budgetBytes) break;
        }
        return text;
    }

    private const int MaxCut = 5;

    private static readonly string[] CutNotes =
    {
        "report.md: key series left out to fit the size budget (full series in report.json, metrics_window).",
        "report.md: timeline before T-300s left out to fit the size budget (full timeline in report.json).",
        "report.md: Information-level Windows events left out to fit the size budget (all events in report.json).",
        "report.md: only abnormal sensors and the first 12 others are listed (all in report.json, key_metrics).",
        "report.md: timeline cut to the 40 entries closest to T0 (full timeline in report.json).",
    };

    private static string Render(IncidentDocument d, int cut)
    {
        using var _ = InvariantCulture.Scope();
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        var i = d.Incident;

        sb.AppendLine($"# 50cal incident report: {i.Type} — {i.Title}");
        sb.AppendLine();
        sb.AppendLine($"<!-- 50cal-report {d.ReportKind} v{d.SchemaVersion} | id {d.ReportId} | generated {d.GeneratedAt.ToString("yyyy-MM-ddTHH:mm:sszzz", inv)} -->");
        sb.AppendLine();

        // ---------- Summary ----------
        sb.AppendLine("## Summary");
        sb.AppendLine($"- **What happened:** {i.Summary}");
        sb.AppendLine($"- **When (T0):** {Fmt(i.T0)}. Other times in this report are seconds relative to T0 (T-30s = 30 s before).");
        sb.AppendLine($"- **Trigger:** {i.Trigger} ({i.Reason})");
        if (i.SystemRebooted is { } rb)
            sb.AppendLine($"- **Windows restarted:** {(rb ? "yes" : "no")}{(i.BootTS is { } bt && rb ? $", booted at {Rel(bt)}" : "")}");
        if (i.Process is { } p) sb.AppendLine($"- **Program:** {p}");
        if (d.GameSession is { } game)
            sb.AppendLine($"- **Game running:** {game.Game}, started {Rel(game.StartTS)}{(game.AvgFps is { } fps ? $", average {N(fps)} FPS" : "")}");
        else
            sb.AppendLine("- **Game running:** none recorded at T0");
        if (d.Alerts.Count > 0)
            sb.AppendLine($"- **Warnings shown before the incident:** {d.Alerts.Count} (see Alerts)");
        sb.AppendLine($"- **Same type in the last 30 days:** {d.History.SameTypeLast30Days} (all incidents: {d.History.AllLast30Days})");
        if (d.LastStressTest is { } st)
            sb.AppendLine($"- **Last stress test:** {N(st.DaysBefore)} days before, verdict {st.Verdict}");
        sb.AppendLine();

        // ---------- Suspected causes ----------
        sb.AppendLine("## Suspected causes");
        sb.AppendLine("Ranked by a local rule engine. Scores are heuristic (0..1), not probabilities.");
        sb.AppendLine();
        if (d.SuspectedCauses.Count == 0) sb.AppendLine("No local hypothesis: no matching evidence was found.");
        var n = 1;
        foreach (var c in d.SuspectedCauses)
        {
            var ev = c.EvidenceIds.Count > 0 ? $" Evidence: {string.Join(", ", c.EvidenceIds)}." : "";
            sb.AppendLine($"{n++}. **{c.Cause}** (confidence: {c.Confidence}, score {c.Score.ToString("0.00", inv)}, category {c.Category}).{ev}");
            foreach (var s in c.Checks) sb.AppendLine($"   - Check: {s}");
        }
        sb.AppendLine();

        // ---------- Key metrics ----------
        sb.AppendLine("## Key metrics at failure");
        var w = d.MetricsWindow;
        if (d.KeyMetrics.Count == 0) sb.AppendLine("No metrics recorded.");
        else
        {
            var rows = d.KeyMetrics.OrderByDescending(k => k.Abnormal).ToList();
            var normalLimit = cut >= 4 ? 12 : int.MaxValue;
            var shown = rows.Where(k => k.Abnormal).Concat(rows.Where(k => !k.Abnormal).Take(normalLimit)).ToList();
            if (w is not null)
                sb.AppendLine($"Window {Rel(w.FromTS ?? 0)} to {Rel(w.TS.Count > 0 ? w.TS[^1] : 0)}, {w.Samples} samples. Abnormal sensors first (⚠)." +
                              (w.OmittedSensors > 0 ? $" {w.OmittedSensors} sensors omitted (always zero, constant, idle, or per-core duplicates)." : ""));
            sb.AppendLine();
            sb.AppendLine("| Hardware | Sensor | Type | Unit | Min | Avg | Max | Last | Flag |");
            sb.AppendLine("|---|---|---|---|---|---|---|---|---|");
            foreach (var k in shown)
            {
                var flag = k.Flag is not null ? "⚠ " + k.Flag : k.Unreliable is not null ? "UNRELIABLE: " + k.Unreliable : "";
                sb.AppendLine($"| {Cell(k.Hardware)} | {Cell(k.Sensor)} | {k.Type} | {k.Unit} | {N(k.Min)} | {N(k.Avg)} | {N(k.Max)} | {N(k.Last)} | {Cell(flag)} |");
            }
            if (cut < 1 && w is { Series.Count: > 0 })
            {
                sb.AppendLine();
                sb.AppendLine($"### Key series (oldest to newest, one point every {N(w.StepS ?? 0)} s, last point = last reading)");
                foreach (var s in w.Series)
                    sb.AppendLine($"- {s.Label} ({s.Unit}): {string.Join(' ', s.Values.Where(v => v is not null).Select(v => N(v!.Value)))}");
            }
        }
        sb.AppendLine();

        // ---------- Timeline ----------
        sb.AppendLine("## Timeline");
        var timeline = d.Timeline.Where(t => cut < 2 || t.TS >= -300).ToList();
        if (cut >= 5 && timeline.Count > 40)
            timeline = timeline.OrderBy(t => Math.Abs(t.TS)).Take(40).OrderBy(t => t.TS).ToList();
        if (timeline.Count == 0) sb.AppendLine("No events in the window.");
        else
        {
            sb.AppendLine("| T | Source | Event |");
            sb.AppendLine("|---|---|---|");
            foreach (var t in timeline) sb.AppendLine($"| {Rel(t.TS)} | {t.Source} | {Cell(t.Event)} |");
        }
        sb.AppendLine();

        // ---------- Evidence ----------
        sb.AppendLine("## Evidence");
        sb.AppendLine("Facts were recorded by Windows, crash dumps or sensors. Observations were derived from them by the rule engine.");
        sb.AppendLine();
        foreach (var e in d.Evidence) sb.AppendLine($"- **{e.Id}** ({e.Kind}, {e.Source}): {e.Summary}");
        sb.AppendLine();

        // ---------- Relevant events ----------
        sb.AppendLine("## Relevant events");
        var events = d.Events.Where(e => cut < 3 || !e.Level.Equals("Information", StringComparison.OrdinalIgnoreCase)).ToList();
        if (events.Count == 0) sb.AppendLine("No relevant Windows events in the window.");
        else
        {
            sb.AppendLine("| First | Last | Count | Source | Level | Details |");
            sb.AppendLine("|---|---|---|---|---|---|");
            foreach (var e in events)
                sb.AppendLine($"| {Rel(e.FirstTS)} | {(e.Count > 1 ? Rel(e.LastTS) : "")} | {e.Count} | {Cell(e.Provider)} {e.EventId} | {e.Level} | {Cell(e.Message)} |");
        }
        sb.AppendLine();

        // ---------- Crash dumps ----------
        sb.AppendLine("## Crash dumps");
        if (d.Dumps.Count == 0) sb.AppendLine("None found in the window (minidumps may be disabled, or reading them needs administrator rights).");
        foreach (var dump in d.Dumps)
            AppendDump(sb, dump.Path, dump.Kind, Rel(dump.CreatedTS), dump.SizeKb, dump.Analysis, dump.Kind is DumpKind.KernelMinidump or DumpKind.KernelFullDump or DumpKind.LiveKernelReport, i.T0);
        sb.AppendLine();

        // ---------- Game crash reports (engine's own crash reporter) ----------
        if (d.GameCrashes.Count > 0)
        {
            sb.AppendLine("## Game crash reports");
            sb.AppendLine("Written by the game engine's own crash reporter (Windows often logs nothing for these).");
            sb.AppendLine();
            foreach (var g in d.GameCrashes)
            {
                sb.AppendLine($"- {Rel(g.TS)}: {g.Game ?? g.Executable ?? "game"}{(g.Executable is { } ex ? $" ({ex})" : "")}, {g.Engine}{(g.EngineVersion is { } v ? " " + v : "")}: " +
                              $"**{g.CrashType}**{(g.GpuCrash ? " (GPU crash)" : "")}{(g.ErrorMessage is { } m ? $", \"{m}\"" : "")}" +
                              (g.SecondsSinceStart is { } s ? $", {N(s)} s after start" : ""));
                var gpu = new[]
                {
                    g.Rhi, g.Gpu, g.GpuDriverVersion is { } dv ? $"driver {dv}{(g.GpuDriverDate is { } dd ? $" ({dd})" : "")}" : null,
                    g.Aftermath == true ? "Aftermath on" : null,
                }.Where(x => x is not null).ToList();
                if (gpu.Count > 0) sb.AppendLine($"  - GPU: {string.Join(", ", gpu)}");
                var flags = new[]
                {
                    g.OnBattery is { } b ? (b ? "engine flag: on battery (unreliable, see Evidence)" : "engine flag: on charger") : null,
                    g.ThreadStuck == true ? "thread stuck" : null,
                    g.OutOfMemory == true ? "out of memory" : null,
                }.Where(x => x is not null).ToList();
                if (flags.Count > 0) sb.AppendLine($"  - State: {string.Join(", ", flags)}");
                foreach (var dump in g.GpuDumps) sb.AppendLine($"  - GPU crash dump: `{dump}`");
                if (g.CallStack.Count > 0) sb.AppendLine($"  - Call stack: {Cell(string.Join(" <- ", g.CallStack.Take(8)))}");
                if (g.LogLines.Count > 0)
                {
                    sb.AppendLine("  - Game log, error lines before the crash:");
                    sb.AppendLine("    ```");
                    foreach (var l in g.LogLines) sb.AppendLine("    " + l);
                    sb.AppendLine("    ```");
                }
                sb.AppendLine($"  - Folder: `{g.Folder}`");
            }
            sb.AppendLine();
        }

        // ---------- Alerts ----------
        if (d.Alerts.Count > 0)
        {
            sb.AppendLine("## Alerts");
            sb.AppendLine("Warnings the monitor showed to the user before the incident (thresholds are configurable).");
            sb.AppendLine();
            foreach (var g in d.Alerts.GroupBy(a => (a.Rule, a.Level)))
            {
                var first = g.First();
                var last = g.Last();
                var times = g.Count() > 1 ? $"×{g.Count()}, {Rel(first.TS)} to {Rel(last.TS)}" : Rel(first.TS);
                sb.AppendLine($"- [{g.Key.Level}] {Cell(last.Title)} ({times}): {last.Message}{(last.Game is null ? "" : $" Game: {last.Game}.")}");
            }
            sb.AppendLine();
        }

        // ---------- Game session ----------
        if (d.GameSession is { } gs)
        {
            sb.AppendLine("## Game session");
            sb.AppendLine($"- Game: {gs.Game}, started {Rel(gs.StartTS)}" +
                          (gs.EndTS is { } e ? $", last recorded {Rel(e)}" : "") + (gs.EndReason is null ? "" : $", session state: {gs.EndReason}"));
            var frames = new[]
            {
                gs.AvgFps is { } a ? $"average {N(a)} FPS" : null,
                gs.Low1Fps is { } l ? $"1% low {N(l)} FPS" : null,
                gs.Stutters is { } s ? $"{s} stutters" : null,
                gs.FreezeSeconds is { } fr and > 0 ? $"{fr} s with no frames" : null,
            }.Where(x => x is not null).ToList();
            if (frames.Count > 0) sb.AppendLine($"- Frames: {string.Join(", ", frames)}");
            foreach (var f in gs.Findings) sb.AppendLine($"- Finding [{f.Level}] {f.Code}: {f.Text}");
            if (gs.Report is not null) sb.AppendLine($"- Full session report: `{gs.Report}`");
            sb.AppendLine();
            if (gs.Graphics is { } graphics) FiftyCal.Core.Games.GameGraphicsMarkdown.Append(sb, graphics, "### Graphics settings at session start");
        }

        // ---------- Stress test ----------
        if (d.LastStressTest is { } stt)
        {
            sb.AppendLine("## Last stress test");
            sb.AppendLine($"- {stt.StartedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", inv)} ({N(stt.DaysBefore)} days before T0), test {stt.Plan}: **{stt.Verdict}**" +
                          (stt.VerdictTitle is null ? "" : $" ({stt.VerdictTitle})") + (stt.StopReason is null ? "" : $", stop reason {stt.StopReason}"));
            foreach (var f in stt.Findings) sb.AppendLine($"- Finding [{f.Level}] {f.Code}: {f.Text}");
            sb.AppendLine();
        }

        // ---------- System snapshot ----------
        sb.AppendLine("## System snapshot");
        sb.AppendLine($"- OS: {d.System.Os ?? "?"}");
        if (d.System.Cpu is not null) sb.AppendLine($"- CPU: {d.System.Cpu}");
        if (d.System.Gpus.Count > 0) sb.AppendLine($"- GPU: {string.Join("; ", d.System.Gpus)}");
        if (d.System.RamGb is { } ram) sb.AppendLine($"- RAM: {N(ram)} GB");
        sb.AppendLine($"- Monitor: {d.Tool.Name} {d.Tool.Version}");
        sb.AppendLine();

        // ---------- Recent system changes ----------
        if (d.RecentChanges.Count > 0)
        {
            sb.AppendLine("## Recent system changes (last 30 days, newest first)");
            foreach (var c in d.RecentChanges)
                sb.AppendLine($"- {N(c.DaysBefore)} days before T0 (noticed {Fmt(c.NoticedAt)}): {c.Item}: {c.Before ?? "none"} → {c.After ?? "none"}");
            sb.AppendLine();
        }

        // ---------- History ----------
        sb.AppendLine("## History");
        sb.AppendLine($"- Earlier reports of type {i.Type} in the last 30 days: {d.History.SameTypeLast30Days}" +
                      (d.History.PreviousSameType is { } prev ? $", the latest {Fmt(prev)}" : ""));
        sb.AppendLine($"- All earlier incident reports in the last 30 days: {d.History.AllLast30Days}");
        sb.AppendLine();

        // ---------- Data gaps ----------
        sb.AppendLine("## Data gaps");
        var gaps = d.DataGaps.Select(g => g.Reason is null ? g.What : $"{g.What} ({g.Reason})").Concat(CutNotes.Take(Math.Min(cut, CutNotes.Length))).ToList();
        if (gaps.Count == 0) sb.AppendLine("None known.");
        foreach (var g in gaps) sb.AppendLine($"- {g}");
        sb.AppendLine();

        // ---------- For the AI ----------
        sb.AppendLine("## For the AI");
        foreach (var note in d.Notes) sb.AppendLine($"- {note}");
        sb.AppendLine();
        sb.AppendLine($"> {d.ForAi.Instruction}");
        return sb.ToString();
    }

    /// <summary>One crash dump as markdown lines: path, stop code, faulting driver. Used by `--analyze-dumps`.</summary>
    public static void AppendDump(StringBuilder sb, CrashDump d) =>
        AppendDump(sb, d.Path, d.Kind, Fmt(d.Created), d.SizeBytes / 1024, d.Analysis, d.IsKernelDump, null);

    private static void AppendDump(StringBuilder sb, string path, DumpKind kind, string created, long sizeKb, KernelDumpInfo? a, bool isKernel, DateTimeOffset? t0)
    {
        sb.AppendLine($"- `{path}` ({kind}, {created}, {sizeKb} KB)");
        if (a is null)
        {
            if (isKernel) sb.AppendLine("  - Could not be read by the monitor (no access, or not a 64-bit kernel dump).");
            return;
        }
        var crash = a.CrashTime is { } ct ? (t0 is { } z ? RelTime(ct, z) : Fmt(ct)) : "?";
        sb.AppendLine($"  - Stop code: **{a.BugCheckCodeText} {a.BugCheckName}**; parameters: {string.Join(", ", a.Parameters.Select(p => $"0x{p:X}"))}");
        sb.AppendLine($"  - Dump type: {a.DumpType}; crash time: {crash}; Windows build {a.OsBuild}; {a.Processors} logical CPUs; {a.LoadedModules} drivers loaded");
        if (a.FaultingModule is { } f)
            sb.AppendLine($"  - Faulting address ({f.Source}): 0x{f.Address:X} = **{f.Module}+0x{f.Offset:X}**{Label(f)}");
        foreach (var s in a.StackDrivers)
            sb.AppendLine($"  - On the crashing thread's stack: {s.Module}{Label(s)}, {s.Source}");
        foreach (var l in a.Limitations) sb.AppendLine($"  - Limitation: {l}");
    }

    private static string Label(DumpCulprit c)
    {
        var parts = new[] { c.IsWindowsComponent ? "Windows component" : c.Description, c.InstalledCompany, c.InstalledVersion is null ? null : "installed " + c.InstalledVersion }
            .Where(x => x is not null).ToList();
        return parts.Count == 0 ? "" : $" ({string.Join(", ", parts)})";
    }

    private static string Cell(string s) => s.Replace("|", "\\|", StringComparison.Ordinal).Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);
    private static string N(float v) => v.ToString("0.#", CultureInfo.InvariantCulture);
    private static string N(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);
    private static string RelTime(DateTimeOffset t, DateTimeOffset t0) => Rel((t - t0).TotalSeconds);

    /// <summary>T-12s, T+0s, T+95s (whole seconds; under 10 s one decimal).</summary>
    public static string Rel(double seconds)
    {
        var abs = Math.Abs(seconds);
        var num = abs < 10 && abs != Math.Floor(abs) ? abs.ToString("0.0", CultureInfo.InvariantCulture) : Math.Round(abs).ToString("0", CultureInfo.InvariantCulture);
        return (seconds < 0 && num != "0" ? "T-" : "T+") + num + "s";
    }

    private static string Fmt(DateTimeOffset? t) => t?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture) ?? "?";
}
