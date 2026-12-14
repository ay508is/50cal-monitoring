namespace FiftyCal.Stress.Workloads;

/// <summary>
/// Нагрузка одного вида. Работает, пока не отменят токен; считает выполненные проверки и найденные ошибки.
/// Ошибка вычислений = результат не совпал с эталоном: на исправном железе такого не бывает никогда.
/// </summary>
public abstract class StressWorkload
{
    private long _checks, _errors;
    private string? _firstError;
    private readonly object _lock = new();

    public abstract string Name { get; }

    /// <summary>На чём идёт нагрузка: число потоков, объём памяти, название видеокарты.</summary>
    public string Device { get; protected set; } = "";

    /// <summary>Сколько блоков проверено (блок = одна сверка с эталоном).</summary>
    public long Checks => Interlocked.Read(ref _checks);
    public long Errors => Interlocked.Read(ref _errors);
    public string? FirstError { get { lock (_lock) return _firstError; } }

    /// <summary>Нагрузка не смогла работать (нет видеокарты D3D11, не хватило памяти, сброс драйвера).</summary>
    public string? Failure { get; protected set; }

    /// <summary>Если сбой похож на сброс видеодрайвера (DXGI_ERROR_DEVICE_REMOVED и т.п.).</summary>
    public bool DeviceLost { get; protected set; }

    public abstract Task RunAsync(CancellationToken ct);

    protected void AddChecks(long n) => Interlocked.Add(ref _checks, n);

    protected void ReportErrors(long n, string detail)
    {
        if (n <= 0) return;
        Interlocked.Add(ref _errors, n);
        lock (_lock) _firstError ??= detail;
    }

    /// <summary>Длинный поток с пониженным приоритетом: окно остаётся отзывчивым, а свободное время ядра всё равно занято.</summary>
    protected static Task StartWorker(Action body, string name) =>
        Task.Factory.StartNew(() =>
        {
            Thread.CurrentThread.Name = name;
            Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
            body();
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
}
