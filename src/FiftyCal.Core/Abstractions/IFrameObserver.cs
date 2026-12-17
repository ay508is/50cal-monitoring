namespace FiftyCal.Core.Abstractions;

/// <summary>
/// Получает каждый кадр игры (после фильтра «только игры»). Нужен тем, кому мало посекундной статистики:
/// например, отчёт по игровой сессии считает 1% low по всем кадрам сессии, а не по 10-секундным окнам.
/// Вызывается из потока чтения PresentMon сотни раз в секунду: реализация должна быть быстрой и не бросать исключений.
/// </summary>
public interface IFrameObserver
{
    void OnFrame(string processName, int processId, double frameTimeMs);
}

/// <summary>
/// Per-frame timings from PresentMon beyond the frame time. NaN / null when this PresentMon or capture mode does not
/// report them (GPU busy needs GPU tracking, latency needs display tracking).
/// </summary>
/// <param name="CpuBusyMs">CPU time the game spent on the frame before Present (MsCPUBusy).</param>
/// <param name="GpuBusyMs">Time the GPU was busy with the frame (MsGPUBusy).</param>
/// <param name="DisplayLatencyMs">From the frame's CPU start until it reached the screen (MsDisplayLatency).</param>
/// <param name="AnimationErrorMs">How far the frame's on-screen timing is off from the game's animation timing (MsAnimationError): pacing.</param>
/// <param name="AllowsTearing">Present allowed tearing (V-Sync off in a flip model).</param>
/// <param name="SyncInterval">0 = V-Sync off, 1+ = wait for that many refreshes.</param>
public readonly record struct FrameDetail(
    double FrameTimeMs,
    double CpuBusyMs = double.NaN,
    double GpuBusyMs = double.NaN,
    double DisplayLatencyMs = double.NaN,
    double AnimationErrorMs = double.NaN,
    bool? AllowsTearing = null,
    int? SyncInterval = null,
    string? PresentMode = null);

/// <summary>Optional extension of <see cref="IFrameObserver"/>: also receives the frame's detailed timings (same thread, same rules).</summary>
public interface IFrameDetailObserver
{
    void OnFrameDetail(string processName, int processId, in FrameDetail frame);
}
