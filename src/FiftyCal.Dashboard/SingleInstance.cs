namespace FiftyCal.Dashboard;

/// <summary>
/// Один экземпляр окна на сеанс пользователя. Второй запуск сигналит первому (событие), и тот выходит на передний план.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    private const string Name = "FiftyCal.Dashboard.";
    private readonly Mutex _mutex;
    private readonly EventWaitHandle? _activate;
    private readonly RegisteredWaitHandle? _wait;

    /// <summary>Вызывается (из фонового потока), когда пользователь запустил программу ещё раз.</summary>
    public static event Action? ActivationRequested;

    private SingleInstance(Mutex mutex, EventWaitHandle? activate)
    {
        _mutex = mutex;
        _activate = activate;
        if (activate is not null)
            _wait = ThreadPool.RegisterWaitForSingleObject(activate, (_, _) => ActivationRequested?.Invoke(), null, Timeout.Infinite, false);
    }

    public static SingleInstance? TryAcquire(bool activateExisting = true)
    {
        var user = Environment.UserName;
        var mutex = new Mutex(true, Name + "Mutex." + user, out var created);
        // Именованные события есть только в Windows; на других ОС (сборка и тесты) второй экземпляр просто выходит.
        var activate = OperatingSystem.IsWindows()
            ? new EventWaitHandle(false, EventResetMode.AutoReset, Name + "Activate." + user)
            : null;
        if (created)
            return new SingleInstance(mutex, activate);

        if (activateExisting) activate?.Set();
        activate?.Dispose();
        mutex.Dispose();
        return null;
    }

    public void Dispose()
    {
        _wait?.Unregister(null);
        _activate?.Dispose();
        _mutex.ReleaseMutex();
        _mutex.Dispose();
    }
}
