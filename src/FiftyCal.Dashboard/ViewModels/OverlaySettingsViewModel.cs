using FiftyCal.Core.Localization;
using System.Collections.ObjectModel;
using System.Windows.Input;
using Avalonia.Media;
using FiftyCal.Core.Live;

namespace FiftyCal.Dashboard.ViewModels;

public sealed class OverlayMetricItem(OverlayMetric metric, bool enabled, Action changed) : ObservableObject
{
    private bool _enabled = enabled;
    public string Id => metric.Id;
    public string Title => L.T(metric.Title);
    public string Group => metric.Group;
    public bool IsEnabled { get => _enabled; set { if (Set(ref _enabled, value)) changed(); } }
}

public sealed record PreviewCell(string Text, IBrush Brush);

public sealed record PreviewRow(string Label, IReadOnlyList<PreviewCell> Cells, bool IsFirst);

/// <summary>
/// Раздел «Оверлей» в настройках Bullet Monitor. Каждое изменение сразу пишется в overlay.json,
/// оверлей следит за файлом и перестраивается без перезапуска, так что видно прямо в игре.
/// </summary>
public sealed class OverlaySettingsViewModel : ObservableObject
{
    public static readonly string[] LayoutOptions = [L.T("Блок"), L.T("Одна строка")];
    public static readonly string[] PositionOptions =
    [
        L.T("Слева сверху"), L.T("Сверху по центру"), L.T("Справа сверху"), L.T("Слева по центру"),
        L.T("Справа по центру"), L.T("Слева снизу"), L.T("Снизу по центру"), L.T("Справа снизу"),
    ];
    private static readonly OverlayPosition[] PositionValues =
    [
        OverlayPosition.TopLeft, OverlayPosition.Top, OverlayPosition.TopRight, OverlayPosition.Left,
        OverlayPosition.Right, OverlayPosition.BottomLeft, OverlayPosition.Bottom, OverlayPosition.BottomRight,
    ];
    public static readonly string[] ThemeKeys = [.. OverlayConfig.Themes.Keys, OverlayConfig.CustomTheme];

    private readonly string? _path;
    private readonly OverlayConfig _cfg;
    private bool _loading;
    private LiveSnapshot? _live;

    public OverlaySettingsViewModel(string? path = null)
    {
        _path = path;
        _loading = true;
        _cfg = OverlayConfig.Load(path);

        var enabled = _cfg.EffectiveMetrics;
        // Сначала включённые в их порядке, затем остальные по каталогу.
        foreach (var id in enabled)
            Metrics.Add(new(OverlayConfig.Catalog.First(m => m.Id == id), true, Changed));
        foreach (var m in OverlayConfig.Catalog.Where(m => !enabled.Contains(m.Id)))
            Metrics.Add(new(m, false, Changed));

        MoveUpCommand = new RelayCommand(p => Move(p as OverlayMetricItem, -1));
        MoveDownCommand = new RelayCommand(p => Move(p as OverlayMetricItem, +1));
        ResetCommand = new RelayCommand(Reset);
        _loading = false;
        RebuildPreview();
    }

    public ObservableCollection<OverlayMetricItem> Metrics { get; } = [];
    public IReadOnlyList<string> Layouts => LayoutOptions;
    public IReadOnlyList<string> Positions => PositionOptions;
    public IReadOnlyList<string> Themes { get; } = ThemeKeys.Select(k => k == OverlayConfig.CustomTheme ? L.T("Свои цвета") : k).ToArray();

    public ICommand MoveUpCommand { get; }
    public ICommand MoveDownCommand { get; }
    public ICommand ResetCommand { get; }

    public int LayoutIndex
    {
        get => (int)_cfg.Layout;
        set { _cfg.Layout = (OverlayLayoutMode)Math.Clamp(value, 0, 1); Changed(); OnPropertyChanged(nameof(IsLine)); }
    }

    public bool IsLine => _cfg.Layout == OverlayLayoutMode.Line;

    public int PositionIndex
    {
        get => Array.IndexOf(PositionValues, _cfg.Position);
        set { if (value >= 0 && value < PositionValues.Length) { _cfg.Position = PositionValues[value]; Changed(); } }
    }

