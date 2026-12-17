using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using Avalonia.Media;
using Avalonia.Threading;
using FiftyCal.BlackBox.Events;
using FiftyCal.Core.Latency;
using FiftyCal.Core.Live;
using FiftyCal.Core.Localization;
using FiftyCal.Dashboard.Controls;
using FiftyCal.Dashboard.Services;
using FiftyCal.Health;

namespace FiftyCal.Dashboard.ViewModels;

public sealed record HealthTile(string Title, string Value, string Sub, IBrush Brush);
public sealed record HealthRow(string Left, string Middle, string Right, IBrush Brush);

/// <summary>
/// Страница «Здоровье ПК»: индекс истории (SQLite) по отчётам сессий, стресс-тестам, журналу Windows и SSD; тренды
/// охлаждения при той же мощности, аппаратные ошибки, режимы питания ноутбука и проверка задержек драйверов.
/// </summary>
public sealed class HealthViewModel : ObservableObject
{
    private readonly Action<string> _toast;
    private readonly SessionScanner _sessions;
    private readonly string _dbPath;
    private readonly Func<IEventSource?> _events;
    private readonly string? _stressRoot;
    private readonly Func<int, Task<DriverLatencyReport>> _runLatency;
    private readonly Func<DriverLatencyReport?> _latestLatency;
    private readonly Func<DateTimeOffset> _now;
    private readonly object _dbLock = new();
    private DateTimeOffset _lastDisks = DateTimeOffset.MinValue;
    private bool _loading, _loaded, _latencyRunning;
    private string _status = "", _coolingText = "", _latencyText = "";

    public HealthViewModel(Action<string> toast, SessionScanner sessions, string? dbPath = null, Func<IEventSource?>? events = null,
        string? stressRoot = null, Func<int, Task<DriverLatencyReport>>? runLatency = null, Func<DriverLatencyReport?>? latestLatency = null,
        Func<DateTimeOffset>? now = null)
    {
        _toast = toast;
        _sessions = sessions;
        _dbPath = dbPath ?? HistoryDb.DefaultPath;
        _events = events ?? (() => OperatingSystem.IsWindows() ? new WindowsEventLogSource() : null);
        _stressRoot = stressRoot ?? FiftyCal.Stress.StressReportWriter.DefaultDirectory;
        _runLatency = runLatency ?? (s => DriverLatencyProtocol.RunAsync(s));
        _latestLatency = latestLatency ?? (() => DriverLatencyProtocol.LoadLatest());
        _now = now ?? (() => DateTimeOffset.UtcNow);
        RefreshCommand = new RelayCommand(() => _ = LoadAsync());
        LatencyCommand = new RelayCommand(() => _ = RunLatencyAsync());
    }

    public ICommand RefreshCommand { get; }
    public ICommand LatencyCommand { get; }
    public ICommand SmartTestCommand => _smartCommand ??= new RelayCommand(() => { if (_smart is { } t) OpenStress?.Invoke(t); });
    public ICommand CopyPassportCommand => _copyCommand ??= new RelayCommand(() => _ = CopyPassportAsync());
    private ICommand? _smartCommand, _copyCommand;

    /// <summary>Открыть стресс-тест с выбранными этапами (задаёт главное окно).</summary>
    public Action<SmartTest>? OpenStress { get; set; }
    /// <summary>Копирование в буфер обмена (задаёт главное окно).</summary>
    public Func<string, Task>? Copy { get; set; }

    private SmartTest? _smart;
    private string _passport = "", _smartText = "", _upgradeSummary = "";
    public string SmartTestText { get => _smartText; private set => Set(ref _smartText, value); }
    public bool HasSmartTest => _smart is not null;
    public string UpgradeSummary { get => _upgradeSummary; private set => Set(ref _upgradeSummary, value); }
    public ObservableCollection<SessionFindingViewModel> Upgrade { get; } = [];
    public ObservableCollection<HealthRow> GameRows { get; } = [];
    public bool HasGameRows => GameRows.Count > 0;

    public ObservableCollection<HealthTile> Tiles { get; } = [];
    public ObservableCollection<SessionFindingViewModel> Findings { get; } = [];
    public ObservableCollection<HealthRow> Weeks { get; } = [];
    public ObservableCollection<HealthRow> Disks { get; } = [];
    public ObservableCollection<HealthRow> Stress { get; } = [];
    public ObservableCollection<HealthRow> PowerModes { get; } = [];
    public ObservableCollection<HealthRow> LatencyRows { get; } = [];

