namespace FiftyCal.Overlay;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        // Один оверлей на пользователя: автозапуск + ручной запуск не дают два окна.
        using var mutex = new Mutex(true, @"Local\FiftyCal.Overlay", out var first);
        if (!first) return;

        ApplicationConfiguration.Initialize();
        Application.Run(new OverlayApp());
    }
}
