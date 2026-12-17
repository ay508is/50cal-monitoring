using FiftyCal.Core.Localization;
using System.Diagnostics;
using FiftyCal.Core.Alerts;
using FiftyCal.Core.Live;

namespace FiftyCal.Overlay;

/// <summary>Окно оверлея + значок в трее + подключение к агенту + слежение за файлом настроек.</summary>
internal sealed class OverlayApp : ApplicationContext
{
    // Подписи по-русски: переводятся при каждой сборке меню (язык можно поменять на ходу).
    private static readonly (OverlayPosition Pos, string Title)[] Positions =
    [
        (OverlayPosition.TopLeft, "Слева сверху"), (OverlayPosition.Top, "Сверху по центру"), (OverlayPosition.TopRight, "Справа сверху"),
        (OverlayPosition.Left, "Слева по центру"), (OverlayPosition.Right, "Справа по центру"),
        (OverlayPosition.BottomLeft, "Слева снизу"), (OverlayPosition.Bottom, "Снизу по центру"), (OverlayPosition.BottomRight, "Справа снизу"),
    ];

    private readonly OverlayForm _form;
    private readonly NotifyIcon _tray;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _client;
    private readonly FileSystemWatcher? _watcher;
    private readonly System.Windows.Forms.Timer _reloadDebounce = new() { Interval = 300 };
    /// <summary>Режим мониторов (разрешение, частота) для службы: из сессии 0 она мониторов не видит.</summary>
    private readonly System.Windows.Forms.Timer _displays = new() { Interval = 60_000 };

    /// <summary>Предупреждения до сбоя: тот же движок, что в Bullet Monitor, пороги из alerts.json.</summary>
    private readonly AlertEngine _alerts = new(AlertSettings.Load());
    private static readonly TimeSpan AlertBannerTime = TimeSpan.FromSeconds(20);
    private AlertNotice? _lastNotice;
    /// <summary>Пока замер идёт, раз в секунду спрашиваем службу о ходе и показываем строку поверх игры.</summary>
    private readonly System.Windows.Forms.Timer _bench = new() { Interval = 1000 };
    private bool _benchBusy;

