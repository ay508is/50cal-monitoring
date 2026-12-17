using FiftyCal.Core.Localization;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using Avalonia;
using Avalonia.Media;
using FiftyCal.Core.Alerts;
using FiftyCal.Core.Live;
using FiftyCal.Dashboard.Controls;
using FiftyCal.Dashboard.Services;

namespace FiftyCal.Dashboard.ViewModels;

public sealed record NavItem(string Key, string Title, string IconKey)
{
    public Geometry? Icon => Application.Current?.TryGetResource("Icon." + IconKey, null, out var g) == true ? g as Geometry : null;
}

public sealed class DiskViewModel(string name) : ObservableObject
{
    private string _temp = "—", _used = "—", _activity = "—", _life = "";
    private double _usedPercent;
    private IBrush _tempBrush = Palette.TextDimBrush;

    public string Name { get; } = name;
    public string TempText { get => _temp; set => Set(ref _temp, value); }
    public IBrush TempBrush { get => _tempBrush; set => Set(ref _tempBrush, value); }
    public string UsedText { get => _used; set => Set(ref _used, value); }
    public double UsedPercent { get => _usedPercent; set => Set(ref _usedPercent, value); }
    public string ActivityText { get => _activity; set => Set(ref _activity, value); }
    public string LifeText { get => _life; set => Set(ref _life, value); }
}

/// <summary>
/// Всё состояние окна: последние показания, история для графиков, события и отчёты о сбоях.
/// Вызывается только из UI-потока (снимки агента приходят через Dispatcher).
/// </summary>
public sealed class MainViewModel : ObservableObject
{
    private static readonly int[] RangeMinutes = [1, 5, 15, 60];
    private const int MaxEvents = 200;

    private readonly ReportScanner _scanner;
    private readonly AlertEngine _engine;
    private AlertNotice? _activeAlert;
    private int _moreAlerts;
    private readonly HashSet<string> _knownReports = [];
    private readonly Dictionary<string, (Level Level, DateTimeOffset Time)> _alertRaised = [];
    /// <summary>Тот же уровень по тому же показателю не повторяется в «Событиях» чаще этого.</summary>
    private static readonly TimeSpan AlertRepeat = TimeSpan.FromMinutes(5);

    private string _page = "dashboard";
    private NavItem _selectedNav;
    private bool _isConnected;
    private bool _everConnected;
    private string _cpuName = "CPU", _gpuName = "GPU", _gameName = L.T("Игра не запущена"), _netAdapter = "";
    private string _fansText = "";
    private int _revision, _rangeIndex, _okCount, _warnCount, _critCount;
    private string _systemLoadText = "—", _tempTrendText = "—", _netDownText = "—", _netUpText = "—";
    private string? _toast;
    private bool _hasBattery, _hasGame;

