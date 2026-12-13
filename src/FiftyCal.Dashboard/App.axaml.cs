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
            window.StartLiveFeed();
            desktop.MainWindow = window;
        }
        base.OnFrameworkInitializationCompleted();
    }
}
