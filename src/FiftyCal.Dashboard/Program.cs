using Avalonia;

namespace FiftyCal.Dashboard;

internal static class Program
{
    /// <summary>Аргумент перезапуска после смены языка.</summary>
    public const string RestartArg = "--restarted";

    [STAThread]
    public static int Main(string[] args)
    {
        // Одно окно на пользователя: второй запуск (ярлык в «Пуске») просто поднимает уже открытое.
        // После смены языка старый процесс ещё закрывается: ждём его до 10 с вместо того, чтобы просто выйти.
        var instance = SingleInstance.TryAcquire(activateExisting: !args.Contains(RestartArg));
        for (var i = 0; instance is null && args.Contains(RestartArg) && i < 40; i++)
        {
            Thread.Sleep(250);
            instance = SingleInstance.TryAcquire(activateExisting: false);
        }
        if (instance is null)
            return 0;
        using var _ = instance;
        // Режим мониторов для службы (она их не видит); оверлей обновляет файл раз в минуту.
        ThreadPool.QueueUserWorkItem(_ => FiftyCal.Core.Inventory.DisplayProbe.WriteIfChanged());

        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
