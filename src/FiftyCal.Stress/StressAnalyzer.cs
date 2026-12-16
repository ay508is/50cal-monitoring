using FiftyCal.Core.Localization;
using System.Globalization;

namespace FiftyCal.Stress;

/// <summary>
/// Превращает сырые результаты в заключение: вердикт + находки. Сначала факты (ошибки вычислений, события Windows,
/// авто-стоп), потом оценки по датчикам (троттлинг, неполная нагрузка). Пороги — эвристика, они перечислены в отчёте.
/// </summary>
public static class StressAnalyzer
{
    internal const double EarlySeconds = 15, LateSeconds = 30;

    public static void Analyze(StressResult r)
    {
        foreach (var st in r.Stages) FillSensors(st, r.Samples);
        var f = new List<StressFinding>();
        var c = CultureInfo.InvariantCulture;

        // ---------- Факты: ошибки нагрузок ----------
        foreach (var st in r.Stages)
            foreach (var w in st.Workloads)
            {
                var stage = LocText.Of(StressPlan.StageTitleRu(st.Kind));
                if (w.Errors > 0)
                {
                    var (ru, en) = w.Name switch
                    {
                        "CPU" => (LocText.Of("Процессор ошибся в вычислениях: результат не совпал с эталоном. Так бывает при нестабильном разгоне/андервольте (Curve Optimizer, offset), нехватке напряжения на буст-частоте или перегреве. Это частая причина вылетов игр и синих экранов WHEA."),
                                  "CPU produced wrong results (mismatch against reference). Typical causes: unstable overclock/undervolt (Curve Optimizer, voltage offset), insufficient voltage at boost clocks, overheating. A common cause of game crashes and WHEA BSODs."),
                        "RAM" => (LocText.Of("Ошибки оперативной памяти: прочитано не то, что записано. Частые причины: нестабильный профиль XMP/EXPO или ручные тайминги, неисправный модуль. Проверьте без XMP и запустите MemTest86 на всю ночь."),
                                  "RAM errors: data read back differs from data written. Typical causes: unstable XMP/EXPO profile or manual timings, a faulty module. Retest with XMP disabled and run MemTest86 overnight."),
                        _ => w.Details.TryGetValue("vram_errors", out var ve) && ve != "0" && w.Details.TryGetValue("alu_errors", out var ae) && ae == "0"
                            ? (LocText.Of("Ошибки видеопамяти: записанные в VRAM данные вернулись искажёнными. Обычно это разгон памяти видеокарты или её перегрев; без разгона — возможна неисправность."),
                               "VRAM errors: data written to video memory came back corrupted. Usually a memory overclock or overheating VRAM; at stock settings it may indicate a hardware fault.")
                            : (LocText.Of("Видеокарта ошиблась в вычислениях: повторный расчёт дал другой результат. Причины: разгон/андервольт ядра GPU, перегрев, нестабильный драйвер. Такие ошибки дают артефакты и вылеты игр."),
                               "GPU produced inconsistent compute results. Typical causes: GPU core overclock/undervolt, overheating, unstable driver. Leads to artifacts and game crashes."),
                    };
                    f.Add(new(FindingLevel.Critical, $"{w.Name.ToLowerInvariant()}_errors",
                        LocText.Of("{0}: ошибок {1:N0}. {2} Первая: {3}", stage, w.Errors, ru, w.FirstError),
                        $"{st.Kind} stage: {w.Errors} errors. {en} First: {w.FirstError}"));
                }
                if (w.DeviceLost)
                    f.Add(new(FindingLevel.Critical, "gpu_device_lost",
                        LocText.Of("{0}: видеодрайвер сбросился под нагрузкой. {1}", stage, w.Failure),
                        $"{st.Kind} stage: the GPU driver was reset under load (device removed). {w.Failure}"));
                else if (w.Failure is { } fail)
                    f.Add(new(FindingLevel.Warning, $"{w.Name.ToLowerInvariant()}_not_run",
                        LocText.Of("{0}: нагрузка {1} не запустилась ({2}). Этот компонент не проверен.", stage, w.Name, fail),
                        $"{st.Kind} stage: {w.Name} workload did not run ({fail}). This component was not tested."));
            }

        // ---------- Факты: события Windows ----------
        var whea = r.WindowsEvents.Where(e => e.Provider == "Microsoft-Windows-WHEA-Logger").ToList();
        if (whea.Count > 0)
            f.Add(new(FindingLevel.Critical, "whea_errors",
                LocText.Of("Windows записала аппаратные ошибки WHEA за время теста: {0} (коды {1}). Даже исправленные ошибки под нагрузкой — признак нестабильности CPU, памяти или PCIe.", whea.Count, string.Join(", ", whea.Select(e => e.Id).Distinct())),
                $"Windows logged {whea.Count} WHEA hardware error(s) during the test (event ids {string.Join(", ", whea.Select(e => e.Id).Distinct())}). Even corrected errors under load indicate CPU/RAM/PCIe instability."));
        var tdr = r.WindowsEvents.Where(e => e.Provider is "Display" or "nvlddmkm" or "amdkmdag" or "amdwddmg" or "igfx").ToList();
        if (tdr.Count > 0)
            f.Add(new(FindingLevel.Critical, "gpu_driver_events",
                LocText.Of("Видеодрайвер записал события сбоя/восстановления за время теста: {0} ({1}).", tdr.Count, string.Join(", ", tdr.Select(e => $"{e.Provider} {e.Id}").Distinct())),
                $"The display driver logged {tdr.Count} error/recovery event(s) during the test ({string.Join(", ", tdr.Select(e => $"{e.Provider} {e.Id}").Distinct())})."));
        var fw = r.WindowsEvents.Where(e => e.Provider == "Microsoft-Windows-Kernel-Processor-Power").ToList();
        if (fw.Count > 0)
            f.Add(new(FindingLevel.Warning, "firmware_cpu_limit",
                LocText.Of("Прошивка ограничивала частоту процессора (событий Kernel-Processor-Power 37: {0}): обычно это перегрев или лимит питания ноутбука.", fw.Count),
                $"Firmware limited CPU speed ({fw.Count} Kernel-Processor-Power event 37): usually thermal or power limits."));

        // ---------- Авто-стоп ----------
        switch (r.StopReason)
        {
            case StopReason.CpuOverheat:
            case StopReason.GpuOverheat:
                var at = r.Samples.Count > 0 ? r.Samples[^1].S : 0;
                f.Add(new(FindingLevel.Critical, r.StopReason == StopReason.CpuOverheat ? "cpu_overheat_stop" : "gpu_overheat_stop",
                    LocText.Of("Тест остановлен по температуре: {0}, через {1:0} с от начала. Охлаждение не справляется с полной нагрузкой: проверьте пыль, термопасту, режим вентиляторов, подставку для ноутбука.", r.StopDetail, at),
                    $"Test stopped by the temperature guard: {Translate(r.StopDetail)} after {at.ToString("0", c)} s. Cooling cannot sustain full load: check dust, thermal paste, fan profile, laptop airflow."));
                break;
            case StopReason.NoSensorData:
                f.Add(new(FindingLevel.Warning, "no_sensor_data",
                    LocText.Of("Тест остановлен: служба мониторинга перестала присылать данные ({0}). Без датчиков нагрузку держать опасно.", r.StopDetail),
                    $"Test stopped: the monitoring service stopped sending data ({Translate(r.StopDetail)}). Unsafe to continue without sensors."));
                break;
            case StopReason.BatteryLow:
                f.Add(new(FindingLevel.Warning, "battery_low",
                    LocText.Of("Тест остановлен: {0}. Подключите зарядку и повторите.", r.StopDetail),
                    $"Test stopped: {Translate(r.StopDetail)}. Plug in the charger and retest."));
                break;
            case StopReason.UserCancelled:
                f.Add(new(FindingLevel.Info, "cancelled", LocText.Of("Тест остановлен вручную: выводы только по пройденной части."),
                    "Test was stopped by the user: conclusions cover the completed part only."));
                break;
        }

        // ---------- Оценки по датчикам ----------
        if (!r.System.CpuTempAvailable)
            f.Add(new(FindingLevel.Warning, "no_cpu_temp",
                LocText.Of("Температура CPU недоступна (нужен драйвер PawnIO): авто-стоп по CPU не работал, перегрев процессора не оценён."),
                "CPU temperature was unavailable (PawnIO driver missing): no CPU temperature guard, CPU thermals not assessed."));
        if (r.System.OnBattery)
            f.Add(new(FindingLevel.Warning, "on_battery",
                LocText.Of("Тест шёл от батареи: ноутбук сильно режет мощность без зарядки, результаты занижены. Повторите на зарядке."),
                "Test ran on battery: laptops heavily limit power without the charger; results are not representative."));

        foreach (var st in r.Stages)
        {
            var title = LocText.Of(StressPlan.StageTitleRu(st.Kind));
            if (st.Kind is StressStageKind.Cpu or StressStageKind.Combined
                && st.Sensors.TryGetValue("cpu_clock_mhz", out var clk) && clk.Early is { } e0 && clk.Late is { } l0 && e0 > 0
                && st.ActualSeconds >= EarlySeconds + LateSeconds && l0 < e0 * 0.85f)
            {
                var hot = st.Sensors.TryGetValue("cpu_temp_c", out var t) && t.Max >= r.Limits.CpuMaxC - 4;
                var drop = (1 - l0 / e0) * 100;
                f.Add(hot
                    ? new(FindingLevel.Warning, "cpu_thermal_throttling",
                        LocText.Of("{0}: частота CPU упала на {1:0}% ({2:0} → {3:0} МГц) при температуре до {4:0} °C: тепловой троттлинг. В играх это даёт просадки FPS.", title, drop, e0, l0, t!.Max),
                        $"{st.Kind} stage: CPU clock dropped {drop.ToString("0", c)}% ({e0.ToString("0", c)} → {l0.ToString("0", c)} MHz) at up to {t!.Max.ToString("0", c)} °C: thermal throttling.")
                    : new(FindingLevel.Info, "cpu_power_limit",
                        LocText.Of("{0}: частота CPU снизилась на {1:0}% ({2:0} → {3:0} МГц) без перегрева: сработал лимит мощности (штатно для ноутбуков).", title, drop, e0, l0),
                        $"{st.Kind} stage: CPU clock dropped {drop.ToString("0", c)}% ({e0.ToString("0", c)} → {l0.ToString("0", c)} MHz) without overheating: power limit (normal on laptops)."));
            }
            if (st.Kind is StressStageKind.Cpu or StressStageKind.Combined && st.Sensors.TryGetValue("cpu_temp_c", out var ct))
                f.Add(new(ct.Max >= r.Limits.CpuMaxC - 4 ? FindingLevel.Warning : FindingLevel.Info, $"{st.Kind.ToString().ToLowerInvariant()}_cpu_temp",
                    LocText.Of("{0}: CPU до {1:0} °C, в среднем {2:0} °C.", title, ct.Max, ct.Avg),
                    $"{st.Kind} stage: CPU peak {ct.Max.ToString("0", c)} °C, average {ct.Avg.ToString("0", c)} °C."));
            if (st.Kind is StressStageKind.Gpu or StressStageKind.Combined)
            {
                if (st.Sensors.TryGetValue("gpu_temp_c", out var gt))
                    f.Add(new(gt.Max >= r.Limits.GpuMaxC - 5 ? FindingLevel.Warning : FindingLevel.Info, $"{st.Kind.ToString().ToLowerInvariant()}_gpu_temp",
                        LocText.Of("{0}: GPU до {1:0} °C, в среднем {2:0} °C.", title, gt.Max, gt.Avg),
                        $"{st.Kind} stage: GPU peak {gt.Max.ToString("0", c)} °C, average {gt.Avg.ToString("0", c)} °C."));
                if (st.Sensors.TryGetValue("gpu_load_pct", out var gl) && gl.Avg < 85 && st.ActualSeconds > 20
                    && st.Workloads.All(w => w.Failure is null))
                {
                    var adapter = st.Workloads.Select(w => w.Details.GetValueOrDefault("adapter")).FirstOrDefault(a => !string.IsNullOrEmpty(a));
                    f.Add(new(FindingLevel.Warning, "gpu_underloaded",
                        LocText.Of("{0}: загрузка GPU по датчику в среднем {1:0}%. Возможно, датчик показывает другую видеокарту (тест шёл на «{2}»), или видеокарта ограничена питанием.", title, gl.Avg, adapter),
                        $"{st.Kind} stage: sensor-reported GPU load averaged only {gl.Avg.ToString("0", c)}%. The sensor may track a different GPU than the tested one (\"{adapter}\"), or the GPU is power-limited."));
                }
            }
            if (st.Kind == StressStageKind.Memory)
                foreach (var w in st.Workloads)
                    if (w.Details.TryGetValue("allocated_mb", out var mb) && long.TryParse(mb, c, out var m) && m < 1024 && w.Failure is null)
                        f.Add(new(FindingLevel.Warning, "ram_small_sample",
                            LocText.Of("Проверено только {0} МБ памяти: свободной RAM мало. Закройте программы и повторите.", m),
                            $"Only {m} MB of RAM could be tested: little free memory. Close programs and retest."));
        }

        // ---------- Вердикт ----------
        var critical = f.Any(x => x.Level == FindingLevel.Critical);
        var overheat = r.StopReason is StopReason.CpuOverheat or StopReason.GpuOverheat;
        var unstable = f.Any(x => x.Code is "cpu_errors" or "ram_errors" or "gpu_errors" or "gpu_device_lost" or "whea_errors" or "gpu_driver_events");
        r.Verdict = unstable ? StressVerdict.Unstable
            : overheat ? StressVerdict.Overheating
            : r.StopReason != StopReason.Completed ? StressVerdict.Incomplete
            : critical || f.Any(x => x.Level == FindingLevel.Warning) ? StressVerdict.StableWithWarnings
            : StressVerdict.Stable;
        (r.VerdictTitleRu, r.VerdictTitleEn) = r.Verdict switch
        {
            StressVerdict.Stable => ("Система стабильна", "Stable"),
            StressVerdict.StableWithWarnings => ("Ошибок нет, но есть замечания", "No errors, with warnings"),
            StressVerdict.Unstable => ("Система нестабильна", "Unstable"),
            StressVerdict.Overheating => ("Перегрев: тест остановлен", "Overheating: test stopped"),
            _ => ("Тест не завершён", "Incomplete"),
        };
        r.Findings = [.. f.OrderByDescending(x => x.Level)];
    }

