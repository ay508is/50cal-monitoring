using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace FiftyCal.Dashboard.Controls;

/// <summary>Кольцевой индикатор 0–100 % как в UI-ките: серая дорожка, оранжевая дуга с градиентом, число в центре.</summary>
public sealed class RingGauge : Control
{
    public static readonly StyledProperty<double?> ValueProperty = AvaloniaProperty.Register<RingGauge, double?>(nameof(Value));
    public static readonly StyledProperty<string?> TextProperty = AvaloniaProperty.Register<RingGauge, string?>(nameof(Text));
    public static readonly StyledProperty<double> ThicknessProperty = AvaloniaProperty.Register<RingGauge, double>(nameof(Thickness), 14);
    public static readonly StyledProperty<Color> StartColorProperty = AvaloniaProperty.Register<RingGauge, Color>(nameof(StartColor), Palette.Accent);
    public static readonly StyledProperty<Color> EndColorProperty = AvaloniaProperty.Register<RingGauge, Color>(nameof(EndColor), Palette.Amber);

    static RingGauge()
    {
        AffectsRender<RingGauge>(ValueProperty, TextProperty, ThicknessProperty, StartColorProperty, EndColorProperty);
    }

    public double? Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public string? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public double Thickness { get => GetValue(ThicknessProperty); set => SetValue(ThicknessProperty, value); }
    public Color StartColor { get => GetValue(StartColorProperty); set => SetValue(StartColorProperty, value); }
    public Color EndColor { get => GetValue(EndColorProperty); set => SetValue(EndColorProperty, value); }

    public override void Render(DrawingContext ctx)
    {
        var size = Math.Min(Bounds.Width, Bounds.Height);
        if (size < 10) return;
        var c = new Point(Bounds.Width / 2, Bounds.Height / 2);
        var r = size / 2 - Thickness / 2 - 2;

        ctx.DrawEllipse(null, new Pen(new SolidColorBrush(Palette.Track), Thickness), c, r, r);

        if (Value is { } v && double.IsFinite(v) && v > 0.1)
        {
            var frac = Math.Clamp(v / 100.0, 0, 0.9999);
            var start = -Math.PI / 2;
            var end = start + frac * 2 * Math.PI;
            var g = new StreamGeometry();
            using (var s = g.Open())
            {
                s.BeginFigure(new Point(c.X + r * Math.Cos(start), c.Y + r * Math.Sin(start)), false);
                s.ArcTo(new Point(c.X + r * Math.Cos(end), c.Y + r * Math.Sin(end)), new Size(r, r), 0, frac > 0.5, SweepDirection.Clockwise);
                s.EndFigure(false);
            }
            var brush = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
                GradientStops = { new GradientStop(StartColor, 0), new GradientStop(EndColor, 1) },
            };
            // Мягкое свечение под дугой.
            ctx.DrawGeometry(null, new Pen(new SolidColorBrush(StartColor, 0.18), Thickness + 8, lineCap: PenLineCap.Round), g);
            ctx.DrawGeometry(null, new Pen(brush, Thickness, lineCap: PenLineCap.Round), g);
        }

        var text = Text ?? (Value is { } x && double.IsFinite(x) ? $"{x:0}%" : "—");
        var ft = new FormattedText(text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.Bold), Math.Max(12, size * 0.17), Palette.TextBrush);
        ctx.DrawText(ft, new Point(c.X - ft.Width / 2, c.Y - ft.Height / 2));
    }
}