    public MainViewModel(DashboardSettings settings, ReportScanner scanner, AlertSettings? alerts = null, SessionScanner? sessions = null)
    {
        Settings = settings;
        Alerts = alerts ?? new AlertSettings();
        _engine = new AlertEngine(Alerts);
        _scanner = scanner;
        Sessions = new SessionsViewModel(sessions ?? new SessionScanner(), text => Toast = text);
        Games = new GamesViewModel(text => Toast = text, Sessions.Scanner);
        Health = new HealthViewModel(text => Toast = text, Sessions.Scanner);
        _rangeIndex = Math.Max(0, Array.IndexOf(RangeMinutes, settings.ChartMinutes));

        Nav =
        [
            new("dashboard", L.T("Обзор"), "Dashboard"),
            new("cpu", "CPU", "Cpu"),
            new("gpu", L.T("Видеокарта"), "Gpu"),
            new("memory", L.T("Память и диски"), "Disk"),
            new("network", L.T("Сеть"), "Network"),
            new("sessions", L.T("Игровые сессии"), "Gamepad"),
            new("games", L.T("Игры"), "Sliders"),
            new("health", L.T("Здоровье ПК"), "Shield"),
            new("stress", L.T("Стресс-тест"), "Zap"),
            new("reports", L.T("Сбои"), "Logs"),
            new("settings", L.T("Настройки"), "Settings"),
        ];
        _selectedNav = Nav[0];
        Update.Notify = text => Toast = text;
        OpenUpdatesCommand = new RelayCommand(() => Page = "settings");
        Stress = new StressViewModel(this);
        Health.OpenStress = t => { Stress.Apply(t); Page = "stress"; };
        Health.Copy = text => CopyToClipboard?.Invoke(text) ?? Task.CompletedTask;

        SystemLoadSeries = [new("CPU", CpuLoadH, Palette.Accent), new("GPU", GpuLoadH, Palette.Steel, Fill: false)];
        TempSeries = [new("CPU", CpuTempH, Palette.Accent), new("GPU", GpuTempH, Palette.Steel, Fill: false)];
        FpsSeries = [new("FPS", FpsH, Palette.Accent)];
        CpuLoadSeries = [new("CPU", CpuLoadH, Palette.Accent)];
        CpuTempSeries = [new("CPU", CpuTempH, Palette.Accent)];
        CpuPowerSeries = [new("CPU", CpuPowerH, Palette.Copper)];
        CpuClockSeries = [new("CPU", CpuClockH, Palette.Amber)];
        GpuLoadSeries = [new("GPU", GpuLoadH, Palette.Accent)];
        GpuTempSeries = [new("GPU", GpuTempH, Palette.Accent), new("Hot spot", GpuHotH, Palette.Crit, Fill: false)];
        GpuPowerSeries = [new("GPU", GpuPowerH, Palette.Copper)];
        GpuClockSeries = [new("GPU", GpuClockH, Palette.Amber)];
        RamSeries = [new("RAM", RamH, Palette.Accent), new("VRAM", VramH, Palette.Steel, Fill: false)];
        NetSeries = [new(L.T("Приём"), NetDownH, Palette.Accent), new(L.T("Отдача"), NetUpH, Palette.Steel, Fill: false)];
        OkSpark = [new("ok", OkH, Palette.Ok)];
        WarnSpark = [new("warn", WarnH, Palette.Warn)];
        CritSpark = [new("crit", CritH, Palette.Crit)];

        NavigateCommand = new RelayCommand(p => { if (p is string key) Page = key; });
        OpenReportCommand = new RelayCommand(p => { if (p is ReportInfo r) Shell.Open(r.MarkdownPath); });
        RevealReportCommand = new RelayCommand(p => { if (p is ReportInfo r) Shell.Reveal(r.MarkdownPath); });
        CopyReportCommand = new RelayCommand(async p =>
        {
            if (p is not ReportInfo r || CopyToClipboard is null) return;
            try
            {
                await CopyToClipboard(await File.ReadAllTextAsync(r.MarkdownPath));
                Toast = L.T("Отчёт скопирован: вставьте его в чат с ИИ");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Toast = L.T("Не удалось прочитать отчёт: ") + ex.Message;
            }
        });
        OpenReportsFolderCommand = new RelayCommand(() =>
        {
            if (!Shell.Open(_scanner.PrimaryDirectory) && !Shell.Open(Shell.DataDirectory))
                Toast = L.T("Папка с отчётами пока не создана: служба ещё не записала ни одного отчёта");
        });
        OpenDataFolderCommand = new RelayCommand(() =>
        {
            if (!Shell.Open(Shell.DataDirectory)) Toast = L.T("Папка ") + Shell.DataDirectory + L.T(" не найдена");
        });
        StartOverlayCommand = new RelayCommand(() =>
        {
            if (!Shell.Open(Shell.OverlayExe)) Toast = L.T("Оверлей не найден: ") + Shell.OverlayExe;
        });
        RescanCommand = new RelayCommand(() => ApplyReports(_scanner.Scan()));
        SaveSettingsCommand = new RelayCommand(() =>
        {
            Settings.Save();
            // alerts.json читает и оверлей: он подхватит новые пороги сразу.
            Toast = Alerts.Save() ? L.T("Настройки сохранены") : L.T("Не удалось сохранить пороги в ") + AlertSettings.DefaultFilePath;
            _engine.Settings = Alerts;
        });
    }

    public DashboardSettings Settings { get; }

    /// <summary>Пороги и предупреждения (alerts.json, общий с оверлеем). По ним же красятся плитки.</summary>
    public AlertSettings Alerts { get; }

    /// <summary>Раздел «Оверлей» в настройках: пишет overlay.json, оверлей применяет сразу.</summary>
    public OverlaySettingsViewModel Overlay { get; set; } = new();

    /// <summary>Раздел «Обновления»: статус от службы, кнопки «Проверить» и «Установить».</summary>
    public UpdateViewModel Update { get; } = new();
    public ICommand OpenUpdatesCommand { get; }

    /// <summary>Страница «Стресс-тест»: нагрузка, авто-стоп по температуре, заключение для ИИ.</summary>
    public StressViewModel Stress { get; set; }
    public ReportScanner Scanner => _scanner;

