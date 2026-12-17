using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FiftyCal.Core.Benchmark;

/// <summary>
/// Overlay / Bullet Monitor ↔ service: start or stop a benchmark of the running game (hotkey Ctrl+Shift+B in the overlay).
/// One JSON line each way over named pipe <see cref="PipeName"/>.
/// </summary>
public static class BenchmarkProtocol
{
    public const string PipeName = "FiftyCal.Bench";
    /// <summary>Start when idle, stop when running.</summary>
    public const string Toggle = "toggle";
    public const string Status = "status";

    public const string Idle = "idle";
    public const string Running = "running";
    public const string Done = "done";
    public const string Error = "error";

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
}

public sealed record BenchmarkRequest
{
    public string Op { get; init; } = BenchmarkProtocol.Status;
}

/// <summary>State of the benchmark. <see cref="AvgFps"/> etc. are filled for a running (so far) and a finished run.</summary>
public sealed record BenchmarkStatus
{
    public string State { get; init; } = BenchmarkProtocol.Idle;
    public string? Game { get; init; }
    public double ElapsedSeconds { get; init; }
    public double DurationSeconds { get; init; }
    public double? AvgFps { get; init; }
    public double? Low1Fps { get; init; }
    /// <summary>Change of average FPS against the previous benchmark of this game, %.</summary>
    public double? AvgFpsChangePercent { get; init; }
    public string? Id { get; init; }
    /// <summary>no-game | service-unavailable | io: lets the UI pick a translated text.</summary>
    public string? ErrorCode { get; init; }
    public string? Error { get; init; }
}

public static class BenchmarkClient
{
    public static async Task<BenchmarkStatus> SendAsync(BenchmarkRequest request, CancellationToken ct = default, string pipeName = BenchmarkProtocol.PipeName)
    {
        try
        {
            await using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await pipe.ConnectAsync(2000, ct);
            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(request, BenchmarkProtocol.Json) + "\n");
            await pipe.WriteAsync(bytes, ct);
            await pipe.FlushAsync(ct);
            using var reader = new StreamReader(pipe, Encoding.UTF8);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            var line = await reader.ReadLineAsync(timeout.Token);
            return line is null ? Unavailable("no answer")
                : JsonSerializer.Deserialize<BenchmarkStatus>(line, BenchmarkProtocol.Json) ?? Unavailable("empty answer");
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException or OperationCanceledException or JsonException)
        {
            return Unavailable(ex.Message);
        }
    }

    private static BenchmarkStatus Unavailable(string error) =>
        new() { State = BenchmarkProtocol.Error, ErrorCode = "service-unavailable", Error = error };
}