    public OverlayApp()
    {
        var cfg = OverlayConfig.Load();
        if (!File.Exists(OverlayConfig.DefaultFilePath)) cfg.Save();

        _form = new OverlayForm(cfg);
        _tray = new NotifyIcon
        {
            Icon = LoadIcon(),
            Text = $"50cal overlay ({cfg.Hotkey})",
            Visible = true,
            ContextMenuStrip = new ContextMenuStrip(),
        };
        _tray.ContextMenuStrip.Opening += (_, _) => RebuildMenu(_tray.ContextMenuStrip);
        RebuildMenu(_tray.ContextMenuStrip);
        // Клик по значку открывает главное окно (Bullet Monitor); оверлей переключается горячей клавишей или из меню.
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) OpenDashboard(null); };
        _displays.Tick += (_, _) => FiftyCal.Core.Inventory.DisplayProbe.WriteIfChanged();
        _displays.Start();
        FiftyCal.Core.Inventory.DisplayProbe.WriteIfChanged();
        _form.Notice += msg => _tray.ShowBalloonTip(5000, "50cal overlay", msg, ToolTipIcon.Warning);
        _form.BenchmarkHotkey += () => _ = BenchmarkAsync(FiftyCal.Core.Benchmark.BenchmarkProtocol.Toggle);
        _bench.Tick += (_, _) => _ = BenchmarkAsync(FiftyCal.Core.Benchmark.BenchmarkProtocol.Status);

        // Bullet Monitor пишет overlay.json: подхватываем изменения сразу.
        _reloadDebounce.Tick += (_, _) =>
        {
            _reloadDebounce.Stop();
            var fresh = OverlayConfig.Load();
            _form.ApplyConfig(fresh);
            _tray.Text = $"50cal overlay ({fresh.Hotkey})";
            _alerts.Settings = AlertSettings.Load();
            // Язык меняют в Bullet Monitor (ui.json): меню трея пересобирается при открытии, оверлей при следующем снимке.
            L.Language = UiSettings.Load().Language ?? L.DetectSystemLanguage();
        };
        try
        {
            var dir = Path.GetDirectoryName(OverlayConfig.DefaultFilePath)!;
            Directory.CreateDirectory(dir);
            // overlay.json и alerts.json (пороги предупреждений) лежат рядом, следим за обоими.
            _watcher = new FileSystemWatcher(dir, "*.json")
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
            };
            FileSystemEventHandler onChange = (_, e) =>
            {
                if (!IsWatched(e.Name)) return;
                _form.BeginInvoke(() => { _reloadDebounce.Stop(); _reloadDebounce.Start(); });
            };
            _watcher.Changed += onChange;
            _watcher.Created += onChange;
            _watcher.Renamed += (s, e) => onChange(s, e);
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _watcher = null; // без слежения настройки применятся из меню трея или после перезапуска
        }

        // Создаём handle сразу (горячая клавиша и BeginInvoke), окно покажется с первым снимком.
        _ = _form.Handle;

        var client = new LiveFeedClient();
        _client = Task.Run(() => client.RunAsync(OnSnapshot, _form.PostConnection, _cts.Token));
        _tray.BalloonTipClicked += (_, _) => OpenDashboard(_lastNotice is null ? "settings" : "dashboard");
    }

    /// <summary>A/B-замер: клавиша переключает, таймер показывает ход, итог висит 15 с. UI-поток.</summary>
    private async Task BenchmarkAsync(string op)
    {
        if (_benchBusy) return;
        _benchBusy = true;
        try
        {
            var st = await FiftyCal.Core.Benchmark.BenchmarkClient.SendAsync(new() { Op = op });
            var running = st.State == FiftyCal.Core.Benchmark.BenchmarkProtocol.Running;
            if (op == FiftyCal.Core.Benchmark.BenchmarkProtocol.Status && !running && !_bench.Enabled) return;
            _form.ShowAlert(OverlayLayout.BenchmarkRow(st), running ? TimeSpan.FromSeconds(3) : TimeSpan.FromSeconds(15), force: true);
            if (running) _bench.Start(); else _bench.Stop();
        }
        finally { _benchBusy = false; }
    }

    private static bool IsWatched(string? name) =>
        string.Equals(name, Path.GetFileName(OverlayConfig.DefaultFilePath), StringComparison.OrdinalIgnoreCase)
        || string.Equals(name, Path.GetFileName(AlertSettings.DefaultFilePath), StringComparison.OrdinalIgnoreCase)
        || string.Equals(name, Path.GetFileName(UiSettings.DefaultFilePath), StringComparison.OrdinalIgnoreCase);

    /// <summary>Фоновый поток клиента: снимок в оверлей, затем проверка предупреждений в UI-потоке.</summary>
    private void OnSnapshot(LiveSnapshot s)
    {
        _form.PostSnapshot(s);
        if (!_form.IsHandleCreated) return;
        _form.BeginInvoke(() => Notify(_alerts.Feed(s)));
    }

    /// <summary>
    /// Уведомление Windows (через значок в трее) + строка поверх игры. Если сработало несколько правил сразу,
    /// показываем самое серьёзное, остальные перечисляем одной строкой: Windows всё равно покажет только одно.
    /// </summary>
    private void Notify(IReadOnlyList<AlertNotice> notices)
    {
        if (notices.Count == 0) return;
        var st = _alerts.Settings;
        var main = notices.OrderByDescending(n => n.Level).First();
        _lastNotice = main;

        if (st.Toasts)
        {
            var text = main.Message;
            if (!string.IsNullOrEmpty(main.Advice)) text += "\n" + main.Advice;
            var others = notices.Where(n => n != main).Select(n => n.Title).ToList();
            if (others.Count > 0) text = L.T("Ещё: ") + string.Join(", ", others) + ".\n" + text;
            // Балун/тост Windows обрезает длинный текст сам, но не больше ~250 символов.
            if (text.Length > 250) text = text[..249] + "…";
            _tray.ShowBalloonTip(15000, main.Title, text, main.Level == AlertLevel.Critical ? ToolTipIcon.Error : ToolTipIcon.Warning);
        }
        if (st.OverlayBanner)
            _form.ShowAlert(OverlayLayout.AlertRow(main), AlertBannerTime);
    }

    /// <summary>
    /// Иконка-пуля, вшитая в exe. Раньше был SystemIcons.Application: в трее Windows 11 он выглядит как пустой
    /// белый квадрат, и значок оверлея было не узнать.
    /// </summary>
    private static Icon LoadIcon()
    {
        try
        {
            using var stream = typeof(OverlayApp).Assembly.GetManifestResourceStream("FiftyCal.Overlay.bullet.ico");
            if (stream is not null) return new Icon(stream, SystemInformation.SmallIconSize);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException) { }
        return SystemIcons.Application;
    }

    /// <summary>Изменение из меню: сохраняем в файл (его же читает Bullet Monitor) и применяем сразу.</summary>
    private void Change(Action<OverlayConfig> edit)
    {
        var cfg = _form.Config.Clone();
        edit(cfg);
        cfg.Save();
        _form.ApplyConfig(cfg);
    }

    private void RebuildMenu(ContextMenuStrip menu)
    {
        var cfg = _form.Config;
        menu.Items.Clear();
        var open = new ToolStripMenuItem(L.T("Открыть Bullet Monitor"), null, (_, _) => OpenDashboard(null));
        open.Font = new Font(open.Font, FontStyle.Bold);
        menu.Items.Add(open);
        menu.Items.Add(L.F("Показать / скрыть оверлей ({0})", cfg.Hotkey), null, (_, _) => _form.Toggle());
        menu.Items.Add(new ToolStripSeparator());

        var layout = new ToolStripMenuItem(L.T("Вид"));
        layout.DropDownItems.Add(Check(L.T("Блок"), cfg.Layout == OverlayLayoutMode.Block, () => Change(c => c.Layout = OverlayLayoutMode.Block)));
        layout.DropDownItems.Add(Check(L.T("Одна строка"), cfg.Layout == OverlayLayoutMode.Line, () => Change(c => c.Layout = OverlayLayoutMode.Line)));
        layout.DropDownItems.Add(new ToolStripSeparator());
        layout.DropDownItems.Add(Check(L.T("Строка во всю ширину"), cfg.StretchLine, () => Change(c => c.StretchLine = !c.StretchLine)));
        layout.DropDownItems.Add(Check(L.T("Подписи групп"), cfg.ShowLabels, () => Change(c => c.ShowLabels = !c.ShowLabels)));
        menu.Items.Add(layout);

        var pos = new ToolStripMenuItem(L.T("Положение"));
        foreach (var (p, title) in Positions)
            pos.DropDownItems.Add(Check(L.T(title), cfg.Position == p, () => Change(c => c.Position = p)));
        menu.Items.Add(pos);

        var metrics = new ToolStripMenuItem(L.T("Метрики"));
        var enabled = cfg.EffectiveMetrics;
        foreach (var m in OverlayConfig.Catalog)
        {
            var on = enabled.Contains(m.Id);
            var item = Check(L.T(m.Title), on, () => Change(c =>
            {
                var list = c.EffectiveMetrics.ToList();
                if (on) list.Remove(m.Id);
                else
                {
                    // Новую метрику ставим по порядку каталога, рядом со своей группой.
                    var order = OverlayConfig.Catalog.Select(x => x.Id).ToList();
                    var idx = list.FindIndex(x => order.IndexOf(x) > order.IndexOf(m.Id));
                    list.Insert(idx < 0 ? list.Count : idx, m.Id);
                }
                c.Metrics = list;
            }));
            metrics.DropDownItems.Add(item);
        }
        menu.Items.Add(metrics);

        var theme = new ToolStripMenuItem(L.T("Тема"));
        foreach (var name in OverlayConfig.Themes.Keys.Append(OverlayConfig.CustomTheme))
            theme.DropDownItems.Add(Check(name == OverlayConfig.CustomTheme ? L.T("Свои цвета") : name, cfg.Theme == name, () => Change(c => c.Theme = name)));
        menu.Items.Add(theme);

        var size = new ToolStripMenuItem(L.T("Размер шрифта"));
        foreach (var pt in new[] { 8f, 9f, 10f, 11f, 12f, 14f, 16f, 18f })
            size.DropDownItems.Add(Check($"{pt:0} pt", Math.Abs(cfg.FontSize - pt) < 0.1f, () => Change(c => c.FontSize = pt)));
        menu.Items.Add(size);

        var bg = new ToolStripMenuItem(L.T("Подложка"));
        foreach (var (op, title) in new[] { (0f, L.T("Нет")), (0.3f, "30%"), (0.55f, "55%"), (0.8f, "80%"), (1f, L.T("Сплошная")) })
            bg.DropDownItems.Add(Check(title, Math.Abs(cfg.BackgroundOpacity - op) < 0.02f, () => Change(c => c.BackgroundOpacity = op)));
        menu.Items.Add(bg);

        var alerts = new ToolStripMenuItem(L.T("Предупреждения"));
        var ast = _alerts.Settings;
        alerts.DropDownItems.Add(Check(L.T("Предупреждать о проблемах"), ast.Enabled, () => ChangeAlerts(a => a.Enabled = !a.Enabled)));
        alerts.DropDownItems.Add(Check(L.T("Уведомления Windows"), ast.Toasts, () => ChangeAlerts(a => a.Toasts = !a.Toasts)));
        alerts.DropDownItems.Add(Check(L.T("Строка поверх игры"), ast.OverlayBanner, () => ChangeAlerts(a => a.OverlayBanner = !a.OverlayBanner)));
        alerts.DropDownItems.Add(new ToolStripSeparator());
        alerts.DropDownItems.Add(L.T("Пороги в Bullet Monitor…"), null, (_, _) => OpenDashboard("settings"));
        menu.Items.Add(alerts);

        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(L.T("Все настройки в Bullet Monitor…"), null, (_, _) => OpenDashboard("settings"));
        menu.Items.Add(L.T("Выход"), null, (_, _) => ExitThread());
    }

    private void ChangeAlerts(Action<AlertSettings> edit)
    {
        var a = _alerts.Settings.Clone();
        edit(a);
        a.Save();
        _alerts.Settings = a;
    }

    private static ToolStripMenuItem Check(string title, bool on, Action click)
    {
        var item = new ToolStripMenuItem(title) { Checked = on };
        item.Click += (_, _) => click();
        return item;
    }

    /// <summary>Открывает Bullet Monitor (если уже открыт, он сам поднимет своё окно). page = null: без смены страницы.</summary>
    private void OpenDashboard(string? page)
    {
        var dash = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "Dashboard", "FiftyCal.Dashboard.exe"));
        try
        {
            if (File.Exists(dash))
                Process.Start(new ProcessStartInfo(dash, page is null ? "" : "--page " + page) { UseShellExecute = true });
            else
                Process.Start(new ProcessStartInfo(OverlayConfig.DefaultFilePath) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            _tray.ShowBalloonTip(5000, "50cal overlay", L.T("Не удалось открыть настройки: ") + ex.Message, ToolTipIcon.Warning);
        }
    }

    protected override void ExitThreadCore()
    {
        _cts.Cancel();
        try { _client.Wait(TimeSpan.FromSeconds(1)); } catch { /* выходим всё равно */ }
        _watcher?.Dispose();
        _reloadDebounce.Dispose();
        _displays.Dispose();
        _bench.Dispose();
        _tray.Visible = false;
        _tray.Dispose();
        _form.Close();
        _form.Dispose();
        base.ExitThreadCore();
    }
}
