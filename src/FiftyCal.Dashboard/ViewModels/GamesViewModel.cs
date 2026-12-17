using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Windows.Input;
using Avalonia.Media;
using FiftyCal.Core.Games;
using FiftyCal.Core.Live;
using FiftyCal.Core.Localization;
using FiftyCal.Dashboard.Controls;
using FiftyCal.Dashboard.Services;
using FiftyCal.Games.Advisor;
using FiftyCal.Games.Compatibility;
using FiftyCal.Games.Driver;
using FiftyCal.Games.Library;
using FiftyCal.Games.Settings;
using FiftyCal.Sessions;

namespace FiftyCal.Dashboard.ViewModels;

/// <summary>Строка списка игр.</summary>
public sealed class GameItemViewModel(InstalledGame game, IReadOnlyList<GameSession> sessions)
{
    public InstalledGame Game { get; } = game;
    /// <summary>Finished sessions of this game, newest first.</summary>
    public IReadOnlyList<GameSession> Sessions { get; } = sessions;
    public GameSession? LastSession => Sessions.Count > 0 ? Sessions[0] : null;
    public string Name => Game.Name;
    public string Subtitle => Game.Engine is { } e ? $"{Game.Launcher} · {e}" : Game.Launcher;
    public string FpsText => LastSession?.Frames.AvgFps is { } f ? $"{f:0} FPS" : "";
    public bool Played => LastSession is not null;
}

/// <summary>Совет: что поменять и почему (из логов сессий).</summary>
public sealed record AdviceRowViewModel(Advice Advice, bool Writable = false)
{
    public string Title => Advice.Title.Text;
    public string Why => Advice.Why.Text;
    public string AreaText => Advice.Area switch
    {
        AdviceArea.Driver => L.T("драйвер, одной кнопкой"),
        AdviceArea.Game => Writable ? L.T("в меню игры или кнопкой «Записать»") : L.T("в меню игры"),
        _ => L.T("на заметку"),
    };
    public IBrush AreaBrush => new SolidColorBrush(Advice.Area switch { AdviceArea.Driver => Palette.Accent, AdviceArea.Game => Palette.Amber, _ => Palette.TextDim });
    public string ChangeText => Advice.Current is { } c && Advice.Suggested is { } s ? L.F("сейчас {0} → {1}", c, s) : "";
    public bool HasChange => ChangeText.Length > 0;
}

/// <summary>Резервная копия файла настроек игры, сделанная перед записью.</summary>
public sealed class ConfigBackupRowViewModel(ConfigBackup backup, ICommand restore)
{
    public ConfigBackup Backup { get; } = backup;
    public ICommand RestoreCommand { get; } = restore;
    public string When => Backup.Time.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);
    public string Changes => string.Join("; ", Backup.Changes);
    public string RestoredText => Backup.RestoredAt is { } t ? L.F("возвращена {0:dd.MM HH:mm}", t.ToLocalTime()) : "";
}

/// <summary>Что дала смена настроек: замеры (одна сцена) или целые сессии (сцены разные).</summary>
public sealed class ImpactRowViewModel(SettingImpact impact)
{
    public SettingImpact Impact { get; } = impact;
    public string When => Impact.When.ToLocalTime().ToString("dd.MM HH:mm", CultureInfo.InvariantCulture);
    public string SourceText => Impact.Source == "benchmark" ? L.T("замер") : L.F("сессии {0} → {1}", Impact.RunsBefore, Impact.RunsAfter);
    public string Changes => Impact.Changes.Count == 0 ? L.T("те же настройки (повтор: так виден разброс)") : string.Join("; ", Impact.Changes.Select(Title));

    /// <summary>"Shadows: 3 → 1" → «Тени: 3 → 1».</summary>
    private static string Title(string change)
    {
        var i = change.IndexOf(": ", StringComparison.Ordinal);
        return i > 0 ? GamesViewModel.SettingTitle(change[..i]) + change[i..] : change;
    }
    public string FpsText => L.F("FPS {0} → {1} ({2})", N(Impact.FpsBefore), N(Impact.FpsAfter), Pct(Impact.FpsChangePercent));
    public string LowText => L.F("1% low {0} → {1} ({2})", N(Impact.LowBefore), N(Impact.LowAfter), Pct(Impact.LowChangePercent));
    public IBrush FpsBrush => new SolidColorBrush(Impact.FpsChangePercent switch { >= 3 => Palette.Ok, <= -3 => Palette.Crit, _ => Palette.TextDim });

    private static string N(double? v) => v is { } x ? x.ToString("0", CultureInfo.InvariantCulture) : "—";
    private static string Pct(double? v) => v is { } x ? (x > 0 ? "+" : x < 0 ? "−" : "") + Math.Abs(x).ToString("0.#", CultureInfo.InvariantCulture) + "%" : "—";
}

/// <summary>Настройка из конфига игры (только чтение).</summary>
public sealed record GameSettingRow(string Name, string Value);

