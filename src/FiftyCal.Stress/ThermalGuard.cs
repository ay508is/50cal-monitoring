namespace FiftyCal.Stress;

/// <summary>
/// Авто-стоп: температура выше предела дольше <see cref="StressLimits.HoldSeconds"/> секунд, либо выше предела
/// на <see cref="StressLimits.HardMarginC"/> — сразу. Подробность (Detail) по-английски: она одна для всех языков и для отчёта ИИ. Короткий всплеск (буст на секунду) тест не прерывает.
/// </summary>
public sealed class ThermalGuard(StressLimits limits)
{
    private double? _cpuOverSince, _gpuOverSince, _hotOverSince;

    public (StopReason Reason, string Detail)? Check(StressSample s)
    {
        if (Over(s.CpuTemp, limits.CpuMaxC, s.S, ref _cpuOverSince) is { } cpu)
            return (StopReason.CpuOverheat, FormattableString.Invariant($"CPU {cpu:0} °C (limit {limits.CpuMaxC:0} °C)"));
        if (Over(s.GpuTemp, limits.GpuMaxC, s.S, ref _gpuOverSince) is { } gpu)
            return (StopReason.GpuOverheat, FormattableString.Invariant($"GPU {gpu:0} °C (limit {limits.GpuMaxC:0} °C)"));
        if (Over(s.GpuHotSpot, limits.GpuHotSpotMaxC, s.S, ref _hotOverSince) is { } hot)
            return (StopReason.GpuOverheat, FormattableString.Invariant($"GPU hot spot {hot:0} °C (limit {limits.GpuHotSpotMaxC:0} °C)"));
        if (s.BatteryDischargeW is not null && s.BatteryPercent is { } b && b < limits.MinBatteryPercent)
            return (StopReason.BatteryLow, FormattableString.Invariant($"battery {b:0}% (minimum {limits.MinBatteryPercent:0}%)"));
        return null;
    }

    private float? Over(float? value, float limit, double now, ref double? since)
    {
        if (value is not { } v || v < limit)
        {
            since = null;
            return null;
        }
        if (v >= limit + limits.HardMarginC) return v;
        since ??= now;
        return now - since.Value >= limits.HoldSeconds ? v : null;
    }
}