    /// <summary>Страница «Игровые сессии».</summary>
    public SessionsViewModel Sessions { get; }

    /// <summary>Страница «Игры»: установленные игры, их настройки графики и профиль драйвера NVIDIA.</summary>
    public GamesViewModel Games { get; set; }
    public HealthViewModel Health { get; set; }
    public string Version => L.T("версия ") + (typeof(MainViewModel).Assembly.GetName().Version?.ToString(3) ?? "?");
    public IReadOnlyList<NavItem> Nav { get; }

    /// <summary>Копирование в буфер обмена даёт окно (нужен TopLevel).</summary>
    public Func<string, Task>? CopyToClipboard { get; set; }

    // ---------- Навигация ----------

    public NavItem SelectedNav
    {
        get => _selectedNav;
        set
        {
            if (value is not null && Set(ref _selectedNav, value))
                Page = value.Key;
        }
    }

    public string Page
    {
        get => _page;
        set
        {
            if (!Set(ref _page, value)) return;
            if (value == "games") Games.EnsureScanned();
            if (value == "health") Health.EnsureLoaded();
            var nav = Nav.FirstOrDefault(n => n.Key == value);
            if (nav is not null && nav != _selectedNav)
            {
                _selectedNav = nav;
                OnPropertyChanged(nameof(SelectedNav));
            }
            foreach (var p in new[] { nameof(IsDashboardPage), nameof(IsCpuPage), nameof(IsGpuPage), nameof(IsMemoryPage), nameof(IsNetworkPage), nameof(IsReportsPage), nameof(IsSessionsPage), nameof(IsGamesPage), nameof(IsHealthPage), nameof(IsSettingsPage), nameof(IsStressPage), nameof(PageTitle) })
                OnPropertyChanged(p);
        }
    }

    public string PageTitle => _selectedNav.Key == "dashboard" ? L.T("Обзор системы") : _selectedNav.Title;
    public bool IsDashboardPage => Page == "dashboard";
    public bool IsCpuPage => Page == "cpu";
    public bool IsGpuPage => Page == "gpu";
    public bool IsMemoryPage => Page == "memory";
    public bool IsNetworkPage => Page == "network";
    public bool IsReportsPage => Page == "reports";
    public bool IsSessionsPage => Page == "sessions";
    public bool IsGamesPage => Page == "games";
    public bool IsHealthPage => Page == "health";
    public bool IsSettingsPage => Page == "settings";
    public bool IsStressPage => Page == "stress";

    public ICommand NavigateCommand { get; }
    public ICommand OpenReportCommand { get; }
    public ICommand RevealReportCommand { get; }
    public ICommand CopyReportCommand { get; }
    public ICommand OpenReportsFolderCommand { get; }
    public ICommand OpenDataFolderCommand { get; }
    public ICommand StartOverlayCommand { get; }
    public ICommand RescanCommand { get; }
    public ICommand SaveSettingsCommand { get; }

    // ---------- Связь с агентом ----------

    public bool IsConnected
    {
        get => _isConnected;
        private set
        {
            if (!Set(ref _isConnected, value)) return;
            OnPropertyChanged(nameof(AgentStatusText));
            OnPropertyChanged(nameof(AgentStatusBrush));
            OnPropertyChanged(nameof(AgentHint));
            OnPropertyChanged(nameof(ShowAgentHint));
        }
    }

    public string AgentStatusText => IsConnected ? L.T("Служба: онлайн") : L.T("Служба: нет связи");
    public IBrush AgentStatusBrush => new SolidColorBrush(IsConnected ? Palette.Ok : Palette.Crit);
    public bool ShowAgentHint => !IsConnected;
    public string AgentHint => _everConnected
        ? L.T("Связь со службой «FiftyCal Monitor» потеряна. Окно подключится само, как только служба снова запустится.")
        : L.T("Ждём данные от службы «FiftyCal Monitor». Если сообщение не пропадает, проверьте, что служба запущена (services.msc).");

    public string? Toast { get => _toast; set => Set(ref _toast, value); }

    public void SetConnected(bool connected, DateTimeOffset now)
    {
        if (connected == IsConnected) return;
        if (connected) _everConnected = true;
        IsConnected = connected;
        Stress.OnConnectionChanged();
        AddEvent(new EventViewModel(now, connected ? Level.Ok : Level.Critical,
            connected ? L.T("Служба мониторинга подключена") : L.T("Связь со службой мониторинга потеряна")));
        if (!connected)
        {
            foreach (var h in AllHistories) h.Add(now, null); // разрыв на графиках
            foreach (var m in AllMetrics) m.Update(null);
            HasGame = false;
            UpdateCounts(now);
            Revision++;
        }
    }