public sealed record DriverOptionViewModel(uint Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>Настройка профиля драйвера: выпадающий список значений.</summary>
public sealed class DriverSettingRowViewModel : ObservableObject
{
    private DriverOptionViewModel? _selected;

    public DriverSettingRowViewModel(DriverSettingDef def, DriverSettingState state)
    {
        Def = def;
        State = state;
        Options = def.Options.Select(o => new DriverOptionViewModel(o.Value, L.T(o.Ru))).ToList();
        // Значение, которого нет в списке (например, лимит 87 FPS из NVIDIA App), показываем как есть.
        if (Options.All(o => o.Value != state.Value))
            Options.Insert(0, new DriverOptionViewModel(state.Value, def.Id == DriverSettingCatalog.FrameRateLimit ? $"{state.Value} FPS" : $"0x{state.Value:X}"));
        _selected = Options.First(o => o.Value == state.Value);
    }

    public DriverSettingDef Def { get; }
    public DriverSettingState State { get; }
    public string Title => L.T(Def.Ru);
    public string Hint => L.T(Def.HintRu);
    public bool Hidden => Def.Hidden;
    public List<DriverOptionViewModel> Options { get; }

    public DriverOptionViewModel? Selected
    {
        get => _selected;
        set
        {
            if (value is null || !Set(ref _selected, value)) return;
            OnPropertyChanged(nameof(IsModified));
            OnPropertyChanged(nameof(SourceText));
        }
    }

    public bool IsModified => _selected is not null && _selected.Value != State.Value;

    public string SourceText => IsModified ? L.T("будет изменено")
        : State.ChangedBy50cal ? L.T("изменено 50cal")
        : State.Source switch { "profile" => L.T("профиль игры"), "global" => L.T("глобальная настройка"), _ => L.T("по умолчанию") };

    public IBrush SourceBrush => new SolidColorBrush(IsModified || State.ChangedBy50cal ? Palette.Accent : Palette.TextDim);
}

/// <summary>
/// Страница «Игры»: установленные игры со всех лаунчеров, настройки графики из конфига игры (Unreal, Unity) и профиль
/// драйвера NVIDIA. Профиль меняет служба (нужны права администратора), каждое изменение можно откатить.
/// </summary>
public sealed class GamesViewModel : ObservableObject
{
    private readonly Func<LibraryScan> _scan;
    private readonly Func<TuningRequest, Task<TuningResponse>> _send;
    private readonly Func<IReadOnlyList<UserProfile>> _users;
    private readonly SessionScanner _sessions;
    private readonly Action<string> _toast;
    private readonly GameGoals _goals;
    private readonly ConfigBackups _backups;
    private readonly Func<string, bool> _isRunning;
    private AdvisorVerdict? _verdict;
    private List<GameItemViewModel> _all = [];
    private GameItemViewModel? _selected;
    private string _filter = "", _status = "", _driverStatus = "", _configNote = "", _lastRunText = "";
    private bool _scanning, _scanned, _busy, _driverAvailable;
    private DriverProfileState? _driverState;
    private GameGraphics? _graphics;
    private int _version;

    public GamesViewModel(Action<string> toast, SessionScanner? sessions = null, Func<LibraryScan>? scan = null,
        Func<TuningRequest, Task<TuningResponse>>? send = null, Func<IReadOnlyList<UserProfile>>? users = null, GameGoals? goals = null,
        ConfigBackups? backups = null, Func<string, bool>? isRunning = null)
    {
        _toast = toast;
        _backups = backups ?? ConfigBackups.Default();
        _isRunning = isRunning ?? IsProcessRunning;
        WriteGameAdviceCommand = new RelayCommand(WriteGameAdvice);
        _goals = goals ?? new GameGoals();
        PrepareDriverAdviceCommand = new RelayCommand(PrepareDriverAdvice);
        _sessions = sessions ?? new SessionScanner();
        _scan = scan ?? (() => GameLibrary.Scan());
        _send = send ?? (r => TuningClient.SendAsync(r));
        _users = users ?? (() => [UserProfile.Current]);

        ScanCommand = new RelayCommand(() => _ = ScanAsync());
        ApplyCommand = new RelayCommand(() => _ = ApplyAsync());
        RollbackCommand = new RelayCommand(() => _ = RollbackAsync());
        ResetChoicesCommand = new RelayCommand(() =>
        {
            foreach (var r in DriverRows) r.Selected = r.Options.First(o => o.Value == r.State.Value);
            OnPropertyChanged(nameof(HasPendingChanges));
        });
        OpenFolderCommand = new RelayCommand(() =>
        {
            if (_selected is not null && !Shell.Open(_selected.Game.InstallDir)) _toast(L.T("Папка игры не найдена"));
        });
        OpenConfigCommand = new RelayCommand(() =>
        {
            if (ConfigPath is { } p && !Shell.Reveal(p)) _toast(L.T("Файл настроек не найден"));
        });
        CopyCommand = new RelayCommand(async () =>
        {
            if (_selected is null || CopyToClipboard is null) return;
            await CopyToClipboard(Markdown());
            _toast(L.T("Настройки игры скопированы: вставьте их в чат с ИИ"));
        });
    }

    public Func<string, Task>? CopyToClipboard { get; set; }

    public ICommand PrepareDriverAdviceCommand { get; }
    public ICommand WriteGameAdviceCommand { get; }
    public ICommand ScanCommand { get; }
    public ICommand ApplyCommand { get; }
    public ICommand RollbackCommand { get; }
    public ICommand ResetChoicesCommand { get; }
    public ICommand OpenFolderCommand { get; }
    public ICommand OpenConfigCommand { get; }
    public ICommand CopyCommand { get; }

    public ObservableCollection<GameItemViewModel> Items { get; } = [];
    public ObservableCollection<GameSettingRow> SettingRows { get; } = [];
    public ObservableCollection<AdviceRowViewModel> AdviceRows { get; } = [];
    public ObservableCollection<ConfigBackupRowViewModel> ConfigBackupRows { get; } = [];
    public ObservableCollection<ImpactRowViewModel> ImpactRows { get; } = [];
    public bool HasImpacts => ImpactRows.Count > 0;

    // ---------- Совместимость и кэш шейдеров ----------
    /// <summary>Проверки совместимости игры (библиотеки, видеокарта на ноутбуке, моды в папке, оверлеи). Тесты подменяют.</summary>
    internal Func<InstalledGame, GameSession?, IReadOnlyList<CompatFinding>> Compat { get; set; } = (g, last) => CompatibilityDoctor.Check(new CompatContext
    {
        Game = g, LastSession = last, Running = RunningExes(),
        Gpus = last?.Inventory?.Gpus.Select(x => x.Name).ToList() ?? [],
    });
    internal Func<InstalledGame, List<ShaderCacheDir>> ShaderCaches { get; set; } = g =>
    {
        var dirs = ShaderCacheDoctor.DriverCacheDirs(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)).ToList();
        if (ShaderCacheDoctor.SteamDir(g) is { } steam) dirs.Add(steam);
        return ShaderCacheDoctor.Scan(dirs);
    };
    internal Func<IReadOnlyList<ShaderCacheDir>, double> ClearCaches { get; set; } = ShaderCacheDoctor.Clear;
    private List<ShaderCacheDir> _caches = [];
    private bool _confirmClear;
    private string _shaderCacheText = "";

    public ObservableCollection<SessionFindingViewModel> CompatRows { get; } = [];
    public bool HasCompat => CompatRows.Count > 0;
    public string ShaderCacheText { get => _shaderCacheText; private set => Set(ref _shaderCacheText, value); }
    public bool CanClearShaderCache => _caches.Any(c => c.Clearable && c.Files > 0);
    public string ClearShaderCacheLabel => _confirmClear ? L.T("Точно очистить? Нажмите ещё раз")
        : L.F("Очистить кэш шейдеров ({0:0} МБ)", _caches.Where(c => c.Clearable).Sum(c => c.SizeMb));
    public ICommand ClearShaderCacheCommand => _clearCommand ??= new RelayCommand(ClearShaderCache);
    private ICommand? _clearCommand;

    private static List<string> RunningExes()
    {
        var list = new List<string>();
        foreach (var p in Process.GetProcesses())
        {
            try { list.Add(p.ProcessName + ".exe"); }
            catch (InvalidOperationException) { }
            finally { p.Dispose(); }
        }
        return list;
    }

    private async Task LoadDoctorAsync(GameItemViewModel item, int version)
    {
        _confirmClear = false;
        var (compat, caches) = await Task.Run(() =>
        {
            try { return (Compat(item.Game, item.LastSession), ShaderCaches(item.Game)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { return ((IReadOnlyList<CompatFinding>)[], new List<ShaderCacheDir>()); }
        });
        if (version != _version) return;
        _caches = caches;
        CompatRows.Clear();
        foreach (var f in compat.Concat(ShaderCacheDoctor.Analyze(caches, item.LastSession)).OrderBy(f => f.Severity switch { "warning" => 0, "info" => 1, _ => 2 }))
            CompatRows.Add(new SessionFindingViewModel(f.Text.Text, new SolidColorBrush(f.Severity switch { "warning" => Palette.Warn, "info" => Palette.Steel, _ => Palette.Ok }),
                f.Severity switch { "warning" => L.T("Внимание"), "info" => L.T("Инфо"), _ => L.T("Норма") }));
        ShaderCacheText = caches.Count == 0 ? L.T("Папок кэша шейдеров не найдено.")
            : string.Join(" · ", caches.Select(c => L.F("{0}: {1}", c.Name, c.SizeMb >= 1024 ? L.F("{0:0.0} ГБ", c.SizeMb / 1024) : L.F("{0:0} МБ", c.SizeMb))));
        foreach (var n in new[] { nameof(HasCompat), nameof(CanClearShaderCache), nameof(ClearShaderCacheLabel) }) OnPropertyChanged(n);
    }

    private void ClearShaderCache()
    {
        if (_selected is not { } item) return;
        if (item.Game.ExeName is { } exe && _isRunning(exe))
        {
            _toast(L.T("Закройте игру: кэш, который она использует, не удалить."));
            return;
        }
        if (!_confirmClear)
        {
            _confirmClear = true;
            OnPropertyChanged(nameof(ClearShaderCacheLabel));
            return;
        }
        var freed = ClearCaches(_caches);
        _toast(L.F("Кэш шейдеров очищен: освобождено {0:0} МБ. Первые запуски игр будут с подгрузками, пока шейдеры собираются заново.", freed));
        _ = LoadDoctorAsync(item, _version);
    }
    private string _benchmarkNote = "";
    /// <summary>Сколько замеров у игры и как сделать следующий.</summary>
    public string BenchmarkNote { get => _benchmarkNote; private set => Set(ref _benchmarkNote, value); }
    public bool HasConfigBackups => ConfigBackupRows.Count > 0;
    public ObservableCollection<DriverSettingRowViewModel> DriverRows { get; } = [];

    public bool IsScanning { get => _scanning; private set { if (Set(ref _scanning, value)) OnPropertyChanged(nameof(HasNoGames)); } }
    public bool IsBusy { get => _busy; private set => Set(ref _busy, value); }
    public string Status { get => _status; private set => Set(ref _status, value); }
    public bool HasGames => _all.Count > 0;
    public bool HasNoGames => _all.Count == 0 && !_scanning;

    public string Filter
    {
        get => _filter;
        set
        {
            if (Set(ref _filter, value ?? "")) Rebuild();
        }
    }

    public GameItemViewModel? Selected
    {
        get => _selected;
        set
        {
            if (!Set(ref _selected, value)) return;
            OnPropertyChanged(nameof(HasSelection));
            OnPropertyChanged(nameof(Title));
            OnPropertyChanged(nameof(Details));
            OnPropertyChanged(nameof(GameRunningWarning));
            _ = LoadDetailsAsync();
        }
    }

    public bool HasSelection => _selected is not null;
    public string Title => _selected?.Name ?? "";
    public string Details => _selected is null ? "" : string.Join(" · ", new[]
    {
        _selected.Game.Launcher, _selected.Game.Engine ?? L.T("движок не определён"), _selected.Game.ExeName ?? L.T("exe не найден"),
    });
    public string InstallDir => _selected?.Game.InstallDir ?? "";

    public string LastRunText { get => _lastRunText; private set => Set(ref _lastRunText, value); }
    public bool HasLastRun => LastRunText.Length > 0;

    /// <summary>Пока игра запущена, драйвер не перечитывает её профиль.</summary>
    public string GameRunningWarning
    {
        get
        {
            if (_selected?.Game.ExeName is not { } exe) return "";
            return _isRunning(exe) ? L.T("Игра запущена: изменения драйвера вступят в силу при следующем запуске игры.") : "";
        }
    }

    private static bool IsProcessRunning(string exe)
    {
        try
        {
            var procs = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe));
            var running = procs.Length > 0;
            foreach (var p in procs) p.Dispose();
            return running;
        }
        catch (InvalidOperationException) { return false; }
    }

    public string ConfigNote { get => _configNote; private set => Set(ref _configNote, value); }
    public bool HasSettings => SettingRows.Count > 0;
    public string? ConfigPath { get; private set; }
    public bool HasConfigFile => ConfigPath is not null && File.Exists(ConfigPath);

    public bool DriverAvailable { get => _driverAvailable; private set => Set(ref _driverAvailable, value); }
    public string DriverStatus { get => _driverStatus; private set => Set(ref _driverStatus, value); }
    public string DriverProfileText => _driverState is null ? ""
        : _driverState.ProfileName is { } p
            ? (_driverState.ProfilePredefined ? L.F("Профиль NVIDIA «{0}»", p) : L.F("Пользовательский профиль «{0}»", p))
            : L.T("Своего профиля нет: действуют глобальные настройки. При первом изменении будет создан профиль «50cal - имя игры».");
    public bool CanRollback => _driverState?.CanRollback == true;
    public string LastChangeText => _driverState?.LastChange is { } t ? L.F("Последнее изменение 50cal: {0:dd.MM.yyyy HH:mm}", t.ToLocalTime()) : "";
    public bool HasPendingChanges => DriverRows.Any(r => r.IsModified);

    // ---------- Советчик ----------

    public IReadOnlyList<string> StyleOptions { get; } = [L.T("Соревновательная: максимум FPS"), L.T("Сюжетная: стабильно и красиво")];
    public IReadOnlyList<int> TargetOptions { get; } = [30, 40, 45, 60, 75, 90, 120, 144, 165, 180, 240];

    private GameGoal Goal => _goals.Get(_selected?.Game.ExeName);

    public int StyleIndex
    {
        get => Goal.Style == PlayStyle.Competitive ? 0 : 1;
        set
        {
            if (_selected?.Game.ExeName is not { } exe || value < 0 || value == StyleIndex) return;
            var style = value == 0 ? PlayStyle.Competitive : PlayStyle.Story;
            // Смена режима ставит его обычную цель: 144 для соревновательных, 60 для сюжетных.
            _goals.Set(exe, new GameGoal(style, style == PlayStyle.Competitive ? GameGoals.CompetitiveDefault : GameGoals.StoryDefault));
            OnPropertyChanged();
            OnPropertyChanged(nameof(TargetFps));
            Advise();
        }
    }

    public int TargetFps
    {
        get => Goal.TargetFps;
        set
        {
            if (_selected?.Game.ExeName is not { } exe || value <= 0 || value == TargetFps) return;
            _goals.Set(exe, Goal with { TargetFps = value });
            OnPropertyChanged();
            Advise();
        }
    }

    public bool HasVerdict => _verdict is not null;
    public bool HasNoVerdict => _verdict is null;
    public string AdvisorSummary => _verdict?.Summary.Text ?? "";
    public string AdvisorEmptyText => _selected?.Game.ExeName is null
        ? L.T("Советы строятся по отчётам игровых сессий, а для них нужен exe игры.")
        : L.T("Сыграйте в игру хотя бы несколько минут: советы строятся по логам её сессий, а не по таблице железа.");
    public bool HasDriverAdvice => DriverAvailable && AdviceRows.Any(a => a.Advice.Area == AdviceArea.Driver);

    private void Advise()
    {
        AdviceRows.Clear();
        _verdict = _selected is { } item ? GraphicsAdvisor.Analyze(item.Sessions, Goal, _driverState) : null;
        if (_verdict is not null)
            foreach (var a in _verdict.Advice.Where(a => !ChangedSinceSession(a))) AdviceRows.Add(new AdviceRowViewModel(a, IsWritable(a)));
        foreach (var p in new[] { nameof(HasVerdict), nameof(HasNoVerdict), nameof(AdvisorSummary), nameof(AdvisorEmptyText), nameof(HasDriverAdvice), nameof(StyleIndex), nameof(TargetFps), nameof(HasWritableAdvice) })
            OnPropertyChanged(p);
    }

    // ---------- Запись советов в файл настроек игры (Unreal) ----------

    /// <summary>Совет можно записать в GameUserSettings.ini: игра на Unreal, файл найден, значение и ключ известны.</summary>
    private bool IsWritable(Advice a) =>
        a is { Area: AdviceArea.Game, Setting: { } setting, Suggested: { } value } && _graphics?.Engine == EngineDetector.Unreal && HasConfigFile
        && GraphicsSettingsReader.UnrealKey(setting) is { } k && UnrealConfigWriter.RawValue(k.Key, value) is not null;

    /// <summary>
    /// The advice was made from the settings of the last session; if the config now has another value, the user (or the
    /// Write button) already changed it, and the next session will show the effect.
    /// </summary>
    private bool ChangedSinceSession(Advice a) =>
        a is { Area: AdviceArea.Game, Setting: { } setting, Current: { } then }
        && _graphics?.Settings.FirstOrDefault(x => x.Name == setting)?.Value is { } now && now != then;

    public bool HasWritableAdvice => AdviceRows.Any(r => r.Writable);

    private void WriteGameAdvice()
    {
        if (_selected?.Game is not { MainExe: { } exe } game || ConfigPath is not { } file) return;
        var changes = AdviceRows.Where(r => r.Writable).Select(r => new ConfigChange(r.Advice.Setting!, r.Advice.Suggested!)).ToList();
        if (changes.Count == 0) return;
        var r = UnrealConfigWriter.Apply(game.Name, exe, file, changes, () => _isRunning(Path.GetFileName(exe)), _backups, DateTimeOffset.UtcNow);
        _toast(r.Ok ? L.F("Записано в файл настроек игры: {0}. Копия старого файла сохранена, вернуть можно ниже.", string.Join("; ", r.Changed)) : ConfigError(r));
        if (r.Ok) _ = LoadDetailsAsync();
    }

    private void RestoreBackup(ConfigBackup b)
    {
        var exe = b.Exe ?? _selected?.Game.ExeName ?? "";
        var r = UnrealConfigWriter.Restore(b, () => exe.Length > 0 && _isRunning(exe), _backups, DateTimeOffset.UtcNow);
        _toast(r.Ok ? L.F("Файл настроек игры возвращён к копии от {0:dd.MM HH:mm}.", b.Time.ToLocalTime()) : ConfigError(r));
        if (r.Ok) _ = LoadDetailsAsync();
    }

    internal static string ConfigError(ConfigWriteResult r) => r.ErrorCode switch
    {
        "game-running" => L.T("Игра запущена: закройте её, иначе при выходе она перезапишет файл настроек."),
        "read-only" => L.T("Файл настроек игры только для чтения (кто-то закрыл его от изменений): не трогаем."),
        "nothing-to-change" => L.T("В файле уже стоят эти значения."),
        "no-config" => L.T("Файл настроек игры не найден: запустите игру и выйдите из неё один раз."),
        "damaged" => L.T("Копия повреждена или изменена, возвращать её небезопасно."),
        _ => L.T("Не удалось записать файл настроек: ") + r.Error,
    };

    private void LoadImpacts(GameItemViewModel item)
    {
        ImpactRows.Clear();
        var benchmarks = item.Game.ExeName is { } exe ? BenchmarkRecorder.LoadAll(_sessions.Roots, exe) : [];
        foreach (var i in SettingImpacts.FromBenchmarks(benchmarks).Take(10)) ImpactRows.Add(new ImpactRowViewModel(i));
        foreach (var i in SettingImpacts.FromSessions(item.Sessions).Take(5)) ImpactRows.Add(new ImpactRowViewModel(i));
        var hotkey = OverlayConfig.Load().BenchmarkHotkey;
        BenchmarkNote = benchmarks.Count switch
        {
            0 => L.F("Замеров пока нет. В игре нажмите {0}: 60 секунд кадров с текущими настройками. Поменяйте одну настройку и повторите в том же месте — здесь появится разница.", hotkey),
            1 => L.F("Один замер ({0:dd.MM HH:mm}): {1:0} FPS, 1% low {2:0}. Поменяйте настройку и нажмите {3} в том же месте игры.",
                benchmarks[0].Start.ToLocalTime(), benchmarks[0].Frames.AvgFps ?? 0, benchmarks[0].Frames.Low1Fps ?? 0, hotkey),
            _ => L.F("Замеров: {0}. Новый — {1} в игре.", benchmarks.Count, hotkey),
        };
        OnPropertyChanged(nameof(HasImpacts));
    }

    private void LoadBackups()
    {
        ConfigBackupRows.Clear();
        ImpactRows.Clear();
        if (_selected is { } item)
            foreach (var b in _backups.List(item.Game.Name))
                ConfigBackupRows.Add(new ConfigBackupRowViewModel(b, new RelayCommand(() => RestoreBackup(b))));
        OnPropertyChanged(nameof(HasConfigBackups));
    }

    /// <summary>Подставляет советы для драйвера в выпадающие списки профиля: применяет их пользователь кнопкой «Применить».</summary>
    private void PrepareDriverAdvice()
    {
        var n = 0;
        foreach (var a in AdviceRows.Select(r => r.Advice).Where(a => a.Area == AdviceArea.Driver))
            if (DriverRows.FirstOrDefault(r => r.Def.Id == a.DriverSettingId) is { } row && row.Options.FirstOrDefault(o => o.Value == a.DriverValue) is { } option)
            {
                row.Selected = option;
                n++;
            }
        OnPropertyChanged(nameof(HasPendingChanges));
        _toast(L.F("Подставлено советов: {0}. Проверьте профиль драйвера ниже и нажмите «Применить».", n));
    }

    /// <summary>Первое открытие страницы запускает поиск игр.</summary>
    public void EnsureScanned()
    {
        if (!_scanned && !_scanning) _ = ScanAsync();
    }

    public async Task ScanAsync()
    {
        if (IsScanning) return;
        IsScanning = true;
        Status = L.T("Ищем игры...");
        try
        {
            var (scan, sessions) = await Task.Run(() => (_scan(), SafeSessions()));
            var byExe = sessions.Where(s => !s.IsInProgress).GroupBy(s => s.Game, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => (IReadOnlyList<GameSession>)g.OrderByDescending(s => s.Start).ToList(), StringComparer.OrdinalIgnoreCase);
            _all = scan.Games.Select(g => new GameItemViewModel(g, g.ExeName is { } e && byExe.TryGetValue(e, out var s) ? s : []))
                .OrderByDescending(g => g.LastSession?.Start ?? DateTimeOffset.MinValue).ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            _scanned = true;
            var launchers = scan.Games.GroupBy(g => g.Launcher).OrderByDescending(g => g.Count()).Select(g => $"{g.Key} {g.Count()}");
            Status = _all.Count == 0 ? L.T("Игры не найдены") : L.F("Найдено игр: {0} ({1})", _all.Count, string.Join(", ", launchers));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Status = L.T("Не удалось найти игры: ") + e.Message;
        }
        finally
        {
            IsScanning = false;
        }
        Rebuild();
        OnPropertyChanged(nameof(HasGames));
        OnPropertyChanged(nameof(HasNoGames));
        if (_selected is null && Items.Count > 0) Selected = Items[0];
    }

    private List<GameSession> SafeSessions()
    {
        try { return _sessions.Scan(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    private void Rebuild()
    {
        Items.Clear();
        // Без точек и пробелов: «stalker» находит «S.T.A.L.K.E.R. 2».
        var f = Compact(_filter);
        foreach (var g in _all.Where(g => f.Length == 0 || Compact(g.Name).Contains(f, StringComparison.Ordinal)))
            Items.Add(g);
    }

    private static string Compact(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    private async Task LoadDetailsAsync()
    {
        var version = ++_version;
        SettingRows.Clear();
        DriverRows.Clear();
        ConfigBackupRows.Clear();
        _driverState = null;
        _graphics = null;
        ConfigPath = null;
        ConfigNote = DriverStatus = LastRunText = "";
        RaiseDetails();
        Advise();
        if (_selected is not { } item) return;

        if (item.LastSession is { } s)
            LastRunText = L.F("Последний запуск {0:dd.MM HH:mm}: {1:0} FPS, 1% low {2:0}", s.Start.ToLocalTime(), s.Frames.AvgFps ?? 0, s.Frames.Low1Fps ?? 0);
        OnPropertyChanged(nameof(HasLastRun));

        var users = _users();
        var graphics = await Task.Run(() => GraphicsSettingsReader.Read(item.Game.MainExe, item.Game.Engine, users));
        if (version != _version) return;
        _graphics = graphics;
        foreach (var r in graphics.Settings) SettingRows.Add(new GameSettingRow(SettingTitle(r.Name), r.Value));
        ConfigPath = graphics.ConfigFile is { } cf && cf.StartsWith("%USERPROFILE%", StringComparison.Ordinal) && users.Count > 0
            ? users[0].ProfileDir + cf["%USERPROFILE%".Length..] : graphics.ConfigFile;
        ConfigNote = graphics.Settings.Count > 0 ? ""
            : graphics.Engine switch
            {
                EngineDetector.Unreal => L.T("Файл настроек Unreal пока не найден: игра создаёт его при первом выходе из неё."),
                EngineDetector.Unity => L.T("Настройки Unity этой игры пока не найдены в реестре."),
                null => L.T("Движок не определён: настройки самой игры не читаются, но профиль драйвера работает для любой игры."),
                _ => L.F("Чтение настроек движка {0} пока не поддерживается. Профиль драйвера работает для любой игры.", graphics.Engine),
            };
        RaiseDetails();
        LoadBackups();
        LoadImpacts(item);
        Advise();
        await LoadDoctorAsync(item, version);
        if (version != _version) return;
        await ReadDriverAsync(version);
    }

    private async Task ReadDriverAsync(int version)
    {
        if (_selected?.Game.MainExe is not { } exe)
        {
            DriverAvailable = false;
            DriverStatus = L.T("Не найден exe игры: профиль драйвера привязывается к нему.");
            return;
        }
        IsBusy = true;
        var response = await _send(new TuningRequest { Op = TuningProtocol.Read, Exe = exe });
        IsBusy = false;
        if (version != _version) return;
        ShowDriver(response);
    }

    private void ShowDriver(TuningResponse response)
    {
        DriverRows.Clear();
        _driverState = response.State;
        DriverAvailable = response is { Ok: true, State: not null };
        DriverStatus = response.Ok ? "" : ErrorText(response);
        if (response.State is { } state)
            foreach (var st in state.Settings)
                if (DriverSettingCatalog.Find(st.Id) is { } def)
                {
                    var row = new DriverSettingRowViewModel(def, st);
                    row.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(DriverSettingRowViewModel.IsModified)) OnPropertyChanged(nameof(HasPendingChanges)); };
                    DriverRows.Add(row);
                }
        RaiseDetails();
        Advise();
    }

    /// <summary>Названия настроек в отчётах английские (для ИИ); в окне — на языке интерфейса.</summary>
    internal static string SettingTitle(string en) => en switch
    {
        "Resolution width" => L.T("Ширина разрешения"),
        "Resolution height" => L.T("Высота разрешения"),
        "Window mode" => L.T("Режим окна"),
        "Frame rate limit" => L.T("Ограничение FPS в игре"),
        "Dynamic resolution" => L.T("Динамическое разрешение"),
        "Resolution scale, %" => L.T("Масштаб разрешения, %"),
        "View distance" => L.T("Дальность прорисовки"),
        "Shadows" => L.T("Тени"),
        "Global illumination" => L.T("Глобальное освещение"),
        "Reflections" => L.T("Отражения"),
        "Post-processing" => L.T("Постобработка"),
        "Textures" => L.T("Текстуры"),
        "Effects" => L.T("Эффекты"),
        "Foliage" => L.T("Растительность"),
        "Shading" => L.T("Затенение"),
        "Anti-aliasing" => L.T("Сглаживание"),
        "Quality level index" => L.T("Уровень качества (номер)"),
        _ => en,
    };

    internal static string ErrorText(TuningResponse r) => r.ErrorCode switch
    {
        "no-nvidia" => L.T("Профили драйвера доступны только с видеокартой NVIDIA и её драйвером."),
        "service-unavailable" => L.T("Служба «FiftyCal Monitor» недоступна: профили драйвера меняются через неё (нужны права администратора)."),
        "invalid" => L.T("Служба отклонила запрос: ") + r.Error,
        _ => L.T("Драйвер не принял изменения: ") + r.Error,
    };

    /// <summary>Что уйдёт в службу: id → значение; null = убрать своё значение профиля (вернуть значение NVIDIA/глобальное).</summary>
    internal Dictionary<string, uint?> PendingSettings()
    {
        var d = new Dictionary<string, uint?>();
        foreach (var r in DriverRows.Where(r => r.IsModified && r.Selected is not null))
        {
            var v = r.Selected!.Value;
            d[r.Def.Id.ToString(CultureInfo.InvariantCulture)] = v == r.Def.Default && r.State.Source == "profile" && !r.State.ChangedBy50cal ? null : v;
        }
        return d;
    }

    public async Task ApplyAsync()
    {
        if (_selected?.Game.MainExe is not { } exe || !HasPendingChanges || IsBusy) return;
        var version = _version;
        IsBusy = true;
        var response = await _send(new TuningRequest { Op = TuningProtocol.Apply, Exe = exe, Game = _selected.Name, Settings = PendingSettings() });
        IsBusy = false;
        if (version != _version) return;
        _toast(response.Ok ? L.F("Профиль драйвера сохранён: изменено настроек {0}. Вернуть как было можно кнопкой «Откатить».", response.Changed) : ErrorText(response));
        if (response.Ok || response.State is not null) ShowDriver(response);
    }

    public async Task RollbackAsync()
    {
        if (_selected?.Game.MainExe is not { } exe || IsBusy) return;
        var version = _version;
        IsBusy = true;
        var response = await _send(new TuningRequest { Op = TuningProtocol.Rollback, Exe = exe });
        IsBusy = false;
        if (version != _version) return;
        _toast(response.Ok ? L.F("Настройки драйвера возвращены как было ({0}).", response.Changed) : ErrorText(response));
        if (response.Ok) ShowDriver(response);
    }

    /// <summary>Markdown для ИИ: игра, конфиг, профиль драйвера и последний запуск.</summary>
    internal string Markdown()
    {
        var sb = new StringBuilder();
        var g = _selected!.Game;
        sb.AppendLine($"# 50cal game settings: {g.Name}");
        sb.AppendLine();
        sb.AppendLine("> Generated by 50cal-monitoring. Give this to an AI assistant and ask: \"Which graphics and driver settings should I change for better FPS and fewer stutters on my PC, and why?\"");
        sb.AppendLine();
        sb.AppendLine($"- **Launcher:** {g.Launcher}");
        sb.AppendLine($"- **Exe:** {g.ExeName ?? "?"}");
        if (_selected.LastSession is { } s)
            sb.AppendLine($"- **Last run:** {s.Start.UtcDateTime:yyyy-MM-dd HH:mm} UTC, {s.DurationSeconds / 60:0} min, average {s.Frames.AvgFps:0} FPS, 1% low {s.Frames.Low1Fps:0} FPS; GPU {s.GpuName ?? "?"}, CPU {s.CpuName ?? "?"}");
        sb.AppendLine();
        var graphics = (_graphics ?? new GameGraphics()) with { };
        if (_driverState is { } st)
        {
            var (profile, settings) = DriverTuner.Describe(st);
            graphics = graphics with { DriverProfile = profile, DriverSettings = settings, TunedAt = st.LastChange };
        }
        GameGraphicsMarkdown.Append(sb, graphics, "## Graphics settings now");
        if (_verdict is { } v)
        {
            sb.AppendLine($"## 50cal advisor ({(v.Goal.Style == PlayStyle.Competitive ? "competitive" : "story")} game, goal {v.Goal.TargetFps} FPS)");
            sb.AppendLine($"- {v.Summary.En}");
            sb.AppendLine($"- Sessions used: {string.Join(", ", v.SessionIds)}");
            foreach (var a in v.Advice)
                sb.AppendLine($"- [{a.Area.ToString().ToLowerInvariant()}] **{a.Title.En}**{(a.Current is not null ? $" (now {a.Current})" : "")}: {a.Why.En}");
            sb.AppendLine();
        }
        return sb.ToString();
    }

    private void RaiseDetails()
    {
        foreach (var p in new[] { nameof(HasSettings), nameof(HasConfigFile), nameof(DriverProfileText), nameof(CanRollback), nameof(LastChangeText), nameof(HasPendingChanges), nameof(InstallDir) })
            OnPropertyChanged(p);
    }
}
