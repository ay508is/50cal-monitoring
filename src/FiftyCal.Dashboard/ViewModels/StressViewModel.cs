using FiftyCal.Core.Localization;
using System.Collections.ObjectModel;
using System.Text.Json;
using System.Windows.Input;
using Avalonia.Media;
using Avalonia.Threading;
using FiftyCal.Core.Live;
using FiftyCal.Dashboard.Controls;
using FiftyCal.Dashboard.Services;
using FiftyCal.Stress;

namespace FiftyCal.Dashboard.ViewModels;

public sealed class StressStageItem(StressStage stage) : ObservableObject
{
    private string _state = "pending";
    public StressStage Stage { get; } = stage;
    public string Title { get; } = StressPlan.StageTitle(stage.Kind);
    public string DurationText { get; } = StressViewModel.Clock(stage.Duration.TotalSeconds);

    /// <summary>pending / running / done / failed / skipped.</summary>
    public string State
    {
        get => _state;
        set
        {
            if (!Set(ref _state, value)) return;
            OnPropertyChanged(nameof(Brush));
            OnPropertyChanged(nameof(StateText));
        }
    }

    public IBrush Brush => new SolidColorBrush(State switch
    {
        "running" => Palette.Accent,
        "done" => Palette.Ok,
        "failed" => Palette.Crit,
        _ => Palette.Offline,
    });

    public string StateText => State switch
    {
        "running" => L.T("идёт"),
        "done" => L.T("пройден"),
        "failed" => L.T("с ошибками"),
        "skipped" => L.T("не дошли"),
        _ => "",
    };
}

public sealed record StressFindingItem(string Text, IBrush Brush);

public sealed record StressHistoryItem(string When, string Verdict, IBrush Brush, string Plan, string MarkdownPath);

/// <summary>Настройки стресс-теста: свой файл, чтобы не пересекаться с остальными настройками окна.</summary>
public sealed class StressSettings
{
    public int PlanIndex { get; set; }
    public bool Cpu { get; set; } = true;
    public bool Memory { get; set; } = true;
    public bool Gpu { get; set; } = true;
    public bool Combined { get; set; } = true;
    public double CpuMaxC { get; set; } = new StressLimits().CpuMaxC;
    public double GpuMaxC { get; set; } = new StressLimits().GpuMaxC;

    public static string PathFor(string dir) => System.IO.Path.Combine(dir, "settings.json");

    public static StressSettings Load(string dir)
    {
        try
        {
            return JsonSerializer.Deserialize<StressSettings>(File.ReadAllText(PathFor(dir))) ?? new();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return new();
        }
    }

