using FiftyCal.Core.Models;

namespace FiftyCal.Core.Live;

/// <summary>
/// Собирает <see cref="LiveSnapshot"/> из полного снимка LibreHardwareMonitor (~200 сенсоров) и статистики кадров.
/// Имена сенсоров как у LHM 0.9.x: AMD "Core (Tctl/Tdie)", Intel "CPU Package", NVIDIA "GPU Core", "GPU Memory Used" и т.д.
/// </summary>
public static class LiveSnapshotBuilder
{
    /// <summary>Статистика кадров старше этого считается устаревшей. FrameTracker сам отдаёт null через 3 с без кадров, а ETW запаздывает на 1–2 с, поэтому запас.</summary>
    public static readonly TimeSpan MaxFrameStatsAge = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Порядок важен. AMD: "Core (Tctl/Tdie)", а если у модели есть смещение Tctl (+10/+20 °C на части Ryzen), LHM даёт
    /// отдельно "Core (Tdie)" (реальная) и "Core (Tctl)" (для вентиляторов, завышена): берём Tdie. Intel: "CPU Package"
    /// (как HWiNFO и Afterburner). "Core Max"/"Core Average" только если пакета нет.
    /// </summary>
    private static readonly string[] CpuTempNames = ["Core (Tctl/Tdie)", "CPU Package", "Core (Tdie)", "Package", "Core (Tctl)", "Core Max", "Core Average"];

    /// <summary>Имя запасного сенсора частоты: Windows "% Processor Performance" × базовая частота (как в диспетчере задач).</summary>
    public const string WindowsEffectiveClockName = "Effective Clock (Windows)";

    /// <summary>Правдоподобная температура CPU. 0, отрицательные и > 125 °C бывают только от сбоя чтения.</summary>
    private static bool PlausibleTemp(float v) => v is > 1 and <= 125;
    private static readonly string[] CpuPowerNames = ["Package", "CPU Package"];
    private static readonly string[] GpuPowerNames = ["GPU Package", "GPU Power", "GPU Core"];

    public static LiveSnapshot Build(MetricSample sample, FrameStats? frames)
    {
        var r = sample.Readings;

        // CPU
        float? cpuLoad = Find(r, "Cpu", "Load", "CPU Total");
        float? cpuTemp = FindFirst(r, "Cpu", "Temperature", CpuTempNames, PlausibleTemp);
        float? cpuPower = FindFirst(r, "Cpu", "Power", CpuPowerNames);
        float? cpuClock = CpuClock(r);
        float? cpuCoreMax = Find(r, "Cpu", "Temperature", "Core Max");
        string? cpuName = null;
        foreach (var x in r)
            if (x.HardwareType == "Cpu") { cpuName = x.HardwareName; break; }

        // GPU: дискретная NVIDIA, потом AMD, потом Intel. На ноутбуке с iGPU Radeon + RTX берём RTX.
        var gpu = PickGpu(r);
        float? vramUsed = null, vramTotal = null, gpuMemClock = null, gpuLoad = null, gpuTemp = null, gpuHot = null, gpuPower = null, gpuClock = null;
        if (gpu is not null)
        {
            gpuLoad = Find(r, gpu, "Load", "GPU Core") ?? Find(r, gpu, "Load", "D3D 3D");
            gpuTemp = Find(r, gpu, "Temperature", "GPU Core");
            gpuHot = Find(r, gpu, "Temperature", "GPU Hot Spot");
            gpuPower = FindFirst(r, gpu, "Power", GpuPowerNames);
            gpuClock = Find(r, gpu, "Clock", "GPU Core");
            gpuMemClock = Find(r, gpu, "Clock", "GPU Memory");
            vramUsed = Find(r, gpu, "SmallData", "GPU Memory Used") ?? Find(r, gpu, "SmallData", "D3D Dedicated Memory Used");
            vramTotal = Find(r, gpu, "SmallData", "GPU Memory Total") ?? Find(r, gpu, "SmallData", "D3D Dedicated Memory Total");
        }

        // RAM: "Memory Used" + "Memory Available" (ГБ). Виртуальную память ("Virtual Memory Used") не берём.
        var ramUsed = FindMemory(r, "Memory Used");
        var ramAvail = FindMemory(r, "Memory Available");

        // Батарея
        var battery = Find(r, "Battery", "Level", "Charge Level");
        var discharge = Find(r, "Battery", "Power", "Discharge Rate");
        var charge = Find(r, "Battery", "Power", "Charge Rate");

        frames = frames is not null && (sample.Timestamp - frames.Timestamp).Duration() <= MaxFrameStatsAge ? frames : null;

        return new LiveSnapshot
        {
            T = sample.Timestamp.ToUniversalTime(),
            Game = frames?.ProcessName,
            Fps = frames?.Fps,
            DisplayedFps = frames?.DisplayedFps,
            FrameTimeMs = frames?.FrameTimeMs,
            Low1Fps = frames?.Low1PercentFps,
            Low01Fps = frames?.Low01PercentFps,
            Stutters = frames?.Stutters,
            CpuName = cpuName,
            CpuLoad = cpuLoad,
            CpuTemp = cpuTemp,
            CpuPowerW = cpuPower,
            CpuClockMhz = cpuClock,
            GpuName = gpu,
            GpuLoad = gpuLoad,
            GpuTemp = gpuTemp,
            GpuHotSpot = gpuHot,
            GpuPowerW = gpuPower,
            GpuClockMhz = gpuClock,
            VramUsedMb = vramUsed,
            VramTotalMb = vramTotal,
            RamUsedGb = ramUsed,
            RamTotalGb = ramUsed is { } u && ramAvail is { } a ? u + a : null,
            BatteryPercent = battery,
            BatteryDischargeW = discharge is > 0.1f ? discharge : null,
            BatteryChargeW = charge is > 0.1f ? charge : null,
            GpuMemClockMhz = gpuMemClock,
            CpuCoreMaxTemp = cpuCoreMax,
            Disks = BuildDisks(r),
            Fans = BuildFans(r),
        };
    }

