using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace FiftyCal.Stress;

/// <summary>
/// Пишет заключение: report.json (источник правды, все точки) и report.md (для человека и ИИ: фиксированные
/// английские заголовки, сначала вердикт и факты, потом цифры, в конце — блок «For the AI»), как отчёты чёрного ящика.
/// </summary>
public static class StressReportWriter
{
    private static readonly CultureInfo C = CultureInfo.InvariantCulture;

    public static string DefaultDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FiftyCal", "stress");

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Записать оба файла в свою папку; вернуть путь к report.md.</summary>
    public static string Write(StressResult r, string? root = null)
    {
        root ??= DefaultDirectory;
        var dir = Path.Combine(root, "stress-" + r.StartedUtc.ToLocalTime().ToString("yyyyMMdd-HHmmss", C));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "report.json"), ToJson(r), new UTF8Encoding(false));
        var md = Path.Combine(dir, "report.md");
        File.WriteAllText(md, ToMarkdown(r), new UTF8Encoding(false));
        return md;
    }

    public static string ToJson(StressResult r) => JsonSerializer.Serialize(r, Json);

    public static StressResult? ReadJson(string path)
    {
        try
        {
            return JsonSerializer.Deserialize<StressResult>(File.ReadAllText(path), Json);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static string ToMarkdown(StressResult r)
    {
        var b = new StringBuilder();
        var dur = r.EndedUtc - r.StartedUtc;
        b.AppendLine($"# 50cal stress test report: {r.VerdictTitleEn}");
        b.AppendLine();
        b.AppendLine($"- Verdict: **{r.Verdict}** ({r.VerdictTitleRu})");
        b.AppendLine($"- Test: {r.PlanId}, started {r.StartedUtc.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", C)} UTC, ran {(int)dur.TotalMinutes} min {dur.Seconds} s, stop reason: {r.StopReason}{(r.StopDetail is null ? "" : $" ({r.StopDetail})")}");
        b.AppendLine($"- CPU: {r.System.Cpu ?? "unknown"}, {r.System.LogicalCores} logical cores");
        b.AppendLine($"- GPU (sensors): {r.System.Gpu ?? "unknown"}");
        var adapter = r.Stages.SelectMany(s => s.Workloads).Select(w => w.Details.GetValueOrDefault("adapter")).FirstOrDefault(a => !string.IsNullOrEmpty(a));
        if (adapter is not null) b.AppendLine($"- GPU (tested adapter): {adapter}");
        b.AppendLine($"- RAM: {(r.System.RamTotalGb is { } ram ? ram.ToString("0", C) + " GB" : "unknown")}");
        b.AppendLine($"- OS: {r.System.Os}");
        b.AppendLine($"- Power: {(r.System.OnBattery ? "on battery" : "on charger / desktop")}");
        b.AppendLine($"- Sensors: CPU temperature {(r.System.CpuTempAvailable ? "available" : "UNAVAILABLE")}, GPU temperature {(r.System.GpuTempAvailable ? "available" : "UNAVAILABLE")}");
        b.AppendLine();

        b.AppendLine("## Summary");
        b.AppendLine();
        var top = r.Findings.Where(f => f.Level != FindingLevel.Info).ToList();
        if (top.Count == 0)
            b.AppendLine(r.Verdict == StressVerdict.Stable
                ? "All stages completed with zero computation errors, no WHEA or GPU driver events, temperatures within limits."
                : "No critical problems detected.");
        foreach (var f in top) b.AppendLine($"- {f.TextEn}");
        b.AppendLine();

        b.AppendLine("## Findings (facts first, then sensor-based assessments)");
        b.AppendLine();
        foreach (var f in r.Findings) b.AppendLine($"- [{f.Level.ToString().ToUpperInvariant()}] `{f.Code}`: {f.TextEn}");
        if (r.Findings.Count == 0) b.AppendLine("- none");
        b.AppendLine();

        b.AppendLine("## Stages");
        b.AppendLine();
        b.AppendLine("| Stage | Planned, s | Ran, s | Completed | Workload | Device | Checks | Errors | Notes |");
        b.AppendLine("|---|---|---|---|---|---|---|---|---|");
        foreach (var s in r.Stages)
            foreach (var w in s.Workloads)
            {
                var notes = string.Join("; ", w.Details.Where(d => d.Key != "adapter").Select(d => $"{d.Key}={d.Value}"));
                if (w.Failure is not null) notes = (notes.Length > 0 ? notes + "; " : "") + "failure: " + w.Failure;
                b.AppendLine($"| {s.Kind} | {s.PlannedSeconds:0} | {s.ActualSeconds.ToString("0", C)} | {(s.Completed ? "yes" : "no")} | {w.Name} | {Cell(w.Device)} | {w.Checks} | {w.Errors} | {Cell(notes)} |");
            }
        b.AppendLine();
        foreach (var w in r.Stages.SelectMany(s => s.Workloads).Where(w => w.FirstError is not null))
            b.AppendLine($"- First {w.Name} error: {w.FirstError}");
        b.AppendLine();

        b.AppendLine("## Sensors per stage");
        b.AppendLine();
        b.AppendLine($"Early = average of the first {StressAnalyzer.EarlySeconds:0} s of the stage, Late = average of the last {StressAnalyzer.LateSeconds:0} s. A large Early→Late clock drop means throttling.");
        foreach (var s in r.Stages.Where(s => s.Sensors.Count > 0))
        {
            b.AppendLine();
            b.AppendLine($"### {s.Kind}");
            b.AppendLine();
            b.AppendLine("| Sensor | Min | Avg | Max | Early | Late |");
            b.AppendLine("|---|---|---|---|---|---|");
            foreach (var (k, v) in s.Sensors)
                b.AppendLine($"| {k} | {F(v.Min)} | {F(v.Avg)} | {F(v.Max)} | {F(v.Early)} | {F(v.Late)} |");
        }
        b.AppendLine();

        b.AppendLine("### Key series (one row ≈ every 5 s, t = seconds from test start)");
        b.AppendLine();
        b.AppendLine("| t | stage | CPU % | CPU °C | CPU MHz | CPU W | GPU % | GPU °C | hot spot °C | GPU MHz | GPU W |");
        b.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|");
        double next = double.MinValue;
        foreach (var p in r.Samples)
        {
            if (p.S < next && p != r.Samples[^1]) continue;
            next = p.S + 5;
            b.AppendLine($"| {p.S.ToString("0", C)} | {p.Stage} | {F(p.CpuLoad)} | {F(p.CpuTemp)} | {F(p.CpuClock)} | {F(p.CpuPower)} | {F(p.GpuLoad)} | {F(p.GpuTemp)} | {F(p.GpuHotSpot)} | {F(p.GpuClock)} | {F(p.GpuPower)} |");
        }
        if (r.Samples.Count == 0) b.AppendLine("| — | no sensor data | | | | | | | | | |");
        b.AppendLine();

        b.AppendLine("## Windows events during the test");
        b.AppendLine();
        if (r.WindowsEventsUnavailable is { } why)
            b.AppendLine($"Not available ({why}): absence of events here proves nothing.");
        else if (r.WindowsEvents.Count == 0)
            b.AppendLine("None (checked System log: WHEA-Logger, Display/nvlddmkm/amdkmdag TDR, Kernel-Processor-Power 37).");
        foreach (var e in r.WindowsEvents)
            b.AppendLine($"- {e.Time.UtcDateTime.ToString("HH:mm:ss", C)} UTC {e.Provider} {e.Id} ({e.Level}): {e.Message}");
        b.AppendLine();

        b.AppendLine("## Method");
        b.AppendLine();
        b.AppendLine("- Cpu: every logical core runs a deterministic block (AVX2/FMA chains over a 256 KB L2-resident array + integer hashing); each result is compared to a reference computed on an idle CPU before the load. Any mismatch is a computation error.");
        b.AppendLine("- Memory: ~70% of free RAM (max 60% of total) in 64 MB blocks; write a pattern to all blocks, then read back and compare every 64-bit word. Patterns rotate: address, inverted address, pseudo-random, walking one.");
        b.AppendLine("- Gpu: Direct3D 11 compute on the high-performance adapter. ALU: ~1M threads run FMA + integer-hash chains, results must be bit-identical between identical dispatches and the integer part is re-checked on the CPU. VRAM: up to 40% of dedicated memory (max 4 GB) filled with a pattern and verified on the GPU. Each dispatch is calibrated to 20–60 ms to stay below the Windows TDR timeout.");
        b.AppendLine("- Combined: Cpu workload on all cores but one + Gpu workload at the same time (maximum total power, shared cooling and power budget on laptops).");
        b.AppendLine($"- Temperature guard: stop if CPU ≥ {F((float?)r.Limits.CpuMaxC)} °C, GPU ≥ {F((float?)r.Limits.GpuMaxC)} °C or GPU hot spot ≥ {F((float?)r.Limits.GpuHotSpotMaxC)} °C for {F((float?)r.Limits.HoldSeconds)} s, or immediately at +{F((float?)r.Limits.HardMarginC)} °C above the limit; stop if no sensor data for {F((float?)r.Limits.SensorTimeoutSeconds)} s; on battery stop below {F((float?)r.Limits.MinBatteryPercent)}%.");
        b.AppendLine("- Sensors come from the 50cal monitoring service (LibreHardwareMonitor) once per second. Thresholds for throttling/under-load findings are heuristics.");
        b.AppendLine();

        b.AppendLine("## For the AI");
        b.AppendLine();
        b.AppendLine("This is a short stability stress test from a gaming PC/laptop, made to find the cause of game crashes, freezes and blue screens.");
        b.AppendLine("Computation/memory errors, WHEA events and GPU driver resets are hard facts: on healthy hardware at stock settings they never happen. Temperature and clock findings are sensor-based assessments.");
        b.AppendLine("Please: 1) state in plain language whether this system is stable and which component is the most likely culprit; 2) list concrete fixes in order (settings to revert, BIOS options, cooling, drivers), easiest first; 3) say what to test next to confirm (e.g. MemTest86, OCCT, retest at stock).");
        b.AppendLine("Answer in Russian.");
        return b.ToString();
    }

    private static string F(float? v) => v is { } x ? x.ToString(Math.Abs(x) >= 100 ? "0" : "0.#", C) : "—";
    private static string Cell(string s) => s.Replace("|", "/").ReplaceLineEndings(" ");
}
