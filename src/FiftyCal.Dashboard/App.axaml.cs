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
            window.StartLiveFeed();
            desktop.MainWindow = window;
        }
        base.OnFrameworkInitializationCompleted();
    }
}
