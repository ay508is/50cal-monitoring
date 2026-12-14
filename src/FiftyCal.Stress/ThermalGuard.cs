namespace FiftyCal.Stress;

/// <summary>
/// Авто-стоп: температура выше предела дольше <see cref="StressLimits.HoldSeconds"/> секунд, либо выше предела
/// на <see cref="StressLimits.HardMarginC"/> — сразу. Короткий всплеск (буст на секунду) тест не прерывает.
/// </summary>
public sealed class ThermalGuard(StressLimits limits)
{
    private double? _cpuOverSince, _gpuOverSince, _hotOverSince;

    public (StopReason Reason, string Detail)? Check(StressSample s)
    {
        if (Over(s.CpuTemp, limits.CpuMaxC, s.S, ref _cpuOverSince) is { } cpu)
            return (StopReason.CpuOverheat, $"CPU {cpu:0} °C (предел {limits.CpuMaxC:0} °C)");
        if (Over(s.GpuTemp, limits.GpuMaxC, s.S, ref _gpuOverSince) is { } gpu)
            return (StopReason.GpuOverheat, $"GPU {gpu:0} °C (предел {limits.GpuMaxC:0} °C)");
        if (Over(s.GpuHotSpot, limits.GpuHotSpotMaxC, s.S, ref _hotOverSince) is { } hot)
            return (StopReason.GpuOverheat, $"hot spot GPU {hot:0} °C (предел {limits.GpuHotSpotMaxC:0} °C)");
        if (s.BatteryDischargeW is not null && s.BatteryPercent is { } b && b < limits.MinBatteryPercent)
            return (StopReason.BatteryLow, $"батарея {b:0}% (минимум {limits.MinBatteryPercent:0}%)");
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
