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
    string? PresentMode = null,
    float? DisplayedFps = null)
{
    /// <summary>
    /// FPS on screen, generated frames included (DLSS/FSR frame generation). Without generation equal to <see cref="Fps"/>
    /// or a bit lower (V-Sync drops). <see cref="Fps"/> is always the game's own (native) frame rate.
    /// </summary>
    public bool FrameGeneration => DisplayedFps is { } d && Fps > 0 && d > Fps * 1.25f;
}
