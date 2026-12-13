namespace FiftyCal.Core.Models;

/// <summary>Статистика кадров одного процесса за последнее окно (обычно 1 с; 1% low за ~10 с).</summary>
public sealed record FrameStats(
    DateTimeOffset Timestamp,
    string ProcessName,
    int ProcessId,
    float Fps,
    float FrameTimeMs,
    float? Low1PercentFps,
    float? FrameTimeP99Ms,
    float? Low01PercentFps = null,
    int Stutters = 0,
    string? PresentMode = null);
