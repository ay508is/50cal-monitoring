using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace FiftyCal.Agent;

/// <summary>Request/response pipes for the user's apps: SYSTEM, admins and interactive (not network) users.</summary>
internal static class LocalPipe
{
    public const int MaxRequestBytes = 64 * 1024;

    public static NamedPipeServerStream Create(string name)
    {
        if (!OperatingSystem.IsWindows())
            return new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        using (var me = WindowsIdentity.GetCurrent())
            if (me.User is { } user)
                security.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.InteractiveSid, null),
            PipeAccessRights.ReadWrite | PipeAccessRights.Synchronize, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, security);
    }

    public static async Task<string> ReadLineAsync(Stream pipe, CancellationToken ct)
    {
        var buffer = new MemoryStream();
        var one = new byte[1];
        while (buffer.Length < MaxRequestBytes)
        {
            var n = await pipe.ReadAsync(one, ct);
            if (n == 0 || one[0] == (byte)'\n') break;
            buffer.WriteByte(one[0]);
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>Serves one JSON line → one JSON line per connection until <paramref name="ct"/> is cancelled.</summary>
    public static async Task ServeAsync(string name, Func<string, string> handle, ILogger logger, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var pipe = Create(name);
                await pipe.WaitForConnectionAsync(ct);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                var line = await ReadLineAsync(pipe, timeout.Token);
                var response = await Task.Run(() => handle(line), ct);
                await pipe.WriteAsync(Encoding.UTF8.GetBytes(response + "\n"), ct);
                await pipe.FlushAsync(ct);
                try { pipe.WaitForPipeDrain(); } catch (IOException) { }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or UnauthorizedAccessException)
            {
                logger.LogDebug("Канал {Pipe}: {Error}", name, ex.Message);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Канал {Pipe}", name);
                await Task.Delay(1000, ct);
            }
        }
    }
}
