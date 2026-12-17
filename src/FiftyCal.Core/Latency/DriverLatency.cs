using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FiftyCal.Core.Latency;

/// <summary>DPC/ISR time of one driver during a latency check.</summary>
public sealed record DriverLatencyRow
{
    /// <summary>Driver file name, "ndis.sys", "nvlddmkm.sys"; "unknown" when the address is outside every loaded image.</summary>
    public string Driver { get; init; } = "";
    public long Dpcs { get; init; }
    public long Isrs { get; init; }
    /// <summary>Total time in its DPCs and ISRs, ms.</summary>
    public double TotalMs { get; init; }
    /// <summary>Longest single DPC or ISR, ms.</summary>
    public double MaxMs { get; init; }
    /// <summary>Calls longer than 0.5 ms / 2 ms (LatencyMon-style buckets: audio and frame pacing notice these).</summary>
    public long Over05Ms { get; init; }
    public long Over2Ms { get; init; }
}

/// <summary>Result of a driver latency check (ETW kernel DPC + ISR events for a few seconds).</summary>
public sealed record DriverLatencyReport
{
    public const string CurrentSchema = "fiftycal.driver-latency/1";
    public string Schema { get; init; } = CurrentSchema;
    public DateTimeOffset Start { get; init; }
    public double Seconds { get; init; }
    /// <summary>Game running during the check (process name), if any: results under load mean more.</summary>
    public string? Game { get; init; }
    public long EventsLost { get; init; }
    /// <summary>Worst first (max single call, then total).</summary>
    public List<DriverLatencyRow> Drivers { get; init; } = [];
    public double MaxMs => Drivers.Count == 0 ? 0 : Drivers.Max(d => d.MaxMs);
    /// <summary>ok | elevated (some calls over 0.5 ms) | high (calls over 2 ms: stutter and audio crackle likely).</summary>
    public string Verdict => MaxMs >= 2 ? "high" : MaxMs >= 0.5 ? "elevated" : "ok";
    public string? Error { get; init; }
    public string? ErrorCode { get; init; }

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}

/// <summary>Sums DPC/ISR durations per driver. Images = loaded kernel modules (base, size, file). Not thread-safe.</summary>
public sealed class DriverLatencyAggregator
{
    private readonly List<(ulong Base, ulong End, string Name)> _images = [];
    private readonly Dictionary<string, Acc> _acc = new(StringComparer.OrdinalIgnoreCase);
    private bool _sorted;

    private sealed class Acc { public long Dpcs, Isrs, Over05, Over2; public double Total, Max; }

    public void AddImage(ulong imageBase, long size, string fileName)
    {
        if (imageBase == 0 || size <= 0) return;
        _images.Add((imageBase, imageBase + (ulong)size, Path.GetFileName(fileName.Replace('\\', '/'))));
        _sorted = false;
    }

    public string DriverOf(ulong address)
    {
        if (!_sorted) { _images.Sort((a, b) => a.Base.CompareTo(b.Base)); _sorted = true; }
        int lo = 0, hi = _images.Count - 1;
        while (lo <= hi)
        {
            var mid = (lo + hi) / 2;
            var im = _images[mid];
            if (address < im.Base) hi = mid - 1;
            else if (address >= im.End) lo = mid + 1;
            else return im.Name;
        }
        return "unknown";
    }

    public void Add(ulong routine, double elapsedMs, bool isr)
    {
        if (!(elapsedMs >= 0) || elapsedMs > 10_000) return;
        var name = DriverOf(routine);
        if (!_acc.TryGetValue(name, out var a)) _acc[name] = a = new Acc();
        if (isr) a.Isrs++; else a.Dpcs++;
        a.Total += elapsedMs;
        if (elapsedMs > a.Max) a.Max = elapsedMs;
        if (elapsedMs > 0.5) a.Over05++;
        if (elapsedMs > 2) a.Over2++;
    }

    public List<DriverLatencyRow> Rows() => _acc
        .Select(kv => new DriverLatencyRow
        {
            Driver = kv.Key, Dpcs = kv.Value.Dpcs, Isrs = kv.Value.Isrs, TotalMs = Math.Round(kv.Value.Total, 2), MaxMs = Math.Round(kv.Value.Max, 3),
            Over05Ms = kv.Value.Over05, Over2Ms = kv.Value.Over2,
        })
        .OrderByDescending(r => r.MaxMs).ThenByDescending(r => r.TotalMs).ToList();
}

/// <summary>Bullet Monitor → service: run a driver latency check (kernel ETW needs admin, the service has it).</summary>
public static class DriverLatencyProtocol
{
    public const string PipeName = "FiftyCal.Latency";
    public const int DefaultSeconds = 20;

    public static string DefaultDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FiftyCal", "latency");

    /// <summary>Latest saved check, or null.</summary>
    public static DriverLatencyReport? LoadLatest(string? dir = null)
    {
        dir ??= DefaultDirectory;
        try
        {
            if (!Directory.Exists(dir)) return null;
            var file = Directory.EnumerateFiles(dir, "latency-*.json").OrderByDescending(f => f, StringComparer.Ordinal).FirstOrDefault();
            return file is null ? null : JsonSerializer.Deserialize<DriverLatencyReport>(File.ReadAllText(file), DriverLatencyReport.Json);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    public static async Task<DriverLatencyReport> RunAsync(int seconds = DefaultSeconds, CancellationToken ct = default, string pipeName = PipeName)
    {
        try
        {
            await using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await pipe.ConnectAsync(3000, ct);
            await pipe.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { seconds }) + "\n"), ct);
            await pipe.FlushAsync(ct);
            using var reader = new StreamReader(pipe, Encoding.UTF8);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(seconds + 30));
            var line = await reader.ReadLineAsync(timeout.Token);
            return line is null ? Fail("no answer")
                : JsonSerializer.Deserialize<DriverLatencyReport>(line, DriverLatencyReport.Json) ?? Fail("empty answer");
        }
        catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException or OperationCanceledException or JsonException)
        {
            return Fail(e.Message);
        }
    }

    private static DriverLatencyReport Fail(string error) => new() { ErrorCode = "service-unavailable", Error = error };
}