    // ---------- Показатели ----------

    public MetricViewModel CpuLoad { get; } = new(L.T("Загрузка CPU"), "%", "Gauge");
    public MetricViewModel CpuTemp { get; } = new(L.T("Температура CPU"), "°C", "Thermometer");
    public MetricViewModel CpuClock { get; } = new(L.T("Частота CPU"), L.T("МГц"), "Activity");
    public MetricViewModel CpuPower { get; } = new(L.T("Мощность CPU"), L.T("Вт"), "Zap");
    public MetricViewModel GpuLoad { get; } = new(L.T("Загрузка GPU"), "%", "Gauge");
    public MetricViewModel GpuTemp { get; } = new(L.T("Температура GPU"), "°C", "Thermometer");
    public MetricViewModel GpuHotSpot { get; } = new("Hot spot GPU", "°C", "Thermometer");
    public MetricViewModel GpuClock { get; } = new(L.T("Частота GPU"), L.T("МГц"), "Activity");
    public MetricViewModel GpuMemClock { get; } = new(L.T("Частота видеопамяти"), L.T("МГц"), "Activity");
    public MetricViewModel GpuPower { get; } = new(L.T("Мощность GPU"), L.T("Вт"), "Zap");
    public MetricViewModel Ram { get; } = new(L.T("Оперативная память"), L.T("ГБ"), "Memory");
    public MetricViewModel Vram { get; } = new(L.T("Видеопамять"), L.T("ГБ"), "Gpu");
    public MetricViewModel Battery { get; } = new(L.T("Батарея"), "%", "Battery");
    public MetricViewModel Fps { get; } = new("FPS", "", "Gamepad");
    public MetricViewModel FrameTime { get; } = new(L.T("Время кадра"), L.T("мс"), "Clock");
    public MetricViewModel Low1 { get; } = new("1% low", "FPS", "Activity");
    public MetricViewModel Stutters { get; } = new(L.T("Статтеры"), "", "Alert");

    private IEnumerable<MetricViewModel> AllMetrics =>
        [CpuLoad, CpuTemp, CpuClock, CpuPower, GpuLoad, GpuTemp, GpuHotSpot, GpuClock, GpuMemClock, GpuPower, Ram, Vram, Battery, Fps, FrameTime, Low1, Stutters];

    /// <summary>Показатели, которые идут в счётчики «В норме / Внимание / Критично».</summary>
    private IEnumerable<MetricViewModel> StatusMetrics => [CpuTemp, CpuLoad, GpuTemp, GpuHotSpot, GpuLoad, Ram, Vram, Battery];

    public ObservableCollection<DiskViewModel> Disks { get; } = [];
    public bool HasDisks => Disks.Count > 0;

    public string CpuName { get => _cpuName; private set => Set(ref _cpuName, value); }
    public string GpuName { get => _gpuName; private set => Set(ref _gpuName, value); }
    public string GameName { get => _gameName; private set => Set(ref _gameName, value); }
    public bool HasGame { get => _hasGame; private set => Set(ref _hasGame, value); }
    public bool HasBattery { get => _hasBattery; private set => Set(ref _hasBattery, value); }
    public string FansText { get => _fansText; private set => Set(ref _fansText, value); }
    public string NetAdapter { get => _netAdapter; private set => Set(ref _netAdapter, value); }
    public string NetDownText { get => _netDownText; private set => Set(ref _netDownText, value); }
    public string NetUpText { get => _netUpText; private set => Set(ref _netUpText, value); }

    public int OkCount { get => _okCount; private set => Set(ref _okCount, value); }
    public int WarnCount { get => _warnCount; private set => Set(ref _warnCount, value); }
    public int CritCount { get => _critCount; private set => Set(ref _critCount, value); }
    public string SystemLoadText { get => _systemLoadText; private set => Set(ref _systemLoadText, value); }
    public string TempTrendText { get => _tempTrendText; private set => Set(ref _tempTrendText, value); }

    // ---------- История и графики ----------

