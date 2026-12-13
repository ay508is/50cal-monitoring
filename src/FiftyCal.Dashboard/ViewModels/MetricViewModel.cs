using Avalonia.Media;

namespace FiftyCal.Dashboard.ViewModels;

/// <summary>Один показатель на плитке: «CPU · 72 °C», цвет по порогам, полоса заполнения.</summary>
public sealed class MetricViewModel(string title, string unit, string iconKey) : ObservableObject
{
    private float? _value;
    private string _text = "—";
    private string? _sub;
    private Level _level = Level.Offline;
    private double _percent;

    public string Title { get; } = title;
    public string Unit { get; } = unit;
    public string IconKey { get; } = iconKey;

    public float? Value { get => _value; private set => Set(ref _value, value); }
    public string Text { get => _text; private set => Set(ref _text, value); }
    /// <summary>Пояснение под числом: «из 32 ГБ», «hot spot 88 °C».</summary>
    public string? Sub { get => _sub; set => Set(ref _sub, value); }
    /// <summary>Заполнение полосы 0–100 (для памяти, нагрузки).</summary>
    public double Percent { get => _percent; private set => Set(ref _percent, value); }

    public Level Level
    {
        get => _level;
        private set
        {
            if (Set(ref _level, value))
            {
                OnPropertyChanged(nameof(LevelBrush));
                OnPropertyChanged(nameof(ValueBrush));
            }
        }
    }

    public IBrush LevelBrush => new SolidColorBrush(Palette.For(Level));
    /// <summary>Число белое в норме, жёлтое/красное при превышении порога, серое без данных.</summary>
    public IBrush ValueBrush => Level is Level.Warning or Level.Critical ? LevelBrush : Level == Level.Offline ? Palette.TextDimBrush : Palette.TextBrush;

    public bool HasValue => Value is not null;

    public void Update(float? value, string format = "0", Level? level = null, double? percent = null)
    {
        Value = value;
        Text = value is { } v ? v.ToString(format, System.Globalization.CultureInfo.CurrentCulture) : "—";
        Level = value is null ? Level.Offline : level ?? Level.Ok;
        Percent = Math.Clamp(percent ?? (Unit == "%" ? value ?? 0 : 0), 0, 100);
        OnPropertyChanged(nameof(HasValue));
    }

    public void UpdateText(string text, float? value, Level level, double percent = 0)
    {
        Value = value;
        Text = text;
        Level = level;
        Percent = Math.Clamp(percent, 0, 100);
        OnPropertyChanged(nameof(HasValue));
    }
}