    public string Status { get => _status; private set => Set(ref _status, value); }
    public string CoolingText { get => _coolingText; private set => Set(ref _coolingText, value); }
    public string LatencyText { get => _latencyText; private set => Set(ref _latencyText, value); }
    public bool IsLoading { get => _loading; private set => Set(ref _loading, value); }
    public bool LatencyRunning { get => _latencyRunning; private set { if (Set(ref _latencyRunning, value)) OnPropertyChanged(nameof(CanRunLatency)); } }
    public bool CanRunLatency => !_latencyRunning;
    public bool HasDisks => Disks.Count > 0;
    public bool HasStress => Stress.Count > 0;
    public bool HasPowerModes => PowerModes.Count > 0;
    public bool HasLatency => LatencyRows.Count > 0;

    public void EnsureLoaded()
    {
        if (!_loaded && !_loading) _ = LoadAsync();
        if (LatencyRows.Count == 0 && _latestLatency() is { } r) ShowLatency(r);
    }

    public async Task LoadAsync()
    {
        if (IsLoading) return;
        IsLoading = true;
        Status = L.T("Обновляем историю...");
        try
        {
            var now = _now();
            var (report, sync, upgrade) = await Task.Run(() =>
            {
                lock (_dbLock)
                {
                    using var db = HistoryDb.Open(_dbPath);
                    var r = new HistoryIndexer(db).Sync(_sessions.Roots, _stressRoot, _events(), now);
                    List<FiftyCal.Sessions.GameSession> all;
                    try { all = _sessions.Scan(); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { all = []; }
                    return (PcHealthAnalyzer.Analyze(db, now), r, UpgradeAdvisor.Analyze(all, now));
                }
            });
            Show(report);
            ShowUpgrade(upgrade, report);
            _loaded = true;
            Status = L.F("Сессий за полгода: {0}. Новых в истории: сессий {1}, стресс-тестов {2}, событий Windows {3}.", report.SessionCount, sync.Sessions, sync.Stress, sync.Events);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException or InvalidOperationException)
        {
            Status = L.T("История недоступна: ") + e.Message;
        }
        finally { IsLoading = false; }
    }

    /// <summary>SSD: ресурс и температура раз в час из живых данных (в журнал истории, по дню на диск).</summary>
    public void Observe(LiveSnapshot s)
    {
        if (s.Disks is not { Count: > 0 } disks || s.T - _lastDisks < TimeSpan.FromHours(1)) return;
        _lastDisks = s.T;
        var rows = disks.Where(d => d.LifePercent is not null || d.TempC is not null).Select(d => new DiskRow(s.T, d.Name, d.LifePercent, d.TempC)).ToList();
        if (rows.Count == 0) return;
        _ = Task.Run(() =>
        {
            try
            {
                lock (_dbLock)
                {
                    using var db = HistoryDb.Open(_dbPath);
                    foreach (var r in rows) db.Add(r);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException) { }
        });
    }

    private void Show(PcHealthReport h)
    {
        var month = h.Weeks.Where(w => w.Start >= h.Time.AddDays(-35)).ToList();
        Tiles.Clear();
        int whea = month.Sum(w => w.WheaCorrected + w.WheaFatal), tdr = month.Sum(w => w.GpuTdr), bsod = month.Sum(w => w.Bsod + w.UnexpectedShutdowns);
        Tiles.Add(new HealthTile(L.T("Игровых сессий"), h.SessionCount.ToString(CultureInfo.InvariantCulture), L.T("за полгода"), Palette.TextDimBrush));
        Tiles.Add(new HealthTile(L.T("Ошибки железа (WHEA)"), whea.ToString(CultureInfo.InvariantCulture), L.T("за месяц"), Brush(whea > 0 ? Palette.Warn : Palette.Ok)));
        Tiles.Add(new HealthTile(L.T("Сбросы драйвера видеокарты"), tdr.ToString(CultureInfo.InvariantCulture), L.T("за месяц"), Brush(tdr > 1 ? Palette.Warn : Palette.Ok)));
        Tiles.Add(new HealthTile(L.T("Синие экраны и аварийные выключения"), bsod.ToString(CultureInfo.InvariantCulture), L.T("за месяц"), Brush(bsod > 0 ? Palette.Warn : Palette.Ok)));

        Findings.Clear();
        if (h.Findings.Count == 0)
            Findings.Add(new SessionFindingViewModel(L.T("Тревожных признаков нет: аппаратных ошибок, ухудшения охлаждения и износа SSD не видно."), Brush(Palette.Ok), L.T("Норма")));
        foreach (var f in h.Findings)
            Findings.Add(new SessionFindingViewModel(L.Pick(f.TextRu, f.Text, f.TextUk),
                Brush(f.Severity switch { "critical" => Palette.Crit, "warning" => Palette.Warn, _ => Palette.Steel }),
                f.Severity switch { "critical" => L.T("Критично"), "warning" => L.T("Внимание"), _ => L.T("Инфо") }));

        CoolingText = string.Join("\n", new[] { h.CpuCooling, h.GpuCooling }.Where(c => c is not null).Select(c => L.F(
            "{0}: {1:dd.MM} — {2:0} °C при {3:0} Вт, сейчас {4:0} °C при {5:0} Вт ({6}{7:0.#} °C)",
            c!.Part, c.EarlyFrom.ToLocalTime(), c.EarlyTempC, c.EarlyPowerW, c.LateTempC, c.LatePowerW, c.DeltaC >= 0 ? "+" : "", c.DeltaC)));
        if (CoolingText.Length == 0)
            CoolingText = L.T("Для тренда охлаждения нужно хотя бы 6 сессий по 10 минут с похожей мощностью и 3 недели между первыми и последними.");

        Weeks.Clear();
        foreach (var w in h.Weeks.Where(w => w.Sessions > 0 || w.WheaCorrected + w.WheaFatal + w.GpuTdr + w.Bsod + w.UnexpectedShutdowns > 0).Reverse())
        {
            var errors = new List<string>();
            if (w.WheaCorrected + w.WheaFatal > 0) errors.Add($"WHEA {w.WheaCorrected + w.WheaFatal}");
            if (w.GpuTdr > 0) errors.Add($"TDR {w.GpuTdr}");
            if (w.Bsod > 0) errors.Add(L.F("BSOD {0}", w.Bsod));
            if (w.UnexpectedShutdowns > 0) errors.Add(L.F("выключений {0}", w.UnexpectedShutdowns));
            Weeks.Add(new HealthRow(L.F("с {0:dd.MM}", w.Start.ToLocalTime()),
                L.F("сессий {0} · CPU {1} °C · GPU {2} °C", w.Sessions, N(w.CpuTempAvg), N(w.GpuTempAvg)),
                errors.Count == 0 ? L.T("без ошибок") : string.Join(", ", errors), Brush(errors.Count == 0 ? Palette.TextDim : Palette.Warn)));
        }

        Disks.Clear();
        foreach (var d in h.Disks)
            Disks.Add(new HealthRow(d.Name, d.LifePercent is { } l ? L.F("ресурс {0:0}%", l) + (d.LifeMonthAgo is { } m ? L.F(" (месяц назад {0:0}%)", m) : "") : L.T("ресурс не сообщает"),
                d.TempMaxC is { } t ? L.F("до {0:0} °C", t) : "", Brush(d.LifePercent is <= 30 ? Palette.Warn : Palette.TextDim)));

        Stress.Clear();
        foreach (var s in h.Stress)
            Stress.Add(new HealthRow(s.Start.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture), s.Plan,
                (s.Verdict switch { "Stable" => L.T("стабильно"), "StableWithWarnings" => L.T("стабильно с оговорками"), "Unstable" => L.T("ошибки"), _ => s.Verdict })
                + $" · CPU {N(s.CpuTempMax)} °C · GPU {N(s.GpuTempMax)} °C",
                Brush(s.Verdict == "Unstable" ? Palette.Crit : s.Verdict == "Stable" ? Palette.Ok : Palette.TextDim)));

        PowerModes.Clear();
        foreach (var m in h.PowerModes.GroupBy(x => x.Game).Where(g => g.Count() >= 2).SelectMany(g => g))
            PowerModes.Add(new HealthRow(Path.GetFileNameWithoutExtension(m.Game), PcHealthAnalyzer.ModeText(m.Mode, L.Language),
                L.F("{0} FPS, 1% low {1} · CPU до {2} °C · запусков {3}", N(m.AvgFps), N(m.Low1Fps), N(m.CpuTempMax), m.Runs), Palette.TextDimBrush));

        foreach (var p in new[] { nameof(HasDisks), nameof(HasStress), nameof(HasPowerModes) }) OnPropertyChanged(p);
    }

    private void ShowUpgrade(UpgradeReport u, PcHealthReport h)
    {
        _passport = PerformancePassport.Markdown(u, h);
        _smart = SmartTests.Recommend(h);
        SmartTestText = _smart is { } t
            ? L.Pick(t.Loc.Ru, t.Text, t.Loc.Uk) + " " + L.F("Этапы: {0}.", string.Join(", ", new[] { t.Cpu ? L.T("процессор") : null, t.Memory ? L.T("память") : null, t.Gpu ? L.T("видеокарта") : null, t.Combined ? L.T("всё вместе") : null }.Where(x => x is not null)))
            : L.T("По истории поводов для стресс-теста нет.");
        Upgrade.Clear();
        foreach (var a in u.Advice)
            Upgrade.Add(new SessionFindingViewModel(L.Pick(a.Loc.Ru, a.Text, a.Loc.Uk), Brush(a.Priority == 0 ? Palette.Warn : a.Priority == 1 ? Palette.Accent : Palette.Steel),
                a.Priority switch { 0 => L.T("Сначала"), 1 => L.T("Главное"), 2 => L.T("Также"), _ => L.T("Итог") }));
        UpgradeSummary = u.Advice.Count == 0
            ? L.T("Нужно хотя бы 3 игровые сессии от 5 минут, чтобы понять, что ограничивает этот ПК.")
            : L.F("По {0:0.#} ч игр за 90 дней: упор в видеокарту {1}, в процессор {2} игрового времени. Прогнозов FPS нет — только то, что видно в логах.", u.Hours, Pct(u.GpuBoundShare), Pct(u.CpuBoundShare));
        GameRows.Clear();
        foreach (var g in u.Games.Take(8))
            GameRows.Add(new HealthRow(g.Game, L.F("сессий {0} · {1:0.#} ч · {2} FPS, 1% low {3}", g.Sessions, g.Hours, N(g.AvgFps), N(g.Low1Fps)),
                g.Bound switch { "gpu" => L.T("упор в видеокарту"), "cpu" => L.T("упор в процессор"), "other" => L.T("упор в ограничитель FPS или V-Sync"), _ => "" }, Palette.TextDimBrush));
        foreach (var p in new[] { nameof(HasSmartTest), nameof(HasGameRows) }) OnPropertyChanged(p);
    }

    private static string Pct(double? v) => v is { } x ? (x * 100).ToString("0", CultureInfo.InvariantCulture) + "%" : "—";

    private async Task CopyPassportAsync()
    {
        if (_passport.Length == 0 || Copy is null) return;
        await Copy(_passport);
        _toast(L.T("Паспорт производительности скопирован: вставьте его в чат с ИИ или на форум."));
    }

    public async Task RunLatencyAsync()
    {
        if (LatencyRunning) return;
        LatencyRunning = true;
        LatencyText = L.F("Идёт проверка {0} с: лучше всего — во время игры или когда слышны щелчки звука...", DriverLatencyProtocol.DefaultSeconds);
        try
        {
            var r = await _runLatency(DriverLatencyProtocol.DefaultSeconds);
            if (r.ErrorCode is { } code)
            {
                LatencyText = code switch
                {
                    "service-unavailable" => L.T("Служба «FiftyCal Monitor» недоступна: проверка задержек идёт через неё (нужны права администратора)."),
                    "busy" => L.T("Проверка уже идёт."),
                    _ => L.T("Проверка не удалась: ") + r.Error,
                };
                return;
            }
            ShowLatency(r);
        }
        finally { LatencyRunning = false; }
    }

    private void ShowLatency(DriverLatencyReport r)
    {
        LatencyRows.Clear();
        foreach (var d in r.Drivers.Take(8))
            LatencyRows.Add(new HealthRow(d.Driver, L.F("DPC {0}, ISR {1}, всего {2:0.#} мс", d.Dpcs, d.Isrs, d.TotalMs),
                L.F("максимум {0:0.###} мс · дольше 0,5 мс: {1}", d.MaxMs, d.Over05Ms), Brush(d.MaxMs >= 2 ? Palette.Crit : d.MaxMs >= 0.5 ? Palette.Warn : Palette.TextDim)));
        var top = r.Drivers.FirstOrDefault();
        LatencyText = L.F("Проверка {0:dd.MM HH:mm}, {1:0} с{2}. ", r.Start.ToLocalTime(), r.Seconds, r.Game is { } g ? L.F(" во время {0}", g) : "")
            + r.Verdict switch
            {
                "high" => L.F("Драйвер {0} держал процессор до {1:0.##} мс: этого хватает на рывки кадров и щелчки звука. Обновите его или отключите устройство, если оно не нужно.", top?.Driver, top?.MaxMs),
                "elevated" => L.F("Самый долгий вызов — {0} ({1:0.##} мс): заметно, но обычно не мешает.", top?.Driver, top?.MaxMs),
                _ => L.T("Задержки драйверов в норме."),
            };
        OnPropertyChanged(nameof(HasLatency));
    }

    private static IBrush Brush(Color c) => new SolidColorBrush(c);
    private static string N(double? v) => v is { } x ? x.ToString("0", CultureInfo.InvariantCulture) : "—";
}
