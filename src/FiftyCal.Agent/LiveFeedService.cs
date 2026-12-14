using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using FiftyCal.Core.Abstractions;
using FiftyCal.Core.Live;
using FiftyCal.Core.Models;

namespace FiftyCal.Agent;

/// <summary>
/// Live-канал для оверлея: на каждый тик собирает короткий <see cref="LiveSnapshot"/> (CPU/GPU/RAM/батарея + FPS)
/// и отдаёт его по named pipe <c>\\.\pipe\FiftyCal.Live</c>. Если оверлей не подключён, снимок не собирается вовсе.
/// FPS берётся из <see cref="IFrameStatsSource"/>, если он зарегистрирован (проект FiftyCal.Fps); иначе строка FPS пустая.
/// </summary>
public sealed class LiveFeedService : BackgroundService, IMetricSink
{
    private readonly LiveFeedServer _server;
    private readonly IFrameStatsSource? _frames;
    private readonly SystemEventFeed? _events;
    private readonly ILogger<LiveFeedService> _logger;

    public LiveFeedService(IEnumerable<IFrameStatsSource> frames, ILogger<LiveFeedService> logger, SystemEventFeed? events = null)
    {
        _frames = frames.FirstOrDefault();
        _events = events;
        _logger = logger;
        _server = new LiveFeedServer(OperatingSystem.IsWindows() ? CreateSecuredPipe : null, logger);
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _server.Start();
        _logger.LogInformation("Live-канал для оверлея открыт: \\\\.\\pipe\\{Pipe}, FPS: {Fps}",
            LiveFeedProtocol.PipeName, _frames is null ? "нет источника" : _frames.GetType().Name);
        return Task.CompletedTask;
    }

    public async ValueTask WriteAsync(MetricSample sample, CancellationToken cancellationToken)
    {
        if (!_server.HasClients) return;
        FrameStats? frames = null;
        try { frames = _frames?.Current; }
        catch (Exception ex) { _logger.LogDebug(ex, "Источник FPS бросил исключение"); }
        // Свежие WHEA/TDR/ошибки диска едут в каждом снимке: по ним оверлей и окно предупреждают до сбоя.
        await _server.PublishAsync(LiveSnapshotBuilder.Build(sample, frames) with { Events = _events?.Recent(sample.Timestamp) });
    }

    /// <summary>
    /// Служба работает от SYSTEM, оверлей от обычного пользователя: даём вошедшим пользователям только чтение.
    /// Создавать экземпляры пайпа (подменять сервер) может только SYSTEM/администраторы/владелец процесса.
    /// </summary>
    private static NamedPipeServerStream CreateSecuredPipe()
    {
        if (!OperatingSystem.IsWindows())
            return LiveFeedServer.CreateDefaultPipe();

        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        using (var me = WindowsIdentity.GetCurrent())
            if (me.User is { } user)
                security.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
            PipeAccessRights.Read | PipeAccessRights.Synchronize, AccessControlType.Allow));

        return NamedPipeServerStreamAcl.Create(LiveFeedProtocol.PipeName, PipeDirection.Out, LiveFeedServer.PipeInstances,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, LiveFeedServer.OutBufferSize, security);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        await _server.DisposeAsync();
    }
}
