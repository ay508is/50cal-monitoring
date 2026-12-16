using System.Text.RegularExpressions;
using FiftyCal.Core.Models;

namespace FiftyCal.BlackBox.Analysis;

/// <summary>Statistics for one sensor over the report window.</summary>
public sealed record SensorSummary(
    string Id,
    string HardwareType,
    string Hardware,
    string SensorType,
    string Name,
    string Unit,
    float Min,
    float Avg,
    float Max,
    float Last,
    int Samples,
    string? Flag,
    IReadOnlyList<float>? Series,
    string? Unreliable = null)
{
    public string Label => $"{Hardware} / {Name} ({SensorType})";
}

public sealed record MetricsWindow(
    DateTimeOffset? From,
    DateTimeOffset? To,
    int SampleCount,
    double? SeriesStepSeconds,
    IReadOnlyList<SensorSummary> Sensors,
    int OmittedSensors = 0)
{
    public static readonly MetricsWindow Empty = new(null, null, 0, null, Array.Empty<SensorSummary>());

    public IEnumerable<SensorSummary> Flagged => Sensors.Where(s => s.Flag is not null);
}

/// <summary>
/// Turns raw samples into a compact per-sensor summary: min/avg/max/last, a short series for key sensors,
/// and flags for values over the thresholds. Per-core/per-thread sensors are dropped unless flagged,
/// so the report stays short enough for an AI model.
/// </summary>
public static partial class MetricsSummarizer
{
    private static readonly HashSet<string> RelevantTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Temperature", "Load", "Power", "Voltage", "Clock", "Fan", "Data", "SmallData", "Control", "Current",
        "Fps", "FrameTime", "Stutter", // game frames from FiftyCal.Fps (HardwareType "Game")
    };

    public static MetricsWindow Summarize(IReadOnlyList<MetricSample> samples, TimeSpan window, Thresholds limits, int maxSeriesPoints)
    {
        if (samples.Count == 0) return MetricsWindow.Empty;
        using var _ = InvariantCulture.Scope();

        var to = samples[^1].Timestamp;
        var from = to - window;
        var inWindow = samples.Where(s => s.Timestamp >= from).ToList();

        var step = Math.Max(1, (int)Math.Ceiling(inWindow.Count / (double)Math.Max(1, maxSeriesPoints)));
        double? stepSeconds = inWindow.Count > 1
            ? (inWindow[^1].Timestamp - inWindow[0].Timestamp).TotalSeconds / (inWindow.Count - 1) * step
            : null;

        var bySensor = new Dictionary<string, (SensorReading Meta, List<float> Values)>(StringComparer.Ordinal);
        foreach (var sample in inWindow)
        foreach (var r in sample.Readings)
        {
            if (r.Value is not { } v || float.IsNaN(v) || !RelevantTypes.Contains(r.SensorType) || IsThresholdNotMeasurement(r)) continue;
            if (!bySensor.TryGetValue(r.Identifier, out var entry))
                bySensor[r.Identifier] = entry = (r, new List<float>());
            entry.Values.Add(v);
        }

        var deviceNames = DeviceLabels(bySensor.Values.Select(e => e.Meta));
        var result = new List<SensorSummary>();
        var omitted = 0;
        var seenSeries = new Dictionary<string, int>(StringComparer.Ordinal); // device+type+values -> index in result
        foreach (var (id, (meta, values)) in bySensor)
        {
            var max = values.Max();
            var min = values.Min();
            var last = values[^1];
            var flag = Flag(meta, max, last, limits) ?? GameFlag(meta, values, limits);
            var unreliable = Unreliable(meta, min, max);
            if (flag is null && unreliable is null && IsNoise(meta, min, max)) { omitted++; continue; }
            if (flag is null && IsPerCore(meta.SensorName)) { omitted++; continue; }

            var hardware = deviceNames.TryGetValue(LabelKey(meta), out var label) ? label : meta.HardwareName;

            // Two sensors with exactly the same readings on one device (e.g. "CCD1 (Tdie)" and "CCDs Max (Tdie)" on a
            // single-CCD-hot CPU) are one fact: merge them into one row.
            var seriesKey = $"{hardware}|{meta.SensorType}|{string.Join(',', values)}";
            if (seenSeries.TryGetValue(seriesKey, out var existing))
            {
                result[existing] = result[existing] with { Name = $"{result[existing].Name} = {meta.SensorName}" };
                continue;
            }

            // Flat lines carry no information beyond min/max: skip their series to save space.
            IReadOnlyList<float>? series = (flag is not null || IsKey(meta)) && max - min >= 0.5f && unreliable is null
                ? Downsample(values, step)
                : null;

            seenSeries[seriesKey] = result.Count;
            result.Add(new SensorSummary(
                id, meta.HardwareType, hardware, meta.SensorType, meta.SensorName, meta.Unit,
                Round(min), Round(values.Average()), Round(max), Round(last), values.Count, flag, series, unreliable));
        }

        result.Sort((a, b) =>
        {
            var c = (a.Flag is null).CompareTo(b.Flag is null);
            if (c != 0) return c;
            c = string.CompareOrdinal(a.HardwareType, b.HardwareType);
            if (c != 0) return c;
            c = string.CompareOrdinal(a.SensorType, b.SensorType);
            return c != 0 ? c : string.CompareOrdinal(a.Name, b.Name);
        });

        return new MetricsWindow(inWindow[0].Timestamp, to, inWindow.Count, stepSeconds, result, omitted);
    }

    /// <summary>
    /// Finds sensors that should exist but give no data (e.g. CPU temperature without the PawnIO driver),
    /// so the report can say "unknown" instead of silently treating it as fine.
    /// </summary>
    public static IReadOnlyList<string> DetectGaps(IReadOnlyList<MetricSample> samples)
    {
        var gaps = new List<string>();
        if (samples.Count == 0) return gaps;

        var all = samples.SelectMany(s => s.Readings).ToList();
        bool HasHw(Func<string, bool> hw) => all.Any(r => hw(r.HardwareType));
        bool HasData(Func<string, bool> hw, string type) =>
            all.Any(r => hw(r.HardwareType) && r.SensorType == type && r.Value is { } v && v != 0 && !float.IsNaN(v));

        if (HasHw(IsCpu))
        {
            if (!HasData(IsCpu, "Temperature"))
                gaps.Add("CPU temperature: no readings (CPU overheating cannot be confirmed or ruled out). Usually the PawnIO driver is missing or the monitor is not running as administrator.");
            if (!HasData(IsCpu, "Clock"))
                gaps.Add("CPU clocks: no readings (throttling cannot be seen).");
        }
        if (HasHw(IsGpu) && !HasData(IsGpu, "Temperature"))
            gaps.Add("GPU temperature: no readings.");
        return gaps;
    }

    internal static string? Flag(SensorReading s, float max, float last, Thresholds t)
    {
        var hw = s.HardwareType;
        var name = s.SensorName;
        switch (s.SensorType)
        {
            case "Temperature":
                if (IsCpu(hw) && max >= t.CpuTempC) return $"CPU temperature reached {max:0.#} °C (limit {t.CpuTempC})";
                if (IsGpu(hw))
                {
                    var hot = name.Contains("Hot Spot", StringComparison.OrdinalIgnoreCase) || name.Contains("Junction", StringComparison.OrdinalIgnoreCase);
                    var limit = hot ? t.GpuHotSpotC : t.GpuTempC;
                    if (!name.Contains("Memory", StringComparison.OrdinalIgnoreCase) && max >= limit)
                        return $"GPU {(hot ? "hot spot" : "temperature")} reached {max:0.#} °C (limit {limit})";
                }
                if (hw.Equals("Storage", StringComparison.OrdinalIgnoreCase) && max >= t.StorageTempC)
                    return $"Drive temperature reached {max:0.#} °C (limit {t.StorageTempC})";
                break;

            case "Load":
                if (hw.Equals("Memory", StringComparison.OrdinalIgnoreCase) && name.Equals("Memory", StringComparison.OrdinalIgnoreCase) && max >= t.MemoryLoadPercent)
                    return $"RAM usage reached {max:0.#}% (limit {t.MemoryLoadPercent})";
                if (IsGpu(hw) && name.Contains("Memory", StringComparison.OrdinalIgnoreCase) && !name.Contains("Controller", StringComparison.OrdinalIgnoreCase) && max >= t.VramLoadPercent)
                    return $"VRAM usage reached {max:0.#}% (limit {t.VramLoadPercent})";
                break;

            case "Voltage":
                // Only PSU rails measured by the motherboard (Super I/O): +12V, +5V, +3.3V.
                // CPU core VIDs and GPU voltages are not rails. GUESS: Super I/O readings are often miscalibrated; weak signal only.
                if (!hw.Equals("Motherboard", StringComparison.OrdinalIgnoreCase) && !hw.Equals("SuperIO", StringComparison.OrdinalIgnoreCase))
                    break;
                var nominal = RailNominal(name);
                if (nominal is { } n && Math.Abs(last - n) / n * 100 > t.RailDeviationPercent)
                    return $"{name} rail at {last:0.###} V, more than {t.RailDeviationPercent}% from {n} V (sensor may be miscalibrated)";
                break;
        }
        return null;
    }

    /// <summary>Flags for game frame data: FPS collapsing or going to zero (hang), and bursts of stutters.</summary>
    internal static string? GameFlag(SensorReading s, List<float> values, Thresholds t)
    {
        if (!IsGame(s.HardwareType) || values.Count == 0) return null;
        var game = s.HardwareName;
        switch (s.SensorType, s.SensorName)
        {
            case ("Fps", "FPS"):
            {
                var last = values[^1];
                // Typical FPS over the window, ignoring the zeros of a freeze at the end.
                var running = values.Where(v => v > 0).ToList();
                if (running.Count == 0) return null;
                var typical = running.Average();
                if (last <= 0)
                {
                    var zeros = values.AsEnumerable().Reverse().TakeWhile(v => v <= 0).Count();
                    return $"{game} presented no frames for the last {zeros} sample(s) while the process was still running (before that ~{typical:0} FPS). " +
                           "This alone does not mean a hang: a minimized or alt-tabbed window or a loading screen look the same; treat it as a hang only together with an Application Hang event";
                }
                if (typical >= t.FpsDropMinFps && last <= typical * t.FpsDropRatio)
                    return $"{game} FPS fell to {last:0.#} at the end of the window (average {typical:0} FPS before)";
                break;
            }
            case ("Stutter", _):
            {
                var total = values.Sum();
                if (total >= t.StutterCount)
                    return $"{game}: {total:0} stutters (frames over 2x the median frame time) in the window";
                break;
            }
        }
        return null;
    }

    internal static float? RailNominal(string name)
    {
        var n = name.Replace(" ", "", StringComparison.Ordinal).ToUpperInvariant();
        return n switch
        {
            "+12V" or "12V" or "+12VIN" or "12VIN" => 12f,
            "+5V" or "5V" or "+5VIN" or "5VIN" => 5f,
            "+3.3V" or "3.3V" or "3VCC" or "+3.3VIN" or "3.3VIN" => 3.3f,
            _ => null,
        };
    }

    /// <summary>Configured limits reported as "temperatures" (NVMe Warning/Critical, DIMM thermal limits, resolution): not measurements.</summary>
    internal static bool IsThresholdNotMeasurement(SensorReading r) =>
        r.SensorType == "Temperature" && ThresholdNameRegex().IsMatch(r.SensorName);

    [GeneratedRegex(@"^(Warning|Critical) Temperature$|Limit|Resolution", RegexOptions.IgnoreCase)]
    private static partial Regex ThresholdNameRegex();

    /// <summary>
    /// Rows that say nothing: always zero, a load that never reached 1%, or a constant (capacity, bus speed...).
    /// Key sensors (main temperatures, loads, power) are kept even when constant: "GPU at 95% the whole time" matters.
    /// </summary>
    private static bool IsNoise(SensorReading s, float min, float max) =>
        // The battery rate is kept even at a constant 0 W: it tells charger from battery (see CrashCorrelator.PowerSourceAt).
        !(s.HardwareType.Equals("Battery", StringComparison.OrdinalIgnoreCase) && s.SensorType == "Power") &&
        (max == 0 || (s.SensorType == "Load" && max < 1f) || (max - min < 0.05f && !IsKey(s)));

    /// <summary>
    /// Plausibility checks for readings known to be wrong on some hardware. GUESS: heuristics from a real laptop
    /// (Radeon 610M reported 40–64 W GPU core power; RTX 5070 Laptop "GPU Bus" stuck at 100%).
    /// </summary>
    internal static string? Unreliable(SensorReading s, float min, float max)
    {
        if (s.SensorType == "Load" && min >= 99.9f && s.SensorName.Contains("Bus", StringComparison.OrdinalIgnoreCase))
            return "stuck at 100% for the whole window; this sensor is known to be wrong on some GPUs";
        if (s.SensorType == "Power" && IsIntegratedGpu(s) && max > 30f)
            return $"integrated GPU reports {max.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)} W, implausible for an iGPU (probably shared SoC/package power)";
        return null;
    }

    internal static bool IsIntegratedGpu(SensorReading s) =>
        IsGpu(s.HardwareType) && IntegratedGpuRegex().IsMatch(s.HardwareName);

    // GUESS: AMD "Radeon(TM) 610M/680M/780M/880M/890M", "Radeon Graphics", "Radeon Vega", Intel UHD/Iris/Arc Graphics (not Arc A-series).
    [GeneratedRegex(@"Radeon\(TM\) \d{3}M|Radeon(\(TM\))? Graphics|Radeon Vega|UHD Graphics|Iris|Intel\(R\) Arc\(TM\) Graphics|Intel\(R\) Graphics", RegexOptions.IgnoreCase)]
    private static partial Regex IntegratedGpuRegex();

    /// <summary>Device part of a sensor id: drops the trailing "/{type}/{n}". "/nvme/1/temperature/0" -> "/nvme/1", "/memory/dimm/0/temperature/0" -> "/memory/dimm/0".</summary>
    internal static string DeviceKey(string id)
    {
        var parts = id.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 2 ? "/" + string.Join('/', parts[..^2]) : id;
    }

    private static string LabelKey(SensorReading s) => DeviceKey(s.Identifier) + "|" + s.HardwareName;

    /// <summary>Gives identical devices distinct names: two "KIOXIA" drives become "KIOXIA (#0)" and "KIOXIA (#1)".</summary>
    internal static Dictionary<string, string> DeviceLabels(IEnumerable<SensorReading> sensors)
    {
        var labels = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var group in sensors.GroupBy(s => s.HardwareName))
        {
            var devices = group.Select(s => DeviceKey(s.Identifier)).Distinct().ToList();
            foreach (var d in devices)
            {
                var index = d.Split('/', StringSplitOptions.RemoveEmptyEntries).Last();
                labels[d + "|" + group.Key] = devices.Count > 1 && !group.Key.Contains("(#", StringComparison.Ordinal)
                    ? $"{group.Key} (#{index})"
                    : group.Key;
            }
        }
        return labels;
    }

    /// <summary>Key sensors get a time series in the report: temperatures, main loads and power.</summary>
    private static bool IsKey(SensorReading s) => s.SensorType switch
    {
        "Temperature" => IsCpu(s.HardwareType) || IsGpu(s.HardwareType),
        "Load" => s.SensorName is "CPU Total" or "GPU Core" or "Memory" || (IsGpu(s.HardwareType) && s.SensorName.Contains("Memory", StringComparison.OrdinalIgnoreCase)),
        "Power" => s.SensorName.Contains("Package", StringComparison.OrdinalIgnoreCase) || (IsGpu(s.HardwareType) && (s.SensorName.Contains("GPU", StringComparison.OrdinalIgnoreCase) || s.SensorName.Contains("Board", StringComparison.OrdinalIgnoreCase))),
        "Fps" => s.SensorName is "FPS" or "FPS 1% low",
        "FrameTime" => s.SensorName == "Frame time max",
        _ => false,
    };

    internal static bool IsGame(string hw) => hw.Equals("Game", StringComparison.OrdinalIgnoreCase);

    internal static bool IsCpu(string hw) => hw.Equals("Cpu", StringComparison.OrdinalIgnoreCase);
    internal static bool IsGpu(string hw) => hw.StartsWith("Gpu", StringComparison.OrdinalIgnoreCase);

    private static bool IsPerCore(string name) => PerCoreRegex().IsMatch(name);

    [GeneratedRegex(@"(Core|Thread|CCD|P-Core|E-Core)\s*#\s*\d+", RegexOptions.IgnoreCase)]
    private static partial Regex PerCoreRegex();

    private static List<float> Downsample(List<float> values, int step)
    {
        var result = new List<float>((values.Count + step - 1) / step);
        // Keep the newest point exact; average buckets from the end so the last value is always the real last reading.
        for (var end = values.Count; end > 0; end -= step)
        {
            var start = Math.Max(0, end - step);
            if (end == values.Count) { result.Add(Round(values[end - 1])); continue; }
            float sum = 0;
            for (var i = start; i < end; i++) sum += values[i];
            result.Add(Round(sum / (end - start)));
        }
        result.Reverse();
        return result;
    }

    private static float Round(float v) => MathF.Round(v, 1);
    private static float Round(double v) => (float)Math.Round(v, 1);
}
