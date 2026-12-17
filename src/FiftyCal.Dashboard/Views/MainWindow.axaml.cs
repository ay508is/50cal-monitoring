using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using FiftyCal.Core.Live;
using FiftyCal.Dashboard.Services;
using FiftyCal.Dashboard.ViewModels;

namespace FiftyCal.Dashboard.Views;

public sealed partial class MainWindow : Window
{
    /// <summary>Без снимков дольше этого считаем, что служба замолчала (агент шлёт раз в секунду).</summary>
    private static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(5);

    private readonly CancellationTokenSource _cts = new();
    private readonly NetworkMonitor _network = new();
    private readonly ReportScanner _scanner;
    private DispatcherTimer? _timer;
    private DateTimeOffset _lastSnapshot;
    private DateTimeOffset _lastScan;
    private DateTimeOffset _toastUntil;
    private DateTimeOffset _lastUpdateRead;
    private bool _scanning;
    private bool _scanningSessions;
    private DateTimeOffset _lastSessionScan;

    public MainWindow() : this(new MainViewModel(DashboardSettings.Load(), new ReportScanner(), Core.Alerts.AlertSettings.Load()))
    {
    }

    public MainWindow(MainViewModel vm)
    {
        AvaloniaXamlLoader.Load(this);
        ViewModel = vm;
        _scanner = vm.Scanner;
        DataContext = vm;
        vm.CopyToClipboard = text => Clipboard?.SetTextAsync(text) ?? Task.CompletedTask;
        vm.Sessions.CopyToClipboard = vm.CopyToClipboard;
        vm.Games.CopyToClipboard = vm.CopyToClipboard;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.Toast) && vm.Toast is not null)
                _toastUntil = DateTimeOffset.UtcNow.AddSeconds(4);
            if (e.PropertyName == nameof(MainViewModel.Page) && vm.IsSessionsPage)
                _lastSessionScan = default; // открыли страницу: пересканировать сразу
        };

        var title = this.FindControl<Panel>("TitleBar")!;
        title.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && e.ClickCount == 1)
                BeginMoveDrag(e);
        };
        title.DoubleTapped += (_, _) =>
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

        SingleInstance.ActivationRequested += () => Dispatcher.UIThread.Post(() =>
        {
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
        });
    }

    public MainViewModel ViewModel { get; }

    /// <summary>Подключение к службе (тот же канал, что у оверлея), замер сети и поиск отчётов раз в 10 с.</summary>
    public void StartLiveFeed()
    {
        var client = new LiveFeedClient();
        _ = Task.Run(() => client.RunAsync(
            snapshot => Dispatcher.UIThread.Post(() =>
            {
                _lastSnapshot = DateTimeOffset.UtcNow;
                ViewModel.Apply(snapshot);
            }),
            connected => Dispatcher.UIThread.Post(() =>
            {
                if (!connected) ViewModel.SetConnected(false, DateTimeOffset.UtcNow);
            }),
            _cts.Token));

        _timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => Tick());
        _timer.Start();
        Tick();
    }

    private void Tick()
    {
        var now = DateTimeOffset.UtcNow;
        if (_network.Sample() is { } net)
            ViewModel.ApplyNetwork(now, net.Down, net.Up, _network.ActiveAdapter);
        else
            ViewModel.ApplyNetwork(now, null, null, _network.ActiveAdapter);

        if (ViewModel.IsConnected && now - _lastSnapshot > StaleAfter)
            ViewModel.SetConnected(false, now);

        if (ViewModel.Toast is not null && now > _toastUntil)
            ViewModel.Toast = null;

        if (now - _lastUpdateRead > TimeSpan.FromSeconds(2))
        {
            _lastUpdateRead = now;
            ViewModel.Update.Refresh();
        }

        ScanSessions(now);

        if (!_scanning && now - _lastScan > TimeSpan.FromSeconds(10))
        {
            _scanning = true;
            _lastScan = now;
            Task.Run(_scanner.Scan).ContinueWith(t => Dispatcher.UIThread.Post(() =>
            {
                _scanning = false;
                if (t.IsCompletedSuccessfully) ViewModel.ApplyReports(t.Result);
            }));
        }
    }

    /// <summary>Отчёты по сессиям: при открытии окна, при переходе на страницу и раз в 30 с, пока она открыта.</summary>
    private void ScanSessions(DateTimeOffset now)
    {
        if (_scanningSessions) return;
        var due = _lastSessionScan == default || (ViewModel.IsSessionsPage && now - _lastSessionScan > TimeSpan.FromSeconds(30));
        if (!due) return;
        _scanningSessions = true;
        _lastSessionScan = now;
        Task.Run(ViewModel.Sessions.Scanner.Scan).ContinueWith(t => Dispatcher.UIThread.Post(() =>
        {
            _scanningSessions = false;
            if (t.IsCompletedSuccessfully) ViewModel.Sessions.Apply(t.Result);
        }));
    }

    protected override void OnClosed(EventArgs e)
    {
        _timer?.Stop();
        _cts.Cancel();
        base.OnClosed(e);
    }
}
