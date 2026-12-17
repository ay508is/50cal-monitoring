using FiftyCal.Core.Localization;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using Avalonia.Media;
using FiftyCal.Dashboard.Controls;
using FiftyCal.Dashboard.Services;
using FiftyCal.Sessions;

namespace FiftyCal.Dashboard.ViewModels;

/// <summary>Строка списка сессий.</summary>
public sealed class SessionItemViewModel(GameSession s, GameSession? previous)
{
    public GameSession Session { get; } = s;
    public string Game => SessionsViewModel.GameTitle(Session.Game);
    public string TimeText => Session.Start.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.CurrentCulture);
    public string DurationText => SessionsViewModel.Duration(Session.DurationSeconds);
    public string FpsText => Session.Frames.AvgFps is { } f ? $"{f:0} FPS" : "— FPS";
    public string LowText => Session.Frames.Low1Fps is { } l ? $"1% low {l:0}" : "";
    public string StatusText => Session.IsInProgress ? L.T("идёт сейчас") : Session.EndedBadly ? L.T("оборвалась") : "";
    public IBrush StatusBrush => new SolidColorBrush(Session.EndedBadly ? Palette.Crit : Palette.Ok);
    public bool HasStatus => StatusText.Length > 0;
    public IBrush LevelBrush => new SolidColorBrush(Palette.For(SessionsViewModel.LevelOf(Session)));

    /// <summary>Изменение среднего FPS к прошлым запускам (из отчёта) или к предыдущему запуску этой игры.</summary>
    public string DeltaText
    {
        get
        {
            var d = Session.Comparison?.AvgFpsChangePercent
                ?? (previous?.Frames.AvgFps is > 0 && Session.Frames.AvgFps is { } now ? (now - previous.Frames.AvgFps.Value) / previous.Frames.AvgFps.Value * 100 : null);
            return d is { } x && Math.Abs(x) >= 1 ? (x > 0 ? "+" : "−") + Math.Abs(x).ToString("0", CultureInfo.CurrentCulture) + "%" : "";
        }
    }
    public IBrush DeltaBrush => new SolidColorBrush(DeltaText.StartsWith('−') ? Palette.Warn : Palette.Ok);
}

/// <summary>Плитка показателя выбранной сессии.</summary>
public sealed record SessionTile(string Title, string Value, string Unit, string Sub, IBrush SubBrush);

public sealed record SessionFindingViewModel(string Text, IBrush Brush, string LevelText);

public sealed record ComparisonRow(string Metric, string Now, string Before, string Change, IBrush ChangeBrush);

/// <summary>
/// Страница «Игровые сессии»: список запусков игр, выбранная сессия (плитки, графики, выводы, сравнение),
/// копирование отчёта для ИИ. Данные: json-отчёты службы (<see cref="SessionScanner"/>).
/// </summary>
public sealed class SessionsViewModel : ObservableObject
{
    public static readonly string AllGames = L.T("Все игры");
    private const int MaxShown = 150;

    private readonly SessionScanner _scanner;
    private readonly Action<string> _toast;
    private List<GameSession> _all = [];
    private SessionItemViewModel? _selected;
    private string _game = AllGames;
    private int _revision;