    public MetricHistory CpuLoadH { get; } = new();
    public MetricHistory GpuLoadH { get; } = new();
    public MetricHistory CpuTempH { get; } = new();
    public MetricHistory GpuTempH { get; } = new();
    public MetricHistory GpuHotH { get; } = new();
    public MetricHistory CpuPowerH { get; } = new();
    public MetricHistory GpuPowerH { get; } = new();
    public MetricHistory CpuClockH { get; } = new();
    public MetricHistory GpuClockH { get; } = new();
    public MetricHistory RamH { get; } = new();
    public MetricHistory VramH { get; } = new();
    public MetricHistory FpsH { get; } = new();
    public MetricHistory NetDownH { get; } = new();
    public MetricHistory NetUpH { get; } = new();
    public MetricHistory OkH { get; } = new(120);
    public MetricHistory WarnH { get; } = new(120);
    public MetricHistory CritH { get; } = new(120);

    private IEnumerable<MetricHistory> AllHistories =>
        [CpuLoadH, GpuLoadH, CpuTempH, GpuTempH, GpuHotH, CpuPowerH, GpuPowerH, CpuClockH, GpuClockH, RamH, VramH, FpsH];

    public IReadOnlyList<ChartSeries> SystemLoadSeries { get; }
    public IReadOnlyList<ChartSeries> TempSeries { get; }
    public IReadOnlyList<ChartSeries> FpsSeries { get; }
    public IReadOnlyList<ChartSeries> CpuLoadSeries { get; }
    public IReadOnlyList<ChartSeries> CpuTempSeries { get; }
    public IReadOnlyList<ChartSeries> CpuPowerSeries { get; }
    public IReadOnlyList<ChartSeries> CpuClockSeries { get; }
    public IReadOnlyList<ChartSeries> GpuLoadSeries { get; }
    public IReadOnlyList<ChartSeries> GpuTempSeries { get; }
    public IReadOnlyList<ChartSeries> GpuPowerSeries { get; }
    public IReadOnlyList<ChartSeries> GpuClockSeries { get; }
    public IReadOnlyList<ChartSeries> RamSeries { get; }
    public IReadOnlyList<ChartSeries> NetSeries { get; }
    public IReadOnlyList<ChartSeries> OkSpark { get; }
    public IReadOnlyList<ChartSeries> WarnSpark { get; }
    public IReadOnlyList<ChartSeries> CritSpark { get; }

    /// <summary>Меняется на каждом тике: графики перерисовываются.</summary>
    public int Revision { get => _revision; private set => Set(ref _revision, value); }

    public string[] RangeOptions { get; } = [L.T("Последняя 1 мин"), L.T("Последние 5 мин"), L.T("Последние 15 мин"), L.T("Последний час")];

    public int RangeIndex
    {
        get => _rangeIndex;
        set
        {
            if (!Set(ref _rangeIndex, Math.Clamp(value, 0, RangeMinutes.Length - 1))) return;
            Settings.ChartMinutes = RangeMinutes[_rangeIndex];
            Settings.Save();
            OnPropertyChanged(nameof(ChartWindowSeconds));
        }
    }

    public double ChartWindowSeconds => RangeMinutes[_rangeIndex] * 60;

    /// <summary>Языки интерфейса: самоназвания, в порядке <see cref="L.Languages"/>.</summary>
    public IReadOnlyList<string> LanguageOptions { get; } = L.Languages.Select(x => x.Name).ToList();

    public int LanguageIndex
    {
        get => Math.Max(0, L.Languages.Select(x => x.Code).ToList().IndexOf(L.Language));
        set
        {
            if (value < 0 || value >= L.Languages.Count) return;
            var code = L.Languages[value].Code;
            if (code == L.Language) return;
            // ui.json читают и окно, и оверлей (оверлей подхватывает смену сразу).
            var ui = UiSettings.Load();
            ui.Language = code;
            ui.Save();
            L.Language = code;
            OnPropertyChanged();
            // Тексты окна берутся при загрузке: перезапускаем окно на странице настроек.
            RestartRequested?.Invoke();
        }
    }

    /// <summary>Перезапуск окна после смены языка (задаёт App; в тестах не задан).</summary>
    public Action? RestartRequested { get; set; }

    public bool AlwaysOnTop
    {
        get => Settings.AlwaysOnTop;
        set
        {
            if (Settings.AlwaysOnTop == value) return;
            Settings.AlwaysOnTop = value;
            Settings.Save();
            OnPropertyChanged();
        }
    }

    // ---------- События и отчёты ----------