    /// <summary>
    /// Накопители LHM (HardwareType "Storage"): "Temperature" (или первая температура), Load "Used Space",
    /// Load "Total Activity", Level "Remaining Life" / "Percentage Used" (NVMe). Порядок как у LHM.
    /// </summary>
    private static List<DiskSnapshot>? BuildDisks(IReadOnlyList<SensorReading> r)
    {
        List<DiskSnapshot>? disks = null;
        var names = new List<string>();
        foreach (var x in r)
            if (x.HardwareType == "Storage" && !names.Contains(x.HardwareName))
                names.Add(x.HardwareName);

        foreach (var name in names)
        {
            float? temp = Find(r, name, "Temperature", "Temperature"), used = null, activity = null, life = null;
            foreach (var x in r)
            {
                if (x.HardwareName != name || x.Value is not { } v || !float.IsFinite(v)) continue;
                if (temp is null && x.SensorType == "Temperature" && v > 0) temp = v;
                else if (x.SensorType == "Load" && x.SensorName == "Used Space") used = v;
                else if (x.SensorType == "Load" && x.SensorName == "Total Activity") activity = v;
                else if (x.SensorType == "Level" && x.SensorName == "Remaining Life") life = v;
                else if (life is null && x.SensorType == "Level" && x.SensorName == "Percentage Used") life = 100 - v;
            }
            (disks ??= []).Add(new DiskSnapshot { Name = name, TempC = temp, UsedPercent = used, ActivityPercent = activity, LifePercent = life });
        }
        return disks;
    }

    private static List<FanSnapshot>? BuildFans(IReadOnlyList<SensorReading> r)
    {
        List<FanSnapshot>? fans = null;
        foreach (var x in r)
            if (x.SensorType == "Fan" && x.Value is { } v && float.IsFinite(v))
                (fans ??= []).Add(new FanSnapshot { Name = x.SensorName, Rpm = v });
        return fans;
    }

    private static readonly string[] GpuTypes = ["GpuNvidia", "GpuAmd", "GpuIntel"];

    private static string? PickGpu(IReadOnlyList<SensorReading> r)
    {
        foreach (var type in GpuTypes)
            foreach (var x in r)
                if (x.HardwareType == type)
                    return x.HardwareName;
        return null;
    }

    /// <summary>Значение сенсора по типу железа ("Cpu") или имени устройства (для GPU).</summary>
    private static float? Find(IReadOnlyList<SensorReading> r, string hardware, string sensorType, string sensorName)
    {
        foreach (var x in r)
            if ((x.HardwareType == hardware || x.HardwareName == hardware) && x.SensorType == sensorType && x.SensorName == sensorName && x.Value is { } v && float.IsFinite(v))
                return v;
        return null;
    }

    private static float? FindFirst(IReadOnlyList<SensorReading> r, string hardware, string sensorType, string[] names, Func<float, bool>? valid = null)
    {
        foreach (var name in names)
            if (Find(r, hardware, sensorType, name) is { } v && (valid is null || valid(v)))
                return v;
        return null;
    }

    private static float? FindMemory(IReadOnlyList<SensorReading> r, string sensorName)
    {
        foreach (var x in r)
            if (x.HardwareType == "Memory" && x.SensorType == "Data" && x.SensorName == sensorName
                && !x.HardwareName.Contains("Virtual", StringComparison.OrdinalIgnoreCase) && x.Value is { } v && float.IsFinite(v))
                return v;
        return null;
    }

    /// <summary>
    /// Частота CPU, МГц. LHM называет сенсоры по-разному: "Core #1" (AMD, старые Intel), "P-Core #1"/"E-Core #1"
    /// (Intel 12-14 поколений и Core Ultra), "Cores (Average)" у части моделей; "Bus Speed" — это не частота ядра.
    /// Порядок: среднее по ядрам от LHM → запасной источник Windows (работает и без драйвера PawnIO).
    /// </summary>
    public static float? CpuClock(IReadOnlyList<SensorReading> r) =>
        Find(r, "Cpu", "Clock", "Cores (Average)") is { } avg && avg > 0 ? avg
        : AverageCoreClock(r) ?? (Find(r, "Cpu", "Clock", WindowsEffectiveClockName) is { } w && w > 0 ? w : null);

    /// <summary>Сенсор LHM — частота одного ядра ("Core #3", "P-Core #1", "E-Core #8", "CPU Core #2").</summary>
    public static bool IsCoreClockName(string name)
    {
        var i = name.IndexOf("Core #", StringComparison.Ordinal);
        if (i < 0) return false;
        var prefix = name[..i].Trim();
        return prefix is "" or "P-" or "E-" or "LP-E-" or "CPU" or "LP E-";
    }

    private static float? AverageCoreClock(IReadOnlyList<SensorReading> r)
    {
        double sum = 0;
        var n = 0;
        foreach (var x in r)
            // < 100 МГц — мусор чтения MSR (ядро в глубоком сне), > 7000 — тоже.
            if (x.HardwareType == "Cpu" && x.SensorType == "Clock" && IsCoreClockName(x.SensorName) && x.Value is { } v && v is > 100 and < 7000)
            {
                sum += v;
                n++;
            }
        return n > 0 ? (float)(sum / n) : null;
    }
}
