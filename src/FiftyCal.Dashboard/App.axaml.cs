using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using FiftyCal.Dashboard.Views;

namespace FiftyCal.Dashboard;

public sealed class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow();
            // Оверлей открывает окно сразу на настройках: «Все настройки в Bullet Monitor…».
            var args = desktop.Args ?? [];
            var page = Array.IndexOf(args, "--page");
            if (page >= 0 && page + 1 < args.Length) window.ViewModel.Page = args[page + 1];
            window.ViewModel.RestartRequested = () => Restart(desktop);
            window.StartLiveFeed();
            desktop.MainWindow = window;
        }
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// Смена языка: запускаем новый экземпляр (он подождёт, пока этот освободит «один экземпляр») и закрываемся.
    /// Перезапуск процесса, а не окна: часть подписей (каталоги, планы стресс-теста) собирается один раз.
    /// </summary>
    private static void Restart(IClassicDesktopStyleApplicationLifetime desktop)
    {
        var exe = Environment.ProcessPath;
        if (exe is null) return;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, Program.RestartArg + " --page settings") { UseShellExecute = false });
            desktop.Shutdown();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // Не вышло: язык применится при следующем запуске.
        }
    }
}