    public ObservableCollection<EventViewModel> Events { get; } = [];
    public ObservableCollection<ReportViewModel> Reports { get; } = [];
    public bool HasReports => Reports.Count > 0;
    public bool HasNoReports => Reports.Count == 0;
    public string ReportsFolder => _scanner.PrimaryDirectory;

    /// <summary>Последние события для карточки на «Обзоре».</summary>
    public IEnumerable<EventViewModel> RecentEvents => Events.Take(6);

    private void AddEvent(EventViewModel e)
    {
        var i = 0;
        while (i < Events.Count && Events[i].Time > e.Time) i++;
        Events.Insert(i, e);
        while (Events.Count > MaxEvents) Events.RemoveAt(Events.Count - 1);
        OnPropertyChanged(nameof(RecentEvents));
    }

    public void ApplyReports(IReadOnlyList<ReportInfo> reports)
    {
        var firstScan = _knownReports.Count == 0 && Reports.Count == 0;
        Reports.Clear();
        foreach (var r in reports)
        {
            Reports.Add(new ReportViewModel(r));
            if (_knownReports.Add(r.Directory) && (!firstScan || Reports.Count <= 5))
                AddEvent(new EventViewModel(r.IncidentTime, r.Level == Level.Offline ? Level.Warning : r.Level,
                    r.TypeTitle, string.IsNullOrWhiteSpace(r.Summary) ? r.Reason : r.Summary, OpenReportCommand, r));
        }
        OnPropertyChanged(nameof(HasReports));
        OnPropertyChanged(nameof(HasNoReports));
    }

    // ---------- Применение снимка ----------