    public SessionsViewModel(SessionScanner scanner, Action<string> toast)
    {
        _scanner = scanner;
        _toast = toast;
        CopyCommand = new RelayCommand(async () =>
        {
            if (_selected is null || CopyToClipboard is null) return;
            var md = _scanner.MarkdownOf(_selected.Session);
            try
            {
                var text = md is not null ? await File.ReadAllTextAsync(md) : SessionMarkdown.Render(_selected.Session);
                await CopyToClipboard(text);
                _toast(L.T("Отчёт о сессии скопирован: вставьте его в чат с ИИ"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _toast(L.T("Не удалось прочитать отчёт: ") + ex.Message);
            }
        });
        OpenCommand = new RelayCommand(() =>
        {
            if (_selected is null) return;
            if (_scanner.MarkdownOf(_selected.Session) is not { } md || !Shell.Open(md))
                _toast(_selected.Session.IsInProgress ? L.T("Игра ещё идёт: отчёт появится после выхода из неё") : L.T("Файл отчёта не найден"));
        });
        RevealCommand = new RelayCommand(() =>
        {
            if (_selected is not null && _scanner.MarkdownOf(_selected.Session) is { } md) Shell.Reveal(md);
        });
        OpenFolderCommand = new RelayCommand(() =>
        {
            if (!Shell.Open(_scanner.PrimaryDirectory)) _toast(L.T("Папка с отчётами появится после первой игры"));
        });
    }

    public Func<string, Task>? CopyToClipboard { get; set; }
    public SessionScanner Scanner => _scanner;
    public ICommand CopyCommand { get; }
    public ICommand OpenCommand { get; }
    public ICommand RevealCommand { get; }
    public ICommand OpenFolderCommand { get; }

    public ObservableCollection<SessionItemViewModel> Items { get; } = [];
    public ObservableCollection<string> Games { get; } = [AllGames];
    public bool HasSessions => _all.Count > 0;
    public bool HasNoSessions => _all.Count == 0;
    public string Folder => _scanner.PrimaryDirectory;

    public string SelectedGame
    {
        get => _game;
        set
        {
            if (!Set(ref _game, value ?? AllGames)) return;
            Rebuild();
        }
    }

    public SessionItemViewModel? Selected
    {
        get => _selected;
        set
        {
            if (!Set(ref _selected, value)) return;
            BuildDetail();
        }
    }

    public bool HasSelection => _selected is not null;

    // ---------- Список ----------

    public void Apply(IReadOnlyList<GameSession> sessions)
    {
        var keep = _selected?.Session;
        var changed = sessions.Count != _all.Count || sessions.Where((s, i) => s.Id != _all[i].Id || s.End != _all[i].End).Any();
        _all = sessions.ToList();
        if (!changed && Items.Count > 0) return;

        var games = _all.Select(s => s.Game).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(g => g, StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var g in Games.Skip(1).Where(g => !games.Contains(g)).ToList()) Games.Remove(g);
        foreach (var g in games.Where(g => !Games.Contains(g))) Games.Add(g);
        if (!Games.Contains(_game)) { _game = AllGames; OnPropertyChanged(nameof(SelectedGame)); }

        Rebuild(keep);
        OnPropertyChanged(nameof(HasSessions));
        OnPropertyChanged(nameof(HasNoSessions));
    }

    private void Rebuild(GameSession? keep = null)
    {
        keep ??= _selected?.Session;
        Items.Clear();
        var shown = _all.Where(s => _game == AllGames || string.Equals(s.Game, _game, StringComparison.OrdinalIgnoreCase)).Take(MaxShown).ToList();
        foreach (var s in shown)
        {
            var prev = _all.FirstOrDefault(p => p.Start < s.Start && string.Equals(p.Game, s.Game, StringComparison.OrdinalIgnoreCase) && !p.IsInProgress);
            Items.Add(new SessionItemViewModel(s, prev));
        }
        Selected = Items.FirstOrDefault(i => keep is not null && i.Session.Id == keep.Id && i.Session.Game == keep.Game) ?? Items.FirstOrDefault();
        if (Selected is not null) BuildDetail();
    }

    // ---------- Выбранная сессия ----------

    public string Title { get; private set; } = "";
    public string Subtitle { get; private set; } = "";
    public string EndText { get; private set; } = "";
    /// <summary>Frame budget and display line (CPU vs GPU per frame, V-Sync, latency, pacing); empty without PresentMon detail.</summary>
    public string PacingText { get; private set; } = "";
    public bool HasPacing => PacingText.Length > 0;
    public string NetworkText { get; private set; } = "";
    public bool HasNetwork => NetworkText.Length > 0;
    public IBrush EndBrush { get; private set; } = Palette.TextDimBrush;
    public string ComparisonNote { get; private set; } = "";
    public IReadOnlyList<SessionTile> Tiles { get; private set; } = [];
    public IReadOnlyList<SessionFindingViewModel> Findings { get; private set; } = [];
    public IReadOnlyList<ComparisonRow> Comparison { get; private set; } = [];
    public bool HasComparison => Comparison.Count > 0;
    public IReadOnlyList<ChartSeries> FpsSeries { get; private set; } = [];
    public IReadOnlyList<ChartSeries> TempSeries { get; private set; } = [];
    public IReadOnlyList<ChartSeries> ClockSeries { get; private set; } = [];
    public double ChartSeconds { get; private set; } = 60;
    /// <summary>Последние запуски этой игры до выбранного: средний FPS, 1% low и отметки «что-то поменялось».</summary>
    public IReadOnlyList<FiftyCal.Dashboard.Controls.RunPoint> RunHistory { get; private set; } = [];
    /// <summary>Что менялось между этими запусками, новые сверху: «12.12 20:15 — драйвер видеокарты: 566.14 → 572.16».</summary>
    public IReadOnlyList<string> RunChanges { get; private set; } = [];
    public bool HasRunHistory => RunHistory.Count >= 2;
    public bool HasRunChanges => RunChanges.Count > 0;
    public int Revision { get => _revision; private set => Set(ref _revision, value); }

    private void BuildDetail()
    {
        if (_selected?.Session is not { } s)
        {
            OnPropertyChanged(nameof(HasSelection));
            return;
        }
        var f = s.Frames;
        var h = s.Hardware;
        var c = s.Comparison;

        Title = GameTitle(s.Game);
        Subtitle = $"{s.Start.ToLocalTime():dd.MM.yyyy HH:mm} – {s.End.ToLocalTime():HH:mm} · {Duration(s.DurationSeconds)}"
                   + (f.Source == "frames" ? L.F(" · {0:N0} кадров", f.Frames) : L.T(" · только посекундный FPS"));
        (EndText, EndBrush) = s.EndReason switch
        {
            EndReasons.Interrupted => (L.T("Сессия оборвалась: сбой или пропало питание"), Brush(Palette.Crit)),
            EndReasons.InProgress => (L.T("Игра идёт сейчас, отчёт обновляется раз в минуту"), Brush(Palette.Ok)),
            EndReasons.AgentStopped => (L.T("Мониторинг остановлен во время игры"), Brush(Palette.TextDim)),
            _ => (L.T("Игра закрыта"), Brush(Palette.TextDim)),
        };

        Tiles =
        [
            new(L.T("Средний FPS"), N(f.AvgFps), "", Delta(f.AvgFps, c?.AvgFps, true, "%"), DeltaBrush(f.AvgFps, c?.AvgFps, true)),
            new("1% low", N(f.Low1Fps), "FPS", Delta(f.Low1Fps, c?.Low1Fps, true, "%"), DeltaBrush(f.Low1Fps, c?.Low1Fps, true)),
            new("0.1% low", N(f.Low01Fps), "FPS", f.MinFps1s is { } mn ? L.F("худшая секунда {0:0} FPS", mn) : "", Palette.TextDimBrush),
            new(L.T("Статтеры"), N(f.StuttersPerMinute, "0.#"), L.T("в мин"), f.Hitches100Ms > 0 ? L.F("рывков ≥100 мс: {0}", f.Hitches100Ms) : L.F("всего {0}", f.Stutters), Palette.TextDimBrush),
            new(L.T("CPU макс."), N(h.CpuTemp?.Max), "°C", h.CpuTemp is null ? L.T("нет датчика (PawnIO)") : Delta(h.CpuTemp.Max, c?.CpuTempMax, false, " °C"), DeltaBrush(h.CpuTemp?.Max, c?.CpuTempMax, false)),
            new(L.T("GPU макс."), N(h.GpuTemp?.Max), "°C", h.GpuHotSpot is { } hs ? $"hot spot {hs.Max:0} °C" : Delta(h.GpuTemp?.Max, c?.GpuTempMax, false, " °C"), Palette.TextDimBrush),
        ];

        Findings = s.Findings.Count == 0
            ? [new SessionFindingViewModel(L.T("Ничего необычного: без перегрева, нехватки памяти, частых статтеров и падения FPS к прошлым запускам."), Brush(Palette.Ok), L.T("Норма"))]
            : s.Findings.Select(x => new SessionFindingViewModel(L.Pick(string.IsNullOrWhiteSpace(x.TextRu) ? x.Text : x.TextRu, x.Text, x.TextUk),
                Brush(x.Severity switch { "critical" => Palette.Crit, "warning" => Palette.Warn, _ => Palette.Steel }),
                x.Severity switch { "critical" => L.T("Критично"), "warning" => L.T("Внимание"), _ => L.T("Инфо") })).ToList();

        ComparisonNote = c is null
            ? L.T("Это первый сохранённый запуск этой игры: следующие будут сравниваться с ним.")
            : L.F("Сравнение с медианой {0} прошлых запусков этой игры.", c.PreviousRuns);
        Comparison = c is null ? [] :
        [
            Row(L.T("Средний FPS"), f.AvgFps, c.AvgFps, true),
            Row("1% low, FPS", f.Low1Fps, c.Low1Fps, true),
            Row(L.T("Статтеры в минуту"), f.StuttersPerMinute, c.StuttersPerMinute, false, "0.#"),
            Row(L.T("CPU, макс. °C"), h.CpuTemp?.Max, c.CpuTempMax, false),
            Row(L.T("GPU, макс. °C"), h.GpuTemp?.Max, c.GpuTempMax, false),
            Row(L.T("Частота CPU, МГц"), h.CpuClockMhz?.Avg, c.CpuClockAvg, true),
            Row(L.T("Частота GPU, МГц"), h.GpuClockMhz?.Avg, c.GpuClockAvg, true),
            Row(L.T("Видеопамять, макс. ГБ"), h.VramUsedMb?.Max / 1024, c.VramMaxMb / 1024, false, "0.0"),
        ];

        // Графики по точкам таймлайна (раз в 30 с), время по оси X = реальное время игры.
        var cap = Math.Max(2, s.Timeline.Count + 1);
        MetricHistory fps = new(cap), low = new(cap), cpuT = new(cap), gpuT = new(cap), cpuC = new(cap), gpuC = new(cap);
        foreach (var p in s.Timeline)
        {
            var t = s.Start.AddSeconds(p.T);
            fps.Add(t, F(p.Fps));
            low.Add(t, F(p.Low1Fps));
            cpuT.Add(t, F(p.CpuTempMax));
            gpuT.Add(t, F(p.GpuTempMax));
            cpuC.Add(t, F(p.CpuClockMhz));
            gpuC.Add(t, F(p.GpuClockMhz));
        }
        FpsSeries = [new("FPS", fps, Palette.Accent), new("1% low", low, Palette.Steel, Fill: false)];
        TempSeries = [new("CPU", cpuT, Palette.Accent), new("GPU", gpuT, Palette.Steel, Fill: false)];
        ClockSeries = [new("CPU", cpuC, Palette.Amber), new("GPU", gpuC, Palette.Steel, Fill: false)];
        ChartSeconds = Math.Max(60, s.Timeline.Count > 0 ? s.Timeline[^1].T : s.DurationSeconds);

        BuildRunHistory(s);
        PacingText = Pacing(s);
        NetworkText = Network(s);

        foreach (var name in new[] { nameof(RunHistory), nameof(RunChanges), nameof(HasRunHistory), nameof(HasRunChanges), nameof(Title), nameof(Subtitle), nameof(EndText), nameof(EndBrush), nameof(PacingText), nameof(HasPacing), nameof(NetworkText), nameof(HasNetwork), nameof(Tiles), nameof(Findings),
                     nameof(ComparisonNote), nameof(Comparison), nameof(HasComparison), nameof(FpsSeries), nameof(TempSeries), nameof(ClockSeries),
                     nameof(ChartSeconds), nameof(HasSelection) })
            OnPropertyChanged(name);
        Revision++;
    }

    private const int MaxRuns = 20;

    private static string Pacing(GameSession s)
    {
        if (s.FramePacing is not { } p) return "";
        string Pct(double? v) => v is { } x ? (x * 100).ToString("0") + "%" : "—";
        var parts = new List<string>();
        if (p.AvgCpuBusyMs is { } cpu && p.AvgGpuBusyMs is { } gpu)
        {
            var bound = p.CpuLimitedShare >= 0.5 ? L.T("упор в процессор") : p.GpuLimitedShare >= 0.5 ? L.T("упор в видеокарту") : L.T("упор в ограничитель FPS или V-Sync");
            parts.Add(L.F("Кадр: CPU {0:0.0} мс, GPU {1:0.0} мс, {2} (GPU {3}, CPU {4} кадров)", cpu, gpu, bound, Pct(p.GpuLimitedShare), Pct(p.CpuLimitedShare)));
        }
        if (p.RefreshHz is { } hz)
            parts.Add(L.F("экран {0} Гц, V-Sync {1}", hz, p.VSyncShare is >= 0.5 ? L.T("вкл.") : p.VSyncShare is null ? "—" : L.T("выкл.")));
        if (p.AvgLatencyMs is { } lat) parts.Add(L.F("задержка до экрана {0:0} мс", lat));
        if (p.PacingErrorShare is { } pe) parts.Add(L.F("неровных кадров {0}", Pct(pe)));
        return string.Join(" · ", parts);
    }

    private static string Network(GameSession s)
    {
        if (s.Network is not { } n) return "";
        var parts = new List<string> { n.Connection switch { "wifi" => L.T("Сеть: Wi-Fi"), "ethernet" => L.T("Сеть: кабель"), _ => L.T("Сеть") } };
        foreach (var p in n.Pings)
        {
            var name = p.Kind switch { FiftyCal.Core.Network.PingTargets.Gateway => L.T("роутер"), FiftyCal.Core.Network.PingTargets.Isp => L.T("провайдер"), _ => L.T("сервер игры") };
            parts.Add(L.F("{0} {1:0} мс (джиттер {2:0.#}, потери {3:0.#}%)", name, p.AvgMs, p.JitterMs, p.LossPercent));
        }
        if (n.Others.FirstOrDefault() is { } o && o.AvgDownMbps + o.AvgUpMbps >= 1)
            parts.Add(L.F("канал грузил {0}: {1:0.#} Мбит/с", o.Name, o.AvgDownMbps + o.AvgUpMbps));
        return string.Join(" · ", parts);
    }

    private void BuildRunHistory(GameSession s)
    {
        var runs = _all.Where(x => string.Equals(x.Game, s.Game, StringComparison.OrdinalIgnoreCase) && x.Start <= s.Start && (!x.IsInProgress || x.Id == s.Id))
            .OrderBy(x => x.Start).ToList();
        runs = runs.Skip(Math.Max(0, runs.Count - MaxRuns)).ToList();
        var points = new List<FiftyCal.Dashboard.Controls.RunPoint>();
        var changes = new List<string>();
        for (var i = 0; i < runs.Count; i++)
        {
            var r = runs[i];
            var what = new List<string>();
            if (i > 0)
            {
                what.AddRange(SessionAnalyzer.GraphicsChanges(runs[i - 1].Graphics, r.Graphics).Take(3));
                foreach (var c in r.ChangesSincePrevious ?? [])
                    what.Add($"{L.Pick(SessionAnalyzer.KindLabel(c.Kind).Ru, c.Item, SessionAnalyzer.KindLabel(c.Kind).Uk)}: {c.Before ?? "—"} → {c.After ?? "—"}");
            }
            points.Add(new(r.Frames.AvgFps, r.Frames.Low1Fps, what.Count > 0, r.Id == s.Id));
            if (what.Count > 0) changes.Add($"{r.Start.ToLocalTime():dd.MM HH:mm} — {string.Join("; ", what)}");
        }
        changes.Reverse();
        RunHistory = points;
        RunChanges = changes.Take(6).ToList();
    }

    // ---------- Форматирование ----------

    internal static string GameTitle(string exe) => exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? exe[..^4] : exe;

    internal static string Duration(double seconds)
    {
        var t = TimeSpan.FromSeconds(seconds);
        return t.TotalHours >= 1 ? L.F("{0} ч {1} мин", (int)t.TotalHours, t.Minutes) : t.TotalMinutes >= 1 ? L.F("{0} мин", t.Minutes) : L.F("{0} с", t.Seconds);
    }

    internal static Level LevelOf(GameSession s) =>
        s.Findings.Any(f => f.Severity == "critical") ? Level.Critical
        : s.Findings.Any(f => f.Severity == "warning") ? Level.Warning
        : Level.Ok;

    private static ComparisonRow Row(string name, double? now, double? before, bool higherIsBetter, string fmt = "0")
    {
        var change = now is { } a && before is > 0 ? (a - before.Value) / before.Value * 100 : (double?)null;
        var text = change is { } x ? (x > 0 ? "+" : x < 0 ? "−" : "") + Math.Abs(x).ToString("0", CultureInfo.CurrentCulture) + "%" : "";
        var good = change is { } y && Math.Abs(y) >= 5 ? (y > 0) == higherIsBetter : (bool?)null;
        return new ComparisonRow(name, N(now, fmt), N(before, fmt), text,
            good is null ? Palette.TextDimBrush : Brush(good.Value ? Palette.Ok : Palette.Warn));
    }

    private static string Delta(double? now, double? before, bool percent, string unit)
    {
        if (now is not { } a || before is not { } b || b == 0) return before is null ? "" : L.T("как раньше");
        var d = percent ? (a - b) / b * 100 : a - b;
        if (Math.Abs(d) < 1) return L.T("как раньше");
        return (d > 0 ? "+" : "−") + Math.Abs(d).ToString("0", CultureInfo.CurrentCulture) + unit + L.T(" к прошлым");
    }

    private static IBrush DeltaBrush(double? now, double? before, bool higherIsBetter)
    {
        if (now is not { } a || before is not > 0) return Palette.TextDimBrush;
        var d = (a - before.Value) / before.Value;
        if (Math.Abs(d) < 0.05) return Palette.TextDimBrush;
        return Brush((d > 0) == higherIsBetter ? Palette.Ok : Palette.Warn);
    }

    private static string N(double? v, string fmt = "0") => v is { } x ? x.ToString(fmt, CultureInfo.CurrentCulture) : "—";
    private static float? F(double? v) => v is { } x ? (float)x : null;
    private static IBrush Brush(Color c) => new SolidColorBrush(c);
}
