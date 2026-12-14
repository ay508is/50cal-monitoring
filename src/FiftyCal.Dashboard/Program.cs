using Avalonia;

namespace FiftyCal.Dashboard;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // Одно окно на пользователя: второй запуск (ярлык в «Пуске») просто поднимает уже открытое.
        using var instance = SingleInstance.TryAcquire();
        if (instance is null)
            return 0;

        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
