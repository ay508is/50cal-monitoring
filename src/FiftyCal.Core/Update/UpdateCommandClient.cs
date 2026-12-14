using System.IO.Pipes;
using System.Text;

namespace FiftyCal.Core.Update;

/// <summary>Отправка команды службе (Bullet Monitor → служба). Возвращает ответ службы или текст ошибки.</summary>
public static class UpdateCommandClient
{
    public static async Task<string> SendAsync(string command, CancellationToken ct = default, string pipeName = UpdateProtocol.PipeName)
    {
        try
        {
            await using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await pipe.ConnectAsync(3000, ct);
            var bytes = Encoding.UTF8.GetBytes(command + "\n");
            await pipe.WriteAsync(bytes, ct);
            await pipe.FlushAsync(ct);
            using var reader = new StreamReader(pipe, Encoding.UTF8);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(2));
            return await reader.ReadLineAsync(timeout.Token) ?? "Служба не ответила";
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException or OperationCanceledException)
        {
            return "Служба «FiftyCal Monitor» недоступна: " + ex.Message;
        }
    }
}
