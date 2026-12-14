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

    /// <summary>
    /// Отдельный поток с самым низким приоритетом (как у Prime95): нагрузка забирает только время, которое больше
    /// никому не нужно. Служба мониторинга, окно и система всегда вытесняют её, иначе под полной нагрузкой служба
    /// не успевала опрашивать датчики (на Ryzen 9 8940HX — пропуски по 6–11 с) и тест останавливался «без данных».
    /// </summary>
    protected static Task StartWorker(Action body, string name) =>
        Task.Factory.StartNew(() =>
        {
            Thread.CurrentThread.Name = name;
            Thread.CurrentThread.IsBackground = true;
            SetIdlePriority();
            body();
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    /// <summary>Windows: THREAD_PRIORITY_IDLE (уровень 1 в обычном классе). Иначе — самый низкий из доступных .NET.</summary>
    internal static void SetIdlePriority()
    {
        Thread.CurrentThread.Priority = ThreadPriority.Lowest;
        if (OperatingSystem.IsWindows()) _ = SetThreadPriority(GetCurrentThread(), ThreadPriorityIdle);
    }

    private const int ThreadPriorityIdle = -15;

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentThread();

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool SetThreadPriority(IntPtr thread, int priority);
}
