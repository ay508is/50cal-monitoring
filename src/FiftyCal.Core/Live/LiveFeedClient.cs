using System.IO.Pipes;

namespace FiftyCal.Core.Live;

/// <summary>
/// Клиент live-канала для оверлея: подключается к агенту, читает снимки, переподключается сам,
/// если агент ещё не запущен или перезапустился.
/// </summary>
public sealed class LiveFeedClient(string pipeName = LiveFeedProtocol.PipeName)
{
    public static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(2);

    /// <summary>Работает до отмены. Колбэки вызываются из фонового потока.</summary>
    public async Task RunAsync(Action<LiveSnapshot> onSnapshot, Action<bool> onConnectionChanged, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var connected = false;
            try
            {
                await using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.In, PipeOptions.Asynchronous);
                await pipe.ConnectAsync((int)RetryDelay.TotalMilliseconds, ct);
                connected = true;
                onConnectionChanged(true);

                using var reader = new StreamReader(pipe, LiveFeedProtocol.Utf8);
                while (await reader.ReadLineAsync(ct) is { } line)
                    if (LiveFeedProtocol.Parse(line) is { } snapshot)
                        onSnapshot(snapshot);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
            {
                // Агента нет, нет доступа или он перезапускается: попробуем ещё.
            }

            if (connected) onConnectionChanged(false);
            try { await Task.Delay(RetryDelay, ct); } catch (OperationCanceledException) { break; }
        }
    }
}
