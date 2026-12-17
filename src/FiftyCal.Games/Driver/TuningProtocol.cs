using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FiftyCal.Games.Driver;

/// <summary>
/// Bullet Monitor ↔ service: one JSON line each way over named pipe <see cref="PipeName"/>. The service runs as SYSTEM,
/// which NVAPI needs to save driver profiles; it accepts only settings and values from <see cref="DriverSettingCatalog"/>.
/// </summary>
public static class TuningProtocol
{
    public const string PipeName = "FiftyCal.Tuning";
    public const string Read = "read";
    public const string Apply = "apply";
    public const string Rollback = "rollback";

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}

public sealed record TuningRequest
{
    public string Op { get; init; } = TuningProtocol.Read;
    /// <summary>Full path of the game's exe.</summary>
    public string Exe { get; init; } = "";
    public string? Game { get; init; }
    /// <summary>Setting id (decimal) → value; null = remove the profile's own value.</summary>
    public Dictionary<string, uint?>? Settings { get; init; }

    public Dictionary<uint, uint?> ParsedSettings() =>
        (Settings ?? []).Where(kv => uint.TryParse(kv.Key, out _)).ToDictionary(kv => uint.Parse(kv.Key), kv => kv.Value);
}

public sealed record TuningResponse
{
    public bool Ok { get; init; }
    /// <summary>English technical error (NVAPI status), shown as details.</summary>
    public string? Error { get; init; }
    /// <summary>"no-nvidia", "service-unavailable", "invalid", "failed": lets the UI pick a translated text.</summary>
    public string? ErrorCode { get; init; }
    public DriverProfileState? State { get; init; }
    /// <summary>Settings changed or restored by this request.</summary>
    public int Changed { get; init; }
}

public static class TuningClient
{
    public static async Task<TuningResponse> SendAsync(TuningRequest request, CancellationToken ct = default, string pipeName = TuningProtocol.PipeName)
    {
        try
        {
            await using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await pipe.ConnectAsync(3000, ct);
            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(request, TuningProtocol.Json) + "\n");
            await pipe.WriteAsync(bytes, ct);
            await pipe.FlushAsync(ct);
            using var reader = new StreamReader(pipe, Encoding.UTF8);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            var line = await reader.ReadLineAsync(timeout.Token);
            return line is null
                ? new TuningResponse { ErrorCode = "service-unavailable", Error = "no answer" }
                : JsonSerializer.Deserialize<TuningResponse>(line, TuningProtocol.Json) ?? new TuningResponse { ErrorCode = "failed", Error = "empty answer" };
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException or OperationCanceledException or JsonException)
        {
            return new TuningResponse { ErrorCode = "service-unavailable", Error = ex.Message };
        }
    }
}

/// <summary>Service side: handles one request with a fresh driver session. <paramref name="openStore"/> is injectable for tests.</summary>
public sealed class TuningHandler(DriverTuner tuner, Func<IDriverProfileStore> openStore, Func<DateTimeOffset>? now = null)
{
    private readonly object _lock = new();

    public TuningResponse Handle(TuningRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Exe) || !request.Exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return new TuningResponse { ErrorCode = "invalid", Error = "exe path expected" };
        lock (_lock)
        {
            IDriverProfileStore store;
            try { store = openStore(); }
            catch (DriverException e) { return new TuningResponse { ErrorCode = "no-nvidia", Error = e.Message }; }
            {
                try
                {
                    var changed = 0;
                    switch (request.Op)
                    {
                        case TuningProtocol.Read:
                            break;
                        case TuningProtocol.Apply:
                            changed = tuner.Apply(store, request.Exe, request.Game, request.ParsedSettings(), (now ?? (() => DateTimeOffset.UtcNow))())?.Settings.Count ?? 0;
                            break;
                        case TuningProtocol.Rollback:
                            changed = tuner.Rollback(store, request.Exe);
                            break;
                        default:
                            return new TuningResponse { ErrorCode = "invalid", Error = "unknown op " + request.Op };
                    }
                    // Re-read through a fresh session so the UI shows what the driver really stored.
                    if (request.Op != TuningProtocol.Read)
                    {
                        store.Dispose();
                        store = openStore();
                    }
                    return new TuningResponse { Ok = true, State = tuner.Read(store, request.Exe), Changed = changed };
                }
                catch (ArgumentException e) { return new TuningResponse { ErrorCode = "invalid", Error = e.Message }; }
                catch (DriverException e) { return new TuningResponse { ErrorCode = "failed", Error = e.Message }; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new TuningResponse { ErrorCode = "failed", Error = e.Message }; }
                finally { store.Dispose(); }
            }
        }
    }
}