    public bool StretchLine { get => _cfg.StretchLine; set { _cfg.StretchLine = value; Changed(); } }
    public bool ShowLabels { get => _cfg.ShowLabels; set { _cfg.ShowLabels = value; Changed(); } }
    public bool StartVisible { get => _cfg.StartVisible; set { _cfg.StartVisible = value; Changed(); } }
    public bool OnlyWhenGameRunning { get => _cfg.OnlyWhenGameRunning; set { _cfg.OnlyWhenGameRunning = value; Changed(); } }
    public bool FollowForegroundMonitor { get => _cfg.FollowForegroundMonitor; set { _cfg.FollowForegroundMonitor = value; Changed(); } }

    public decimal FontSize { get => (decimal)_cfg.FontSize; set { _cfg.FontSize = (float)Math.Clamp(value, 6, 40); Changed(); } }
    public decimal Margin { get => _cfg.Margin; set { _cfg.Margin = (int)Math.Clamp(value, 0, 400); Changed(); } }
    public double OpacityPercent { get => Math.Round(_cfg.BackgroundOpacity * 100); set { _cfg.BackgroundOpacity = (float)Math.Clamp(value / 100, 0, 1); Changed(); } }

    public string Hotkey { get => _cfg.Hotkey; set { _cfg.Hotkey = value.Trim(); Changed(); } }
    public string BenchmarkHotkey { get => _cfg.BenchmarkHotkey; set { _cfg.BenchmarkHotkey = (value ?? "").Trim(); Changed(); } }

    public int ThemeIndex
    {
        get => Math.Max(0, Array.IndexOf(ThemeKeys, _cfg.Theme));
        set
        {
            if (value < 0 || value >= ThemeKeys.Length) return;
            // При переходе на «свои цвета» стартуем с текущей темы, чтобы было что править.
            if (ThemeKeys[value] == OverlayConfig.CustomTheme && _cfg.Theme != OverlayConfig.CustomTheme)
                _cfg.CustomColors = _cfg.Colors;
            _cfg.Theme = ThemeKeys[value];
            Changed();
            OnPropertyChanged(nameof(IsCustomTheme));
            RaiseColors();
        }
    }

    public bool IsCustomTheme => _cfg.Theme == OverlayConfig.CustomTheme;

    public string LabelColor { get => _cfg.Colors.Label; set => SetColor(value, (c, v) => c with { Label = v }); }
    public string ValueColor { get => _cfg.Colors.Value; set => SetColor(value, (c, v) => c with { Value = v }); }
    public string DimColor { get => _cfg.Colors.Dim; set => SetColor(value, (c, v) => c with { Dim = v }); }
    public string BackgroundColor { get => _cfg.Colors.Background; set => SetColor(value, (c, v) => c with { Background = v }); }

    private void SetColor(string value, Func<OverlayColors, string, OverlayColors> with)
    {
        if (OverlayConfig.ParseColor(value) is null) return; // сохраняем только корректный #RRGGBB
        var hex = "#" + value.Trim().TrimStart('#').ToUpperInvariant();
        _cfg.CustomColors = with(_cfg.Colors, hex);
        _cfg.Theme = OverlayConfig.CustomTheme;
        OnPropertyChanged(nameof(ThemeIndex));
        OnPropertyChanged(nameof(IsCustomTheme));
        Changed();
    }

    private void RaiseColors()
    {
        foreach (var n in new[] { nameof(LabelColor), nameof(ValueColor), nameof(DimColor), nameof(BackgroundColor) })
            OnPropertyChanged(n);
    }

    // Предпросмотр: те же строки, что нарисует оверлей, на живых данных (или на примере, пока службы нет).

    private IReadOnlyList<PreviewRow> _preview = [];
    public IReadOnlyList<PreviewRow> Preview { get => _preview; private set => Set(ref _preview, value); }
    public IBrush PreviewBackground { get; private set; } = Brushes.Black;
    public IBrush PreviewLabelBrush { get; private set; } = Brushes.Orange;
    public double PreviewFontSize => _cfg.FontSize * 96 / 72;

    public void ApplyLive(LiveSnapshot s)
    {
        _live = s;
        RebuildPreview();
    }

