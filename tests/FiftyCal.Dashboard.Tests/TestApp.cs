using Avalonia;
using Avalonia.Headless;
using FiftyCal.Dashboard;

[assembly: AvaloniaTestApplication(typeof(FiftyCal.Dashboard.Tests.TestAppBuilder))]

namespace FiftyCal.Dashboard.Tests;

public static class TestAppBuilder
{
    // Настоящая отрисовка Skia (не заглушка), чтобы можно было снять скриншот окна без Windows.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseSkia()
            .WithInterFont()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