    public void Apply(LiveSnapshot s)
    {
        if (IsSettingsPage) Overlay.ApplyLive(s);
        Stress.Observe(s);
        Health.Observe(s);
        var t = s.T;
        var st = Alerts;
        if (!IsConnected) SetConnected(true, t);

        CpuName = s.CpuName ?? "CPU";
        GpuName = s.GpuName ?? L.T("Видеокарта не найдена");

        CpuLoad.Update(s.CpuLoad, "0", DashboardSettings.Above(s.CpuLoad, 95, 101));
        CpuTemp.Update(s.CpuTemp, "0", DashboardSettings.Above(s.CpuTemp, st.CpuTempWarn, st.CpuTempCrit), Pct(s.CpuTemp, 105));
        CpuTemp.Sub = s.CpuTemp is null ? L.T("нужен драйвер PawnIO") : s.CpuCoreMaxTemp is { } cm ? L.F("самое горячее ядро {0:0} °C", cm) : null;
        CpuClock.Update(s.CpuClockMhz, "0", null, Pct(s.CpuClockMhz, 5300));
        CpuClock.Sub = L.T("среднее по ядрам");
        CpuPower.Update(s.CpuPowerW, "0", null, Pct(s.CpuPowerW, 120));

        GpuLoad.Update(s.GpuLoad, "0", Level.Ok);
        GpuTemp.Update(s.GpuTemp, "0", DashboardSettings.Above(s.GpuTemp, st.GpuTempWarn, st.GpuTempCrit), Pct(s.GpuTemp, 100));
        GpuTemp.Sub = s.GpuHotSpot is { } hs ? $"hot spot {hs:0} °C" : null;
        GpuHotSpot.Update(s.GpuHotSpot, "0", DashboardSettings.Above(s.GpuHotSpot, st.GpuHotSpotWarn, st.GpuHotSpotCrit), Pct(s.GpuHotSpot, 110));
        GpuClock.Update(s.GpuClockMhz, "0", null, Pct(s.GpuClockMhz, 3000));
        GpuClock.Sub = s.GpuMemClockMhz is { } mc ? L.F("память {0:0} МГц", mc) : null;
        GpuMemClock.Update(s.GpuMemClockMhz, "0", null, Pct(s.GpuMemClockMhz, 16000));
        GpuPower.Update(s.GpuPowerW, "0", null, Pct(s.GpuPowerW, 140));

        float? ramPct = s.RamUsedGb is { } ru && s.RamTotalGb is > 0 ? ru / s.RamTotalGb * 100 : null;
        Ram.Update(s.RamUsedGb, "0.0", DashboardSettings.Above(ramPct, st.RamWarn, st.RamCrit), ramPct);
        Ram.Sub = s.RamTotalGb is { } rt ? L.F("из {0:0} ГБ · {1:0}%", rt, ramPct) : null;
        float? vramPct = s.VramUsedMb is { } vu && s.VramTotalMb is > 0 ? vu / s.VramTotalMb * 100 : null;
        Vram.Update(s.VramUsedMb / 1024f, "0.0", DashboardSettings.Above(vramPct, st.VramWarn, st.VramCrit), vramPct);
        Vram.Sub = s.VramTotalMb is { } vt ? L.F("из {0:0} ГБ · {1:0}%", vt / 1024f, vramPct) : null;

        HasBattery = s.BatteryPercent is not null;
        var charging = s.BatteryChargeW is not null;
        Battery.Update(s.BatteryPercent, "0", charging ? Level.Ok : DashboardSettings.Below(s.BatteryPercent, st.BatteryWarn, st.BatteryCrit), s.BatteryPercent);
        Battery.Sub = s.BatteryDischargeW is { } d ? L.F("разряд {0:0.0} Вт", d) : charging ? L.F("зарядка {0:0} Вт", s.BatteryChargeW) : L.T("от сети");

        HasGame = s.Fps is not null;
        GameName = s.Game is { } g ? g : L.T("Игра не запущена");
        Fps.Update(s.Fps, "0", s.Fps is < 30 ? Level.Warning : Level.Ok);
        // Генерация кадров (DLSS/FSR FG): плитка показывает родной FPS игры, подпись — FPS на экране.
        Fps.Sub = s.FrameGeneration && s.DisplayedFps is { } shown ? L.F("{0} · с генерацией кадров {1:0}", s.Game, shown) : s.Game;
        FrameTime.Update(s.FrameTimeMs, "0.0");
        Low1.Update(s.Low1Fps, "0", s.Low1Fps is { } l1 && s.Fps is { } f && f > 0 && l1 < f * 0.5f ? Level.Warning : Level.Ok);
        Stutters.Update(s.Stutters, "0", s.Stutters is > 0 ? Level.Warning : Level.Ok);

        ApplyDisks(s.Disks);
        FansText = s.Fans is { Count: > 0 } fans
            ? string.Join("   ", fans.Select(x => L.F("{0}: {1:0} об/мин", x.Name, x.Rpm)))
            : "";

        CpuLoadH.Add(t, s.CpuLoad);
        GpuLoadH.Add(t, s.GpuLoad);
        CpuTempH.Add(t, s.CpuTemp);
        GpuTempH.Add(t, s.GpuTemp);
        GpuHotH.Add(t, s.GpuHotSpot);
        CpuPowerH.Add(t, s.CpuPowerW);
        GpuPowerH.Add(t, s.GpuPowerW);
        CpuClockH.Add(t, s.CpuClockMhz);
        GpuClockH.Add(t, s.GpuClockMhz);
        RamH.Add(t, ramPct);
        VramH.Add(t, vramPct);
        FpsH.Add(t, s.Fps);

        var load = Math.Max(s.CpuLoad ?? 0, s.GpuLoad ?? 0);
        SystemLoadText = s.CpuLoad is null && s.GpuLoad is null ? "—" : $"{load:0}%";
        TempTrendText = s.CpuTemp is null && s.GpuTemp is null ? "—" : $"{Math.Max(s.CpuTemp ?? 0, s.GpuTemp ?? 0):0} °C";

        CheckAlerts(s);
        UpdateCounts(t);
        Revision++;
    }

    public void ApplyNetwork(DateTimeOffset t, float? down, float? up, string? adapter)
    {
        // История в МБ/с: так подписи оси графика читаются без «80000k».
        NetDownH.Add(t, down / (1024f * 1024f));
        NetUpH.Add(t, up / (1024f * 1024f));
        NetDownText = FormatRate(down);
        NetUpText = FormatRate(up);
        NetAdapter = adapter ?? "";
        if (!IsConnected) Revision++;
    }

    private void ApplyDisks(IReadOnlyList<DiskSnapshot>? disks)
    {
        disks ??= [];
        if (Disks.Count != disks.Count || Disks.Select(d => d.Name).Where((n, i) => n != disks[i].Name).Any())
        {
            Disks.Clear();
            foreach (var d in disks) Disks.Add(new DiskViewModel(d.Name));
            OnPropertyChanged(nameof(HasDisks));
        }
        for (var i = 0; i < disks.Count; i++)
        {
            var d = disks[i];
            var vm = Disks[i];
            vm.TempText = d.TempC is { } tc ? $"{tc:0} °C" : "—";
            vm.TempBrush = new SolidColorBrush(Palette.For(d.TempC is null ? Level.Offline
                : DashboardSettings.Above(d.TempC, Alerts.DiskTempWarn, Alerts.DiskTempCrit)));
            vm.UsedPercent = d.UsedPercent ?? 0;
            vm.UsedText = d.UsedPercent is { } u ? L.F("занято {0:0}%", u) : "—";
            vm.ActivityText = d.ActivityPercent is { } a ? L.F("активность {0:0}%", a) : "";
            vm.LifeText = d.LifePercent is { } l ? L.F("ресурс {0:0}%", l) : "";
        }
    }