    private static readonly LiveSnapshot Sample = new()
    {
        Game = "game.exe", Fps = 144, FrameTimeMs = 6.9f, Low1Fps = 98, Low01Fps = 71, Stutters = 1,
        CpuLoad = 37, CpuTemp = 88, CpuPowerW = 55, CpuClockMhz = 4500,
        GpuLoad = 98, GpuTemp = 76, GpuHotSpot = 88, GpuPowerW = 105, GpuClockMhz = 2610,
        VramUsedMb = 6800, VramTotalMb = 8192, RamUsedGb = 18.7f, RamTotalGb = 31.3f,
        BatteryPercent = 64, BatteryDischargeW = 45,
    };

    private void RebuildPreview()
    {
        var colors = _cfg.Colors;
        IBrush B(string hex) => OverlayConfig.ParseColor(hex) is { } c ? new SolidColorBrush(Color.FromRgb(c.R, c.G, c.B)) : Brushes.White;
        var bg = OverlayConfig.ParseColor(colors.Background) ?? ((byte)0, (byte)0, (byte)0);
        PreviewBackground = new SolidColorBrush(Color.FromArgb((byte)(Math.Clamp(_cfg.BackgroundOpacity, 0, 1) * 255), bg.R, bg.G, bg.B));
        PreviewLabelBrush = B(colors.Label);

        var snapshot = _live?.Fps is not null ? _live : (_live ?? Sample) with
        {
            Fps = Sample.Fps, FrameTimeMs = Sample.FrameTimeMs, Low1Fps = Sample.Low1Fps, Low01Fps = Sample.Low01Fps, Stutters = Sample.Stutters,
        };
        var rows = OverlayLayout.Build(snapshot, true, false, _cfg.EffectiveMetrics);
        Preview = rows.Select((r, i) => new PreviewRow(_cfg.ShowLabels ? r.Label : "",
            r.Cells.Select(c => new PreviewCell(c.Text, B(c.Severity switch
            {
                OverlaySeverity.Dim => colors.Dim,
                OverlaySeverity.Good => colors.Good,
                OverlaySeverity.Warn => colors.Warn,
                OverlaySeverity.Critical => colors.Critical,
                _ => colors.Value,
            }))).ToList(), i == 0)).ToList();
        OnPropertyChanged(nameof(PreviewBackground));
        OnPropertyChanged(nameof(PreviewLabelBrush));
        OnPropertyChanged(nameof(PreviewFontSize));
        OnPropertyChanged(nameof(ShowLabels));
    }

    private void Move(OverlayMetricItem? item, int delta)
    {
        if (item is null) return;
        var i = Metrics.IndexOf(item);
        var j = i + delta;
        if (i < 0 || j < 0 || j >= Metrics.Count) return;
        Metrics.Move(i, j);
        Changed();
    }

    private void Reset()
    {
        var d = new OverlayConfig();
        _loading = true;
        _cfg.Layout = d.Layout; _cfg.Position = d.Position; _cfg.StretchLine = d.StretchLine; _cfg.ShowLabels = d.ShowLabels;
        _cfg.Margin = d.Margin; _cfg.FontSize = d.FontSize; _cfg.BackgroundOpacity = d.BackgroundOpacity; _cfg.Theme = d.Theme;
        _cfg.CustomColors = d.CustomColors; _cfg.Metrics = [.. d.Metrics];
        Metrics.Clear();
        foreach (var id in OverlayConfig.DefaultMetrics)
            Metrics.Add(new(OverlayConfig.Catalog.First(m => m.Id == id), true, Changed));
        foreach (var m in OverlayConfig.Catalog.Where(m => !OverlayConfig.DefaultMetrics.Contains(m.Id)))
            Metrics.Add(new(m, false, Changed));
        _loading = false;
        Changed();
        OnPropertyChanged(string.Empty);
    }

    /// <summary>Последнее сохранение удалось (false = нет доступа к %LocalAppData%).</summary>
    public bool Saved { get; private set; } = true;

    private void Changed()
    {
        if (_loading) return;
        _cfg.Metrics = Metrics.Where(m => m.IsEnabled).Select(m => m.Id).ToList();
        Saved = _cfg.Save(_path);
        RebuildPreview();
    }

    /// <summary>Текущие настройки (для тестов).</summary>
    public OverlayConfig Snapshot() => _cfg.Clone();
}
