using FiftyCal.Core.Localization;
using System.Diagnostics;
using FiftyCal.Core.Live;
using FiftyCal.Stress.Workloads;

namespace FiftyCal.Stress;

/// <summary>Что показывать в окне, пока тест идёт.</summary>
public sealed record StressProgress
{
    public bool Running { get; init; }
    public int StageIndex { get; init; }
    public int StageCount { get; init; }
    public StressStageKind? Stage { get; init; }
    public double StageElapsed { get; init; }
    public double StageDuration { get; init; }
    public double TotalElapsed { get; init; }
    public double TotalDuration { get; init; }
    public long Errors { get; init; }
    public long Checks { get; init; }
    public string Devices { get; init; } = "";
    public string? Stopping { get; init; }
}

/// <summary>
/// Проводит тест по плану: этапы по очереди, на каждом — свои нагрузки; телеметрия приходит снаружи
/// (<see cref="Observe"/> на каждый снимок службы), по ней работает авто-стоп. В конце — <see cref="StressResult"/>
/// с выводами <see cref="StressAnalyzer"/>.
/// </summary>
public sealed class StressRunner
{
    private readonly StressPlan _plan;
    private readonly StressLimits _limits;
    private readonly Func<StressStageKind, LiveSnapshot?, IReadOnlyList<StressWorkload>> _factory;
    private readonly IStressEventSource? _events;
    private readonly ThermalGuard _guard;
    private readonly object _lock = new();
    private readonly List<StressSample> _samples = [];
    private readonly Stopwatch _clock = new();
    private readonly CancellationTokenSource _userStop = new();
    private LiveSnapshot? _last;
    private double _lastObserveAt = double.NaN;
    private (StopReason Reason, string Detail)? _guardStop;
    private volatile StressProgress _progress = new();
    private IReadOnlyList<StressWorkload> _current = [];
    private StressStageKind? _stage;

    public StressRunner(StressPlan plan, StressLimits limits,
        Func<StressStageKind, LiveSnapshot?, IReadOnlyList<StressWorkload>>? factory = null,
        IStressEventSource? events = null)
    {
        _plan = plan;
        _limits = limits;
        _factory = factory ?? DefaultWorkloads;
        _events = events;
        _guard = new ThermalGuard(limits);
    }

    public StressProgress Progress => _progress;

    /// <summary>Последний снимок до старта: по нему выбирается объём RAM и пишутся сведения о системе.</summary>
    public void Seed(LiveSnapshot? s) { lock (_lock) _last = s; }

    public static IReadOnlyList<StressWorkload> DefaultWorkloads(StressStageKind kind, LiveSnapshot? s) => kind switch
    {
        StressStageKind.Cpu => [new CpuWorkload()],
        StressStageKind.Memory => [new MemoryWorkload(MemoryWorkload.ChooseTarget(s?.RamTotalGb, s?.RamUsedGb))],
        StressStageKind.Gpu => [new GpuWorkload()],
        // Вместе: CPU на всех ядрах, кроме одного (оно кормит видеокарту), и GPU.
        StressStageKind.Combined => [new CpuWorkload(Math.Max(1, Environment.ProcessorCount - 1)), new GpuWorkload()],
        _ => [],
    };

    public void Stop() => _userStop.Cancel();

    /// <summary>Снимок службы. Потокобезопасно; до старта и после конца только запоминается.</summary>
    public void Observe(LiveSnapshot s)
    {
        lock (_lock)
        {
            _last = s;
            if (!_clock.IsRunning) return;
            var sample = ToSample(s, _clock.Elapsed.TotalSeconds, _stage);
            _samples.Add(sample);
            _lastObserveAt = sample.S;
            if (_guardStop is null && _guard.Check(sample) is { } stop) _guardStop = stop;
        }
    }

    internal static StressSample ToSample(LiveSnapshot s, double t, StressStageKind? stage) => new()
    {
        S = Math.Round(t, 1),
        Stage = stage,
        CpuLoad = s.CpuLoad,
        CpuTemp = s.CpuTemp,
        CpuClock = s.CpuClockMhz,
        CpuPower = s.CpuPowerW,
        GpuLoad = s.GpuLoad,
        GpuTemp = s.GpuTemp,
        GpuHotSpot = s.GpuHotSpot,
        GpuClock = s.GpuClockMhz,
        GpuPower = s.GpuPowerW,
        RamUsedGb = s.RamUsedGb,
        VramUsedMb = s.VramUsedMb,
        BatteryPercent = s.BatteryPercent,
        BatteryDischargeW = s.BatteryDischargeW,
    };