    /// <summary>Подробности авто-стопа уже по-английски (ThermalGuard, StressRunner).</summary>
    private static string? Translate(string? detail) => detail;

    private static void FillSensors(StageResult st, IReadOnlyList<StressSample> samples)
    {
        var s = samples.Where(x => x.Stage == st.Kind).ToList();
        if (s.Count == 0) return;
        Add(st, "cpu_load_pct", s, x => x.CpuLoad);
        Add(st, "cpu_temp_c", s, x => x.CpuTemp);
        Add(st, "cpu_clock_mhz", s, x => x.CpuClock);
        Add(st, "cpu_power_w", s, x => x.CpuPower);
        Add(st, "gpu_load_pct", s, x => x.GpuLoad);
        Add(st, "gpu_temp_c", s, x => x.GpuTemp);
        Add(st, "gpu_hotspot_c", s, x => x.GpuHotSpot);
        Add(st, "gpu_clock_mhz", s, x => x.GpuClock);
        Add(st, "gpu_power_w", s, x => x.GpuPower);
        Add(st, "ram_used_gb", s, x => x.RamUsedGb);
    }

    private static void Add(StageResult st, string key, List<StressSample> s, Func<StressSample, float?> get)
    {
        var pts = s.Where(x => get(x) is not null).Select(x => (x.S, V: get(x)!.Value)).ToList();
        if (pts.Count == 0) return;
        var t0 = s[0].S;
        var t1 = s[^1].S;
        var early = pts.Where(p => p.S - t0 <= EarlySeconds).Select(p => p.V).ToList();
        var late = pts.Where(p => t1 - p.S <= LateSeconds).Select(p => p.V).ToList();
        st.Sensors[key] = new SeriesStats(pts.Min(p => p.V), (float)pts.Average(p => p.V), pts.Max(p => p.V), pts[0].V, pts[^1].V, pts.Count)
        {
            Early = early.Count > 0 ? (float)early.Average() : null,
            Late = late.Count > 0 ? (float)late.Average() : null,
        };
    }
}