    /// <summary>
    /// Предупреждения до сбоя: тот же движок, что в оверлее (выдержка, гистерезис, без повторов), плюс WHEA/TDR из службы.
    /// Новые попадают в «События», самое серьёзное из текущих висит плашкой над страницей.
    /// </summary>
    private void CheckAlerts(LiveSnapshot s)
    {
        foreach (var n in _engine.Feed(s))
            AddEvent(new EventViewModel(n.Time, n.Level == AlertLevel.Critical ? Level.Critical : Level.Warning, n.Title, n.Message));
        ActiveAlert = _engine.Worst;
        MoreAlerts = Math.Max(0, _engine.Active.Count - 1);
        // Статтеры не предвещают сбой, но в «Событиях» полезны.
        Alert("stutter", Stutters, s.T, v => L.F("Статтеры в {0}: {1:0} за 10 с", GameName, v));
    }

    public AlertNotice? ActiveAlert
    {
        get => _activeAlert;
        private set
        {
            if (_activeAlert == value) return;
            _activeAlert = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasActiveAlert));
            OnPropertyChanged(nameof(ActiveAlertBrush));
            OnPropertyChanged(nameof(ActiveAlertBackground));
        }
    }

    public bool HasActiveAlert => _activeAlert is not null;
    public int MoreAlerts { get => _moreAlerts; private set { if (Set(ref _moreAlerts, value)) OnPropertyChanged(nameof(MoreAlertsText)); } }
    public string MoreAlertsText => _moreAlerts > 0 ? L.F("и ещё {0}", _moreAlerts) : "";
    public IBrush ActiveAlertBrush => new SolidColorBrush(_activeAlert?.Level == AlertLevel.Critical ? Palette.Crit : Palette.Warn);
    public IBrush ActiveAlertBackground => new SolidColorBrush(_activeAlert?.Level == AlertLevel.Critical ? Color.Parse("#2A1512") : Color.Parse("#2A2112"));

    /// <summary>
    /// Событие пишется, когда показатель доходит до порога. Пока он «болтается» около порога, тот же уровень
    /// повторно не пишется (не чаще раза в 5 минут), а переход «внимание → критично» пишется сразу.
    /// </summary>
    private void Alert(string key, MetricViewModel m, DateTimeOffset t, Func<float, string> text)
    {
        if (m.Level is not (Level.Warning or Level.Critical) || m.Value is not { } v) return;
        if (_alertRaised.TryGetValue(key, out var last) && m.Level <= last.Level && t - last.Time < AlertRepeat) return;
        _alertRaised[key] = (m.Level, t);
        AddEvent(new EventViewModel(t, m.Level, text(v)));
    }

    private void UpdateCounts(DateTimeOffset t)
    {
        int ok = 0, warn = 0, crit = 0;
        foreach (var m in StatusMetrics)
            switch (m.Level)
            {
                case Level.Ok: ok++; break;
                case Level.Warning: warn++; break;
                case Level.Critical: crit++; break;
            }
        OkCount = ok;
        WarnCount = warn;
        CritCount = crit;
        // Мини-графики в карточках статусов: температуры дают «живую» линию, как волны в ките.
        OkH.Add(t, CpuLoad.Value ?? 0);
        WarnH.Add(t, CpuTemp.Value ?? GpuTemp.Value ?? 0);
        CritH.Add(t, GpuHotSpot.Value ?? GpuTemp.Value ?? 0);
    }

    private static float? Pct(float? v, float max) => v is { } x ? x / max * 100 : null;

    internal static string FormatRate(float? bytesPerSec)
    {
        if (bytesPerSec is not { } b) return "—";
        var c = CultureInfo.CurrentCulture;
        return b switch
        {
            >= 1024 * 1024 => (b / 1024 / 1024).ToString(b >= 100 * 1024 * 1024 ? "0" : "0.0", c) + L.T(" МБ/с"),
            >= 1024 => (b / 1024).ToString("0", c) + L.T(" КБ/с"),
            _ => b.ToString("0", c) + L.T(" Б/с"),
        };
    }
}
