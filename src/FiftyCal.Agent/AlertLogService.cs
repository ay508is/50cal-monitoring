using System.Text.Json;
using FiftyCal.Core.Abstractions;
using FiftyCal.Core.Alerts;
using FiftyCal.Core.Live;
using FiftyCal.Core.Models;
using FiftyCal.Core.Options;
using Microsoft.Extensions.Options;

namespace FiftyCal.Agent;

/// <summary>
/// Те же предупреждения, что видит пользователь, но в лог: %ProgramData%\FiftyCal\logs\alerts-YYYY-MM-DD.jsonl.
/// Работает всегда, даже без оверлея и окна, с порогами по умолчанию (служба не видит настроек пользователя).
/// По этому файлу ИИ видит, что было «на грани» перед сбоем: перегрев, троттлинг, WHEA, переполнение VRAM.
/// </summary>
public sealed class AlertLogService : IMetricSink
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly AlertEngine _engine = new();
    private readonly IFrameStatsSource? _frames;
    private readonly SystemEventFeed _events;
    private readonly string _dir;
    private readonly ILogger<AlertLogService> _logger;
    private bool _broken;

    public AlertLogService(IEnumerable<IFrameStatsSource> frames, SystemEventFeed events, IOptions<MonitoringOptions> options, ILogger<AlertLogService> logger)
    {
        _frames = frames.FirstOrDefault();
        _events = events;
        _dir = options.Value.ResolvedLogDirectory;
        _logger = logger;
    }

    public ValueTask WriteAsync(MetricSample sample, CancellationToken cancellationToken)
    {
        FrameStats? frames = null;
        try { frames = _frames?.Current; } catch { /* FPS не обязателен */ }
        var snapshot = LiveSnapshotBuilder.Build(sample, frames) with { Events = _events.Recent(sample.Timestamp) };
        foreach (var n in _engine.Feed(snapshot))
        {
            _logger.LogWarning("Предупреждение [{Level}] {Title}: {Message}", n.Level, n.Title, n.Message);
            Append(n, snapshot.Game);
        }
        return ValueTask.CompletedTask;
    }

    private void Append(AlertNotice n, string? game)
    {
        if (_broken) return;
        try
        {
            Directory.CreateDirectory(_dir);
            var line = JsonSerializer.Serialize(new
            {
                t = n.Time.ToUniversalTime(),
                rule = n.Rule,
                level = n.Level.ToString().ToLowerInvariant(),
                title = n.Title,
                message = n.Message,
                game,
            }, Json);
            File.AppendAllText(Path.Combine(_dir, $"alerts-{n.Time.UtcDateTime:yyyy-MM-dd}.jsonl"), line + "\n");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _broken = true;
            _logger.LogError(ex, "Не удалось записать лог предупреждений в {Dir}", _dir);
        }
    }
}