    public void Save(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(PathFor(dir), JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>
/// Страница «Стресс-тест»: выбор плана и пределов, запуск/стоп, ход по этапам, графики температур,
/// заключение с кнопкой «Скопировать для ИИ» и прошлые прогоны. Нагрузка идёт в процессе окна;
/// датчики и авто-стоп — по снимкам службы, которые сюда пересылает <see cref="MainViewModel.Apply"/>.
/// </summary>
public sealed class StressViewModel : ObservableObject
{
    private readonly MainViewModel _owner;
    private readonly string _dir;
    private readonly StressSettings _settings;
    private readonly Func<StressPlan, StressLimits, StressRunner> _runnerFactory;
    private StressRunner? _runner;
    private DispatcherTimer? _timer;
    private LiveSnapshot? _last;
    private StressResult? _result;
    private string? _reportPath;
    private string _stageText = "", _elapsedText = "", _devicesText = "", _errorsText = "0", _statusText = "";
    private double _totalProgress, _stageProgress;
    private int _revision;
    private DateTimeOffset _startedAt;

    public StressViewModel(MainViewModel owner, string? directory = null, Func<StressPlan, StressLimits, StressRunner>? runnerFactory = null)
    {
        _owner = owner;
        _dir = directory ?? StressReportWriter.DefaultDirectory;
        _settings = StressSettings.Load(_dir);
        _runnerFactory = runnerFactory ?? ((p, l) => new StressRunner(p, l, events: new WindowsStressEventSource()));

        TempSeries = [new("CPU", CpuTempH, Palette.Accent), new("GPU", GpuTempH, Palette.Steel, Fill: false)];
        ClockSeries = [new("CPU", CpuClockH, Palette.Amber), new("GPU", GpuClockH, Palette.Copper, Fill: false)];

        StartStopCommand = new RelayCommand(() => { if (IsRunning) Stop(); else Start(); });
        CopyCommand = new RelayCommand(async p =>
        {
            var path = p as string ?? _reportPath;
            if (path is null || _owner.CopyToClipboard is null) return;
            try
            {
                await _owner.CopyToClipboard(await File.ReadAllTextAsync(path));
                _owner.Toast = L.T("Заключение скопировано: вставьте его в чат с ИИ");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _owner.Toast = L.T("Не удалось прочитать отчёт: ") + ex.Message;
            }
        });
        OpenCommand = new RelayCommand(p => { if ((p as string ?? _reportPath) is { } path) Shell.Open(path); });
        RevealCommand = new RelayCommand(p => { if ((p as string ?? _reportPath) is { } path) Shell.Reveal(path); });
        OpenFolderCommand = new RelayCommand(() =>
        {
            if (!Shell.Open(_dir)) _owner.Toast = L.T("Папка появится после первого теста: ") + _dir;
        });
        RebuildStages();
        LoadHistory();
        UpdatePreflight();
    }

    public string Directory => _dir;

    // ---------- Настройки ----------

    /// <summary>Умный стресс-тест со страницы «Здоровье ПК»: план и этапы под то, что видно в истории.</summary>
    public void Apply(FiftyCal.Health.SmartTest t)
    {
        if (IsRunning) return;
        var i = StressPlan.Presets.ToList().FindIndex(p => p.Id == t.PlanId);
        if (i >= 0) _settings.PlanIndex = i;
        (_settings.Cpu, _settings.Memory, _settings.Gpu, _settings.Combined) = (t.Cpu, t.Memory, t.Gpu, t.Combined);
        SaveAndRebuild();
        foreach (var p in new[] { nameof(IncludeCpu), nameof(IncludeMemory), nameof(IncludeGpu), nameof(IncludeCombined) }) OnPropertyChanged(p);
    }

    public IReadOnlyList<string> PlanTitles { get; } = StressPlan.Presets.Select(p => p.Title).ToList();

    public int PlanIndex
    {
        get => Math.Clamp(_settings.PlanIndex, 0, StressPlan.Presets.Count - 1);
        set
        {
            if (_settings.PlanIndex == value) return;
            _settings.PlanIndex = value;
            SaveAndRebuild();
        }
    }

    public bool IncludeCpu { get => _settings.Cpu; set { if (_settings.Cpu != value) { _settings.Cpu = value; SaveAndRebuild(); } } }
    public bool IncludeMemory { get => _settings.Memory; set { if (_settings.Memory != value) { _settings.Memory = value; SaveAndRebuild(); } } }
    public bool IncludeGpu { get => _settings.Gpu; set { if (_settings.Gpu != value) { _settings.Gpu = value; SaveAndRebuild(); } } }
    public bool IncludeCombined { get => _settings.Combined; set { if (_settings.Combined != value) { _settings.Combined = value; SaveAndRebuild(); } } }

    public decimal CpuMaxC
    {
        get => (decimal)_settings.CpuMaxC;
        set { _settings.CpuMaxC = Math.Clamp((double)value, 60, 105); _settings.Save(_dir); OnPropertyChanged(); }
    }

    public decimal GpuMaxC
    {
        get => (decimal)_settings.GpuMaxC;
        set { _settings.GpuMaxC = Math.Clamp((double)value, 60, 100); _settings.Save(_dir); OnPropertyChanged(); }
    }

    public StressPlan Plan => StressPlan.Presets[PlanIndex].Only(k => k switch
    {
        StressStageKind.Cpu => IncludeCpu,
        StressStageKind.Memory => IncludeMemory,
        StressStageKind.Gpu => IncludeGpu,
        _ => IncludeCombined,
    });

    public StressLimits Limits => new() { CpuMaxC = (float)_settings.CpuMaxC, GpuMaxC = (float)_settings.GpuMaxC };

    public string PlanDurationText => Plan.Stages.Count == 0 ? L.T("выберите хотя бы один этап") : L.T("всего ") + Clock(Plan.TotalDuration.TotalSeconds);

    private void SaveAndRebuild()
    {
        _settings.Save(_dir);
        foreach (var p in new[] { nameof(PlanIndex), nameof(IncludeCpu), nameof(IncludeMemory), nameof(IncludeGpu), nameof(IncludeCombined), nameof(PlanDurationText), nameof(CanStart) })
            OnPropertyChanged(p);
        if (!IsRunning) RebuildStages();
        UpdatePreflight();
    }

    // ---------- Перед стартом ----------

    public ObservableCollection<StressFindingItem> Preflight { get; } = [];
    public bool HasPreflight => Preflight.Count > 0;

    public bool CanStart => IsRunning || (_owner.IsConnected && Plan.Stages.Count > 0);

    private void UpdatePreflight()
    {
        Preflight.Clear();
        var warn = new SolidColorBrush(Palette.Warn);
        var crit = new SolidColorBrush(Palette.Crit);
        if (!_owner.IsConnected)
            Preflight.Add(new(L.T("Нет связи со службой мониторинга: без датчиков температуры тест не запустится."), crit));
        else
        {
            if (_last?.CpuTemp is null)
                Preflight.Add(new(L.T("Температура CPU недоступна (нужен драйвер PawnIO): авто-стоп будет следить только за видеокартой."), warn));
            if (_last?.BatteryDischargeW is not null)
                Preflight.Add(new(L.T("Ноутбук работает от батареи: подключите зарядку, иначе результаты будут занижены."), warn));
            if (_last?.Game is { } g)
                Preflight.Add(new(L.F("Запущена игра {0}: закройте её на время теста.", g), warn));
        }
        OnPropertyChanged(nameof(HasPreflight));
        OnPropertyChanged(nameof(CanStart));
    }

    // ---------- Запуск ----------

    public ICommand StartStopCommand { get; }
    public ICommand CopyCommand { get; }
    public ICommand OpenCommand { get; }
    public ICommand RevealCommand { get; }
    public ICommand OpenFolderCommand { get; }

    public bool IsRunning => _runner is not null;
    public bool IsIdle => _runner is null;
    public string StartStopText => IsRunning ? L.T("Остановить") : L.T("Запустить тест");

    public ObservableCollection<StressStageItem> Stages { get; } = [];

    public string StageText { get => _stageText; private set => Set(ref _stageText, value); }
    public string ElapsedText { get => _elapsedText; private set => Set(ref _elapsedText, value); }
    public string DevicesText { get => _devicesText; private set => Set(ref _devicesText, value); }
    public string ErrorsText { get => _errorsText; private set => Set(ref _errorsText, value); }
    public string StatusText { get => _statusText; private set => Set(ref _statusText, value); }
    public double TotalProgress { get => _totalProgress; private set => Set(ref _totalProgress, value); }
    public double StageProgress { get => _stageProgress; private set => Set(ref _stageProgress, value); }
    public IBrush ErrorsBrush => ErrorsText == "0" ? Palette.TextBrush : new SolidColorBrush(Palette.Crit);

    public MetricHistory CpuTempH { get; } = new();
    public MetricHistory GpuTempH { get; } = new();
    public MetricHistory CpuClockH { get; } = new();
    public MetricHistory GpuClockH { get; } = new();
    public IReadOnlyList<ChartSeries> TempSeries { get; }
    public IReadOnlyList<ChartSeries> ClockSeries { get; }
    public int Revision { get => _revision; private set => Set(ref _revision, value); }
    public double ChartSeconds => Math.Max(60, Plan.TotalDuration.TotalSeconds + 30);

    public void Start()
    {
        if (IsRunning || !CanStart) return;
        var plan = Plan;
        var runner = _runnerFactory(plan, Limits);
        runner.Seed(_last);
        _runner = runner;
        _startedAt = DateTimeOffset.UtcNow;
        foreach (var h in new[] { CpuTempH, GpuTempH, CpuClockH, GpuClockH }) h.Clear();
        RebuildStages();
        Result = null;
        StatusText = L.T("Подготовка эталона…");
        RaiseRunState();

        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Background, (_, _) => Refresh());
        _timer.Start();
        _ = Task.Run(async () =>
        {
            StressResult result;
            string? path = null;
            string? error = null;
            try
            {
                result = await runner.RunAsync();
                try { path = StressReportWriter.Write(result, _dir); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { error = ex.Message; }
            }
            catch (Exception ex)
            {
                Dispatcher.UIThread.Post(() => Finish(null, null, L.T("Тест прерван ошибкой: ") + ex.Message));
                return;
            }
            Dispatcher.UIThread.Post(() => Finish(result, path, error is null ? null : L.T("Отчёт не записан: ") + error));
        });
    }

    public void Stop()
    {
        if (_runner is null) return;
        _runner.Stop();
        StatusText = L.T("Останавливаем нагрузку…");
    }

    /// <summary>Снимок службы (UI-поток): авто-стоп, графики, предупреждения перед стартом.</summary>
    public void Observe(LiveSnapshot s)
    {
        _last = s;
        _runner?.Observe(s);
        if (IsRunning)
        {
            CpuTempH.Add(s.T, s.CpuTemp);
            GpuTempH.Add(s.T, s.GpuTemp);
            CpuClockH.Add(s.T, s.CpuClockMhz);
            GpuClockH.Add(s.T, s.GpuClockMhz);
            Revision++;
            Refresh();
        }
        else
            UpdatePreflight();
    }

    public void OnConnectionChanged() => UpdatePreflight();

    private void Refresh()
    {
        if (_runner is not { } r) return;
        var p = r.Progress;
        if (!p.Running) return;
        for (var i = 0; i < Stages.Count; i++)
            Stages[i].State = i < p.StageIndex ? (Stages[i].State == "failed" ? "failed" : "done") : i == p.StageIndex ? "running" : "pending";
        StageText = p.Stage is { } k ? L.F("Этап {0} из {1}: {2}", p.StageIndex + 1, p.StageCount, StressPlan.StageTitle(k)) : "";
        StageProgress = p.StageDuration > 0 ? Math.Min(100, p.StageElapsed / p.StageDuration * 100) : 0;
        TotalProgress = p.TotalDuration > 0 ? Math.Min(100, p.TotalElapsed / p.TotalDuration * 100) : 0;
        ElapsedText = $"{Clock(p.TotalElapsed)} / {Clock(p.TotalDuration)}";
        DevicesText = p.Devices;
        if (p.Errors > 0 && p.Stage is { } && p.StageIndex < Stages.Count) Stages[p.StageIndex].State = "failed";
        ErrorsText = p.Errors.ToString("N0");
        OnPropertyChanged(nameof(ErrorsBrush));
        StatusText = p.Stopping ?? (p.Checks > 0 ? L.F("проверок пройдено: {0:N0}", p.Checks) : L.T("запуск нагрузки…"));
    }

    private void Finish(StressResult? result, string? path, string? error)
    {
        _timer?.Stop();
        _timer = null;
        _runner = null;
        StatusText = error ?? "";
        if (result is not null)
        {
            for (var i = 0; i < Stages.Count; i++)
            {
                var st = i < result.Stages.Count ? result.Stages[i] : null;
                Stages[i].State = st is null ? "skipped"
                    : st.Workloads.Any(w => w.Errors > 0 || w.DeviceLost) ? "failed"
                    : st.Completed ? "done" : "skipped";
            }
            TotalProgress = 100;
            ErrorsText = result.Stages.SelectMany(x => x.Workloads).Sum(w => w.Errors).ToString("N0");
            OnPropertyChanged(nameof(ErrorsBrush));
            ElapsedText = $"{Clock((result.EndedUtc - result.StartedUtc).TotalSeconds)} / {Clock(result.Stages.Sum(x => x.PlannedSeconds) + Plan.Stages.Skip(result.Stages.Count).Sum(x => x.Duration.TotalSeconds))}";
            StageText = result.StopReason switch
            {
                StopReason.Completed => L.T("Все этапы пройдены"),
                StopReason.UserCancelled => L.T("Остановлен вручную"),
                StopReason.CpuOverheat or StopReason.GpuOverheat => L.T("Остановлен по температуре: ") + result.StopDetail,
                StopReason.NoSensorData => L.T("Остановлен: нет данных датчиков"),
                StopReason.BatteryLow => L.T("Остановлен: ") + result.StopDetail,
                _ => "",
            };
            _reportPath = path;
            Result = result;
            LoadHistory();
            if (error is not null) _owner.Toast = error;
        }
        else if (error is not null)
            _owner.Toast = error;
        RaiseRunState();
        UpdatePreflight();
    }

    /// <summary>Показать готовое заключение (тесты, скриншоты).</summary>
    internal void ShowResult(StressResult result, string? path)
    {
        RebuildStages();
        foreach (var h in new[] { CpuTempH, GpuTempH, CpuClockH, GpuClockH }) h.Clear();
        foreach (var p in result.Samples)
        {
            var t = result.StartedUtc.AddSeconds(p.S);
            CpuTempH.Add(t, p.CpuTemp);
            GpuTempH.Add(t, p.GpuTemp);
            CpuClockH.Add(t, p.CpuClock);
            GpuClockH.Add(t, p.GpuClock);
        }
        Revision++;
        Finish(result, path, null);
    }

    private void RaiseRunState()
    {
        foreach (var p in new[] { nameof(IsRunning), nameof(IsIdle), nameof(StartStopText), nameof(CanStart), nameof(ChartSeconds) })
            OnPropertyChanged(p);
    }

    private void RebuildStages()
    {
        Stages.Clear();
        foreach (var s in Plan.Stages) Stages.Add(new StressStageItem(s));
        StageProgress = TotalProgress = 0;
        ElapsedText = "0:00 / " + Clock(Plan.TotalDuration.TotalSeconds);
        StageText = ErrorsText = "";
        ErrorsText = "0";
        DevicesText = "";
    }

    // ---------- Заключение ----------

    public StressResult? Result
    {
        get => _result;
        private set
        {
            _result = value;
            Findings.Clear();
            if (value is not null)
                foreach (var f in value.Findings)
                    Findings.Add(new StressFindingItem(f.Text, new SolidColorBrush(f.Level switch
                    {
                        FindingLevel.Critical => Palette.Crit,
                        FindingLevel.Warning => Palette.Warn,
                        _ => Palette.Ok,
                    })));
            foreach (var p in new[] { nameof(Result), nameof(HasResult), nameof(VerdictTitle), nameof(VerdictBrush), nameof(VerdictSub), nameof(HasReport) })
                OnPropertyChanged(p);
        }
    }

    public bool HasResult => _result is not null;
    public bool HasReport => _reportPath is not null;
    public ObservableCollection<StressFindingItem> Findings { get; } = [];
    public string VerdictTitle => _result is null ? "" : L.Language == L.English ? _result.VerdictTitleEn : L.T(_result.VerdictTitleRu);
    public IBrush VerdictBrush => new SolidColorBrush(VerdictColor(_result?.Verdict));

    public string VerdictSub => _result is { } r
        ? $"{r.PlanTitle} · {r.StartedUtc.ToLocalTime():dd.MM HH:mm} · {Clock((r.EndedUtc - r.StartedUtc).TotalSeconds)}"
          + (r.Verdict == StressVerdict.Stable ? L.T(" · ошибок вычислений нет") : "")
        : "";

    internal static Color VerdictColor(StressVerdict? v) => v switch
    {
        StressVerdict.Stable => Palette.Ok,
        StressVerdict.StableWithWarnings => Palette.Warn,
        StressVerdict.Incomplete => Palette.Offline,
        null => Palette.Offline,
        _ => Palette.Crit,
    };

    // ---------- Прошлые тесты ----------

    public ObservableCollection<StressHistoryItem> History { get; } = [];
    public bool HasHistory => History.Count > 0;

    public void LoadHistory()
    {
        History.Clear();
        try
        {
            if (System.IO.Directory.Exists(_dir))
                foreach (var d in new DirectoryInfo(_dir).GetDirectories("stress-*").OrderByDescending(d => d.Name).Take(8))
                {
                    var json = System.IO.Path.Combine(d.FullName, "report.json");
                    if (StressReportWriter.ReadJson(json) is not { } r) continue;
                    History.Add(new StressHistoryItem(r.StartedUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm"), r.VerdictTitleRu,
                        new SolidColorBrush(VerdictColor(r.Verdict)), r.PlanTitle, System.IO.Path.Combine(d.FullName, "report.md")));
                }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        OnPropertyChanged(nameof(HasHistory));
    }

    internal static string Clock(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : $"{(int)t.TotalMinutes}:{t.Seconds:00}";
    }
}
