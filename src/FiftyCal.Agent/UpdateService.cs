using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using FiftyCal.Core.Abstractions;
using FiftyCal.Core.Update;
using Microsoft.Extensions.Options;

namespace FiftyCal.Agent;

/// <summary>
/// Автообновление через GitHub Releases.
/// <list type="number">
/// <item>Раз в <see cref="UpdateOptions.CheckInterval"/> скачивает update.json последнего релиза и проверяет подпись.</item>
/// <item>Если версия новее, скачивает установщик в %ProgramData%\FiftyCal\updates и сверяет SHA-256.</item>
/// <item>Ставит его тихо, когда нет игры (или по кнопке в Bullet Monitor). Установщик останавливает службу,
///   заменяет файлы и запускает службу снова; новая служба снова открывает оверлей и Bullet Monitor у пользователя.</item>
/// </list>
/// Команды от Bullet Monitor: named pipe <see cref="UpdateProtocol.PipeName"/> (check, install, auto-on, auto-off).
/// Любой пользователь может только попросить поставить уже скачанный и проверенный релиз, ничего своего подсунуть нельзя.
/// </summary>
public sealed class UpdateService(
    IOptions<UpdateOptions> options,
    IFrameStatsSource frames,
    ILogger<UpdateService> logger) : BackgroundService
{
    private static readonly string[] UserApps = [@"Overlay\FiftyCal.Overlay.exe", @"Dashboard\FiftyCal.Dashboard.exe"];
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ManualCheckCooldown = TimeSpan.FromSeconds(20);

    private readonly UpdateOptions _options = options.Value;
    private UpdateManager? _manager;
    private DateTimeOffset _nextCheck;
    private DateTimeOffset _lastManualCheck = DateTimeOffset.MinValue;
    private DateTimeOffset? _lastGameSeen;

    /// <summary>Папка программы: {app} (Program Files\FiftyCal), служба лежит в {app}\Agent.</summary>
    private static string AppRoot => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, ".."));

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var current = UpdateVersion.Of(typeof(UpdateService).Assembly);
        UpdateManager manager;
        try
        {
            manager = new UpdateManager(_options, current, logger: logger) { Launch = LaunchInstaller };
            manager.OnStartup();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Автообновление не запустилось");
            return;
        }
        _manager = manager;
        RelaunchUserApps(manager.RelaunchPath);

        if (!_options.Enabled)
        {
            logger.LogInformation("Автообновление выключено в настройках (Update:Enabled)");
            return;
        }
        if (!manager.HasPublicKey)
            logger.LogWarning("В сборке нет ключа проверки обновлений: новые версии будут только показаны, ставить их придётся вручную");
        logger.LogInformation("Автообновление: версия {Version}, источник {Feed}", UpdateVersion.Format(current), _options.FeedUrl);

        var pipeLoop = Task.Run(() => PipeLoopAsync(manager, ct), ct);
        _nextCheck = DateTimeOffset.UtcNow + _options.FirstCheckDelay;
        _lastGameSeen = DateTimeOffset.UtcNow; // Сразу после запуска (после входа в Windows) не ставим: даём время запустить игру.

        try
        {
            while (!ct.IsCancellationRequested)
            {
                var now = DateTimeOffset.UtcNow;
                if (frames.Current is not null) _lastGameSeen = now;

                if (now >= _nextCheck)
                {
                    _nextCheck = now + _options.CheckInterval;
                    await manager.CheckAsync(ct);
                }

                if (manager.HasPublicKey && manager.ShouldAutoInstall(_lastGameSeen))
                    await manager.InstallAsync(manual: false, ct);

                await Task.Delay(Tick, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        await pipeLoop.ContinueWith(_ => { }, TaskScheduler.Default);
    }

    private bool LaunchInstaller(string setupPath, UpdateManifest manifest)
    {
        // Держим файл открытым на чтение без права записи для других: между проверкой хеша и запуском его не подменить.
        FileStream? hold = null;
        try
        {
            hold = new FileStream(setupPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (hold.Length != manifest.Size || !UpdateSignature.Sha256Hex(hold).Equals(manifest.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                logger.LogError("Установщик {Path} не совпадает с манифестом, запуск отменён", setupPath);
                hold.Dispose();
                return false;
            }

            RememberUserApps(_manager!.RelaunchPath);

            var log = Path.Combine(_manager.Directory, "install-" + manifest.Version + ".log");
            var psi = new ProcessStartInfo(setupPath)
            {
                Arguments = $"/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /NOCANCEL /SP- /UPDATE=1 /LOG=\"{log}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = _manager.Directory,
            };
            var p = Process.Start(psi);
            if (p is null)
            {
                hold.Dispose();
                return false;
            }
            logger.LogInformation("Запущен установщик {Version} (pid {Pid}), лог {Log}", manifest.Version, p.Id, log);

            // Обычно установщик останавливает службу, и до этого кода дело не доходит. Если он завершился,
            // а служба жива, значит, установка сорвалась раньше замены файлов.
            var fileHold = hold;
            hold = null;
            _ = Task.Run(async () =>
            {
                try
                {
                    await p.WaitForExitAsync();
                    fileHold.Dispose();
                    await Task.Delay(TimeSpan.FromSeconds(20));
                    _manager.MarkInstallFailed(p.ExitCode);
                    TryDelete(_manager.RelaunchPath);
                }
                catch (Exception ex)
                {
                    logger.LogDebug("Наблюдение за установщиком: {Error}", ex.Message);
                }
                finally
                {
                    p.Dispose();
                }
            });
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            logger.LogError(ex, "Не удалось запустить установщик {Path}", setupPath);
            hold?.Dispose();
            return false;
        }
    }

    /// <summary>Запоминает, у кого из пользователей открыты оверлей и Bullet Monitor: установщик их закроет.</summary>
    private void RememberUserApps(string relaunchPath)
    {
        var list = new List<RelaunchEntry>();
        foreach (var app in UserApps)
        {
            var full = Path.Combine(AppRoot, app);
            foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(app)))
            {
                using (p)
                {
                    try
                    {
                        if (p.SessionId == 0) continue;
                        var path = p.MainModule?.FileName;
                        if (path is null || !string.Equals(Path.GetFullPath(path), full, StringComparison.OrdinalIgnoreCase)) continue;
                        if (!list.Any(e => e.App == app && e.SessionId == p.SessionId))
                            list.Add(new RelaunchEntry { App = app, SessionId = p.SessionId });
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                    {
                    }
                }
            }
        }
        try
        {
            RelaunchEntry.Write(relaunchPath, list);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogDebug("Не удалось записать {Path}: {Error}", relaunchPath, ex.Message);
        }
    }

    private void RelaunchUserApps(string relaunchPath)
    {
        var list = RelaunchEntry.Read(relaunchPath);
        TryDelete(relaunchPath);
        foreach (var e in list)
        {
            // Только наши программы из папки установки: файл лежит в папке, куда пишет лишь SYSTEM, но проверяем всё равно.
            if (!UserApps.Contains(e.App)) continue;
            var exe = Path.Combine(AppRoot, e.App);
            if (!File.Exists(exe)) continue;
            try
            {
                UserSessionLauncher.Start(e.SessionId, exe);
                logger.LogInformation("После обновления снова открыт {App} в сеансе {Session}", e.App, e.SessionId);
            }
            catch (Exception ex)
            {
                logger.LogWarning("Не удалось снова открыть {App} в сеансе {Session}: {Error}", e.App, e.SessionId, ex.Message);
            }
        }
    }

    private async Task PipeLoopAsync(UpdateManager manager, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var pipe = CreatePipe();
                await pipe.WaitForConnectionAsync(ct);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                var command = await ReadCommandAsync(pipe, timeout.Token);
                var reply = await HandleAsync(manager, command, ct);
                var bytes = Encoding.UTF8.GetBytes(reply.ReplaceLineEndings(" ") + "\n");
                await pipe.WriteAsync(bytes, ct);
                await pipe.FlushAsync(ct);
                try { pipe.WaitForPipeDrain(); } catch (IOException) { }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or UnauthorizedAccessException)
            {
                logger.LogDebug("Канал обновлений: {Error}", ex.Message);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Канал обновлений");
                await Task.Delay(1000, ct);
            }
        }
    }

    private async Task<string> HandleAsync(UpdateManager manager, string command, CancellationToken ct)
    {
        switch (command)
        {
            case UpdateProtocol.Check:
                if (DateTimeOffset.UtcNow - _lastManualCheck < ManualCheckCooldown)
                    return "Только что проверяли, подождите немного";
                _lastManualCheck = DateTimeOffset.UtcNow;
                _nextCheck = DateTimeOffset.UtcNow + _options.CheckInterval;
                var state = await manager.CheckAsync(ct);
                return state switch
                {
                    UpdateState.UpToDate => "Установлена последняя версия",
                    UpdateState.Ready => "Скачана версия " + manager.Status.AvailableVersion,
                    _ => manager.Status.Message ?? state.ToString(),
                };
            case UpdateProtocol.Install:
                if (manager.Status.State != UpdateState.Ready)
                {
                    if (DateTimeOffset.UtcNow - _lastManualCheck >= ManualCheckCooldown)
                    {
                        _lastManualCheck = DateTimeOffset.UtcNow;
                        await manager.CheckAsync(ct);
                    }
                    if (manager.Status.State != UpdateState.Ready)
                        return manager.Status.State == UpdateState.UpToDate ? "Установлена последняя версия" : manager.Status.Message ?? "Обновление не готово";
                }
                return await manager.InstallAsync(manual: true, ct);
            case UpdateProtocol.AutoOn:
                manager.SetAutoInstall(true);
                return UpdateProtocol.Ok;
            case UpdateProtocol.AutoOff:
                manager.SetAutoInstall(false);
                return UpdateProtocol.Ok;
            default:
                return "Неизвестная команда";
        }
    }

    private static async Task<string> ReadCommandAsync(Stream pipe, CancellationToken ct)
    {
        var buffer = new byte[64];
        var len = 0;
        while (len < buffer.Length)
        {
            var n = await pipe.ReadAsync(buffer.AsMemory(len, 1), ct);
            if (n == 0 || buffer[len] == (byte)'\n') break;
            len++;
        }
        return Encoding.UTF8.GetString(buffer, 0, len).Trim().ToLowerInvariant();
    }

    private static NamedPipeServerStream CreatePipe()
    {
        if (!OperatingSystem.IsWindows())
            return new NamedPipeServerStream(UpdateProtocol.PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        using (var me = WindowsIdentity.GetCurrent())
            if (me.User is { } user)
                security.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
            PipeAccessRights.ReadWrite | PipeAccessRights.Synchronize, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(UpdateProtocol.PipeName, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, security);
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
