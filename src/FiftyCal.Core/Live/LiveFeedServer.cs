using System.IO.Pipes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FiftyCal.Core.Live;

/// <summary>
/// Раздаёт <see cref="LiveSnapshot"/> всем подключённым оверлеям через named pipe.
/// Медленный или зависший клиент отключается по таймауту записи и не тормозит цикл опроса.
/// </summary>
public sealed class LiveFeedServer : IAsyncDisposable
{
    public const int MaxClients = 4;
    /// <summary>Экземпляров пайпа: клиенты плюс один, ждущий следующего подключения.</summary>
    public const int PipeInstances = MaxClients + 1;
    private static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Буфер пайпа: с нулевым буфером запись ждёт, пока клиент прочитает, и клиент под нагрузкой (окно во время
    /// стресс-теста) отключался по таймауту записи. 64 КБ — это десятки снимков.
    /// </summary>
    public const int OutBufferSize = 64 * 1024;

    private readonly Func<NamedPipeServerStream> _createPipe;
    private readonly ILogger _logger;
    private readonly List<NamedPipeServerStream> _clients = [];
    private readonly object _gate = new();
    private readonly CancellationTokenSource _cts = new();
    private Task? _acceptLoop;
    private byte[]? _last;

    /// <param name="createPipe">
    /// Создаёт очередной экземпляр серверного пайпа. На Windows агент передаёт фабрику с ACL
    /// (служба работает от SYSTEM, оверлей от пользователя). null = пайп по умолчанию (<see cref="CreateDefaultPipe"/>).
    /// </param>
    public LiveFeedServer(Func<NamedPipeServerStream>? createPipe = null, ILogger? logger = null, string pipeName = LiveFeedProtocol.PipeName)
    {
        _createPipe = createPipe ?? (() => CreateDefaultPipe(pipeName));
        _logger = logger ?? NullLogger.Instance;
    }

    public static NamedPipeServerStream CreateDefaultPipe(string pipeName = LiveFeedProtocol.PipeName) =>
        new(pipeName, PipeDirection.Out, PipeInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, OutBufferSize);

    public bool HasClients
    {
        get { lock (_gate) return _clients.Count > 0; }
    }

    public void Start() => _acceptLoop ??= Task.Run(() => AcceptLoopAsync(_cts.Token));

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                // Пока занято MaxClients экземпляров, новый создать нельзя: ждём, пока кто-то отключится.
                lock (_gate)
                    if (_clients.Count >= MaxClients) pipe = null;
                    else pipe = _createPipe();
                if (pipe is null)
                {
                    await Task.Delay(1000, ct);
                    continue;
                }

                await pipe.WaitForConnectionAsync(ct);
                _logger.LogInformation("Оверлей подключился к live-каналу");

                var last = Volatile.Read(ref _last);
                if (last is not null && !await TryWriteAsync(pipe, last))
                {
                    await pipe.DisposeAsync();
                    continue;
                }
                lock (_gate) _clients.Add(pipe);
                pipe = null;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Ошибка live-канала оверлея, повтор через 5 с");
                try { await Task.Delay(5000, ct); } catch (OperationCanceledException) { break; }
            }
            finally
            {
                if (pipe is not null) await pipe.DisposeAsync();
            }
        }
    }

    /// <summary>Отправить снимок всем клиентам. Без клиентов только запоминает последний.</summary>
    public async ValueTask PublishAsync(LiveSnapshot snapshot)
    {
        var line = LiveFeedProtocol.Serialize(snapshot);
        Volatile.Write(ref _last, line);

        NamedPipeServerStream[] clients;
        lock (_gate)
        {
            if (_clients.Count == 0) return;
            clients = [.. _clients];
        }

        var results = await Task.WhenAll(clients.Select(c => TryWriteAsync(c, line)));
        for (var i = 0; i < clients.Length; i++)
        {
            if (results[i]) continue;
            lock (_gate) _clients.Remove(clients[i]);
            await clients[i].DisposeAsync();
            _logger.LogInformation("Оверлей отключился от live-канала");
        }
    }

    private static async Task<bool> TryWriteAsync(NamedPipeServerStream pipe, byte[] line)
    {
        if (!pipe.IsConnected) return false;
        using var timeout = new CancellationTokenSource(WriteTimeout);
        try
        {
            await pipe.WriteAsync(line, timeout.Token);
            await pipe.FlushAsync(timeout.Token);
            return true;
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or InvalidOperationException)
        {
            return false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync();
        if (_acceptLoop is not null)
            try { await _acceptLoop; } catch { /* остановка */ }
        NamedPipeServerStream[] clients;
        lock (_gate)
        {
            clients = [.. _clients];
            _clients.Clear();
        }
        foreach (var c in clients) await c.DisposeAsync();
        _cts.Dispose();
    }
}