    public async Task<StressResult> RunAsync()
    {
        var started = DateTimeOffset.UtcNow;
        LiveSnapshot? first;
        lock (_lock)
        {
            first = _last;
            _clock.Start();
            _lastObserveAt = 0;
        }

        var stages = new List<StageResult>();
        StopReason reason = StopReason.Completed;
        string? detail = null;
        var total = _plan.TotalDuration.TotalSeconds;
        var doneBefore = 0.0;

        for (var i = 0; i < _plan.Stages.Count; i++)
        {
            var stage = _plan.Stages[i];
            LiveSnapshot? snap;
            lock (_lock)
            {
                _stage = stage.Kind;
                snap = _last;
            }
            var workloads = _factory(stage.Kind, snap);
            foreach (var w in workloads.OfType<CpuWorkload>()) w.PrepareReference();
            _current = workloads;

            using var stageCts = CancellationTokenSource.CreateLinkedTokenSource(_userStop.Token);
            var stageStart = _clock.Elapsed.TotalSeconds;
            var tasks = workloads.Select(w => w.RunAsync(stageCts.Token)).ToArray();
            var completed = true;

            while (true)
            {
                var now = _clock.Elapsed.TotalSeconds;
                var inStage = now - stageStart;
                Publish(i, stage, inStage, doneBefore + Math.Min(inStage, stage.Duration.TotalSeconds), total, null);
                if (inStage >= stage.Duration.TotalSeconds) break;
                if (_userStop.IsCancellationRequested)
                {
                    reason = StopReason.UserCancelled;
                    completed = false;
                    break;
                }
                (StopReason, string)? guard;
                lock (_lock)
                {
                    guard = _guardStop;
                    if (guard is null && _limits.SensorTimeoutSeconds > 0 && now - _lastObserveAt > _limits.SensorTimeoutSeconds)
                        guard = (StopReason.NoSensorData, FormattableString.Invariant($"no data from the service for {now - _lastObserveAt:0} s"));
                }
                if (guard is { } g)
                {
                    (reason, detail) = g;
                    completed = false;
                    break;
                }
                // Нагрузка завершилась сама = отказ (нет видеокарты, сброс драйвера): этап дальше не тянем.
                if (tasks.Any(t => t.IsCompleted))
                {
                    completed = false;
                    break;
                }
                await Task.Delay(200).ConfigureAwait(false);
            }

            Publish(i, stage, _clock.Elapsed.TotalSeconds - stageStart, doneBefore + stage.Duration.TotalSeconds, total, L.T("останавливаем нагрузку…"));
            stageCts.Cancel();
            await Task.WhenAny(Task.WhenAll(tasks), Task.Delay(TimeSpan.FromSeconds(15))).ConfigureAwait(false);

            stages.Add(new StageResult
            {
                Kind = stage.Kind,
                PlannedSeconds = stage.Duration.TotalSeconds,
                ActualSeconds = Math.Round(_clock.Elapsed.TotalSeconds - stageStart, 1),
                Completed = completed && workloads.All(w => w.Failure is null),
                Workloads = workloads.Select(Describe).ToList(),
            });
            doneBefore += stage.Duration.TotalSeconds;
            if (reason != StopReason.Completed) break;
        }

        StressSample[] samples;
        lock (_lock)
        {
            _clock.Stop();
            _stage = null;
            samples = [.. _samples];
        }
        _current = [];
        _progress = _progress with { Running = false, Stopping = null };

        var ended = DateTimeOffset.UtcNow;
        string? unavailable = "event source not configured";
        var events = _events?.Read(started, ended, out unavailable) ?? [];

        var result = new StressResult
        {
            PlanId = _plan.Id,
            PlanTitle = _plan.Title,
            StartedUtc = started,
            EndedUtc = ended,
            StopReason = reason,
            StopDetail = detail,
            Limits = _limits,
            System = new SystemInfo
            {
                Cpu = first?.CpuName,
                Gpu = first?.GpuName,
                RamTotalGb = first?.RamTotalGb,
                OnBattery = first?.BatteryDischargeW is not null || samples.Any(s => s.BatteryDischargeW is not null),
                CpuTempAvailable = samples.Any(s => s.CpuTemp is not null),
                GpuTempAvailable = samples.Any(s => s.GpuTemp is not null),
            },
            Stages = stages,
            Samples = samples,
            WindowsEvents = events,
            WindowsEventsUnavailable = unavailable,
        };
        StressAnalyzer.Analyze(result);
        return result;
    }

    private void Publish(int index, StressStage stage, double inStage, double totalElapsed, double total, string? stopping)
    {
        var w = _current;
        _progress = new StressProgress
        {
            Running = true,
            StageIndex = index,
            StageCount = _plan.Stages.Count,
            Stage = stage.Kind,
            StageElapsed = inStage,
            StageDuration = stage.Duration.TotalSeconds,
            TotalElapsed = totalElapsed,
            TotalDuration = total,
            Errors = w.Sum(x => x.Errors),
            Checks = w.Sum(x => x.Checks),
            Devices = string.Join(" · ", w.Select(x => $"{x.Name}: {x.Device}")),
            Stopping = stopping,
        };
    }

    private static WorkloadResult Describe(StressWorkload w)
    {
        var details = new Dictionary<string, string>();
        switch (w)
        {
            case MemoryWorkload m:
                details["allocated_mb"] = (m.AllocatedBytes / (1024 * 1024)).ToString(System.Globalization.CultureInfo.InvariantCulture);
                details["passes"] = m.Passes.ToString(System.Globalization.CultureInfo.InvariantCulture);
                break;
            case GpuWorkload g:
                details["adapter"] = g.AdapterName ?? "";
                details["vram_tested_mb"] = (g.VramTestedBytes / (1024 * 1024)).ToString(System.Globalization.CultureInfo.InvariantCulture);
                details["vram_passes"] = g.VramPasses.ToString(System.Globalization.CultureInfo.InvariantCulture);
                details["vram_errors"] = g.VramErrors.ToString(System.Globalization.CultureInfo.InvariantCulture);
                details["alu_errors"] = g.AluErrors.ToString(System.Globalization.CultureInfo.InvariantCulture);
                details["shader_iterations"] = g.Iterations.ToString(System.Globalization.CultureInfo.InvariantCulture);
                break;
            case CpuWorkload c:
                details["threads"] = c.Threads.ToString(System.Globalization.CultureInfo.InvariantCulture);
                break;
        }
        return new WorkloadResult
        {
            Name = w.Name,
            Device = w.Device,
            Checks = w.Checks,
            Errors = w.Errors,
            FirstError = w.FirstError,
            Failure = w.Failure,
            DeviceLost = w.DeviceLost,
            Details = details,
        };
    }
}
