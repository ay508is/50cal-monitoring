using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FiftyCal.Dashboard.Controls;
using FiftyCal.Dashboard.Views;

namespace FiftyCal.Dashboard.Tests;

/// <summary>
/// Окно рисуется целиком на демо-данных: ловит ошибки XAML/привязок, а при заданной переменной
/// BULLET_SCREENSHOTS сохраняет PNG каждой страницы (для PR и ручной проверки вида).
/// </summary>
public sealed class ScreenshotTests : IDisposable
{
    private readonly string _reports = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "bullet-tests-" + Guid.NewGuid().ToString("N"));
    private static string? OutDir => Environment.GetEnvironmentVariable("BULLET_SCREENSHOTS");

    [AvaloniaTheory]
    [InlineData("dashboard", 1440, 940)]
    [InlineData("dashboard", 1440, 1460)]
    [InlineData("cpu", 1440, 940)]
    [InlineData("gpu", 1440, 940)]
    [InlineData("memory", 1440, 940)]
    [InlineData("network", 1440, 940)]
    [InlineData("stress", 1440, 1300)]
    [InlineData("reports", 1440, 940)]
    [InlineData("sessions", 1440, 940)]
    [InlineData("sessions", 1440, 1500)]
    [InlineData("games", 1440, 1700)]
    [InlineData("health", 1440, 1700)]
    [InlineData("settings", 1440, 940)]
    [InlineData("settings", 1440, 1900)]
    public void Renders_page(string page, int width, int height)
    {
        var vm = DemoData.CreateViewModel(_reports);
        if (page == "health") vm.Health = DemoHealth.Create(System.IO.Path.Combine(_reports, "health"), withLatest: true);
        vm.Page = page;
        if (page == "health") DemoGames.Pump(() => vm.Health.Tiles.Count > 0 && !vm.Health.IsLoading);
        if (page == "games")
        {
            // Поиск и загрузка настроек идут в фоне: ждём их и выбираем игру на Unreal с конфигом и профилем драйвера.
            DemoGames.Pump(() => vm.Games.HasSelection);
            vm.Games.Selected = vm.Games.Items.First(i => i.Name.StartsWith("S.T.A.L.K.E.R."));
            DemoGames.Pump(() => vm.Games.DriverRows.Count > 0 && vm.Games.HasSettings);
            var power = vm.Games.DriverRows.First(r => r.Def.Id == FiftyCal.Games.Driver.DriverSettingCatalog.PowerMode);
            power.Selected = power.Options.First(o => o.Value == 1);
        }
        var window = new MainWindow(vm) { Width = width, Height = height };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();

        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        Assert.Equal(width, frame!.PixelSize.Width);

        if (OutDir is { } dir)
        {
            Directory.CreateDirectory(dir);
            frame.Save(System.IO.Path.Combine(dir, $"{page}-{width}x{height}.png"));
        }
        window.Close();
    }

    /// <summary>Английский и украинский интерфейс: окно собирается и рисуется на другом языке.</summary>
    [AvaloniaTheory]
    [InlineData("en", "dashboard", 1440, 940)]
    [InlineData("en", "settings", 1440, 1900)]
    [InlineData("en", "stress", 1440, 1300)]
    [InlineData("uk", "dashboard", 1440, 940)]
    [InlineData("uk", "settings", 1440, 1900)]
    [InlineData("uk", "sessions", 1440, 1500)]
    public void Renders_page_in_language(string language, string page, int width, int height)
    {
        var before = FiftyCal.Core.Localization.L.Language;
        FiftyCal.Core.Localization.L.Language = language;
        try
        {
            var vm = DemoData.CreateViewModel(_reports);
            vm.Page = page;
            var window = new MainWindow(vm) { Width = width, Height = height };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            Assert.Equal(language == "en" ? "Settings" : "Налаштування", FiftyCal.Core.Localization.L.T("Настройки"));
            if (OutDir is { } dir)
            {
                Directory.CreateDirectory(dir);
                frame!.Save(System.IO.Path.Combine(dir, $"{language}-{page}-{width}x{height}.png"));
            }
            window.Close();
        }
        finally { FiftyCal.Core.Localization.L.Language = before; }
    }

    /// <summary>Страница сессий видна только на своей вкладке (раньше рисовалась поверх всех страниц).</summary>
    [AvaloniaTheory]
    [InlineData("dashboard", false)]
    [InlineData("cpu", false)]
    [InlineData("reports", false)]
    [InlineData("sessions", true)]
    public void Sessions_page_is_visible_only_on_its_tab(string page, bool visible)
    {
        var vm = DemoData.CreateViewModel(_reports, seconds: 30);
        vm.Page = page;
        var window = new MainWindow(vm) { Width = 1440, Height = 940 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var sessions = window.GetVisualDescendants().OfType<SessionsPage>().Single();
        Assert.Equal(visible, sessions.IsEffectivelyVisible);
        window.Close();
    }

    /// <summary>Настройки оверлея в режиме «одна строка во всю ширину» (предпросмотр строкой).</summary>
    [AvaloniaFact]
    public void Renders_overlay_line_settings()
    {
        var vm = DemoData.CreateViewModel(_reports);
        vm.Page = "settings";
        vm.Overlay.LayoutIndex = 1;
        vm.Overlay.StretchLine = true;
        var window = new MainWindow(vm) { Width = 1440, Height = 1900 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (OutDir is { } dir)
        {
            Directory.CreateDirectory(dir);
            frame!.Save(System.IO.Path.Combine(dir, "settings-overlay-line.png"));
        }
        window.Close();
    }

    /// <summary>Плашка предупреждения над страницей: CPU держит 100 °C и сбрасывает частоту.</summary>
    [AvaloniaFact]
    public void Renders_alert_banner()
    {
        var vm = DemoData.CreateViewModel(_reports);
        var t = DemoData.Now;
        for (var i = 1; i <= 40; i++)
            vm.Apply(new Core.Live.LiveSnapshot { T = t.AddSeconds(i), CpuName = "AMD Ryzen 9 8940HX", CpuTemp = 100, CpuLoad = 95, CpuClockMhz = 3100, GpuTemp = 78, GpuLoad = 97 });
        Assert.True(vm.HasActiveAlert);
        Assert.Contains(vm.Events, e => e.Title == "CPU перегревается");

        var window = new MainWindow(vm) { Width = 1440, Height = 940 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (OutDir is { } dir)
        {
            Directory.CreateDirectory(dir);
            frame!.Save(System.IO.Path.Combine(dir, "alert-banner.png"));
        }
        window.Close();
    }

    /// <summary>Доступно обновление: плашка в меню и карточка «Обновления» в настройках.</summary>
    [AvaloniaFact]
    public void Renders_update_ready()
    {
        var vm = DemoData.CreateViewModel(_reports);
        vm.Page = "settings";
        vm.Update.Apply(new FiftyCal.Core.Update.UpdateStatus
        {
            State = FiftyCal.Core.Update.UpdateState.Ready, CurrentVersion = "0.2.0", AvailableVersion = "0.3.0", AutoInstall = true,
            Notes = "Анализ BSOD по minidump, предупреждения до сбоя, отчёты по играм.",
            ReleaseUrl = "https://github.com/ay508is/50cal-monitoring/releases/tag/v0.3.0",
        });
        var window = new MainWindow(vm) { Width = 1440, Height = 1100 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        Assert.True(vm.Update.CanInstall);
        if (OutDir is { } dir)
        {
            Directory.CreateDirectory(dir);
            frame!.Save(System.IO.Path.Combine(dir, "settings-update-ready.png"));
        }
        window.Close();
    }

    /// <summary>Иконка приложения: рисуется тем же кодом, что логотип в окне. Сохраняется только по запросу.</summary>
    [AvaloniaFact]
    public void Renders_app_icon()
    {
        var dir = Environment.GetEnvironmentVariable("BULLET_ICON_DIR");
        foreach (var size in new[] { 256, 128, 64, 48, 32, 16 })
        {
            var pad = size * 0.1;
            var content = new Border
            {
                Width = size,
                Height = size,
                CornerRadius = new CornerRadius(size * 0.22),
                ClipToBounds = true,
                Background = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                    GradientStops = { new GradientStop(Color.Parse("#23262D"), 0), new GradientStop(Color.Parse("#0E0F12"), 1) },
                },
                BorderBrush = size >= 48 ? new SolidColorBrush(Color.Parse("#40FF6A1A")) : null,
                BorderThickness = new Thickness(size >= 48 ? Math.Max(1, size / 64.0) : 0),
                Child = new Panel
                {
                    Children =
                    {
                        new Ellipse
                        {
                            Width = size * 0.9, Height = size * 0.55, Opacity = 0.55,
                            Fill = new RadialGradientBrush
                            {
                                GradientStops = { new GradientStop(Color.Parse("#AAFF6A1A"), 0), new GradientStop(Color.Parse("#00FF6A1A"), 1) },
                            },
                            RenderTransform = new RotateTransform(-22),
                        },
                        new BulletLogo { Colored = true, Margin = new Thickness(pad) },
                    },
                },
            };
            var window = new Window { Width = size, Height = size, Content = content, Background = Brushes.Transparent, TransparencyLevelHint = [WindowTransparencyLevel.Transparent] };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            if (dir is not null)
            {
                Directory.CreateDirectory(dir);
                frame!.Save(System.IO.Path.Combine(dir, $"icon-{size}.png"));
            }
            window.Close();
        }
    }

    public void Dispose()
    {
        try { Directory.Delete(_reports, true); } catch (IOException) { }
    }
}
