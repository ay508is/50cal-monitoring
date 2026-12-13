using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using FiftyCal.Dashboard.Services;

namespace FiftyCal.Dashboard.Controls;

/// <summary>Столбики последних значений (как «Network» в ките): чем выше, тем ярче.</summary>
public sealed class BarChart : Control
{
    public static readonly StyledProperty<MetricHistory?> HistoryProperty = AvaloniaProperty.Register<BarChart, MetricHistory?>(nameof(History));
    public static readonly StyledProperty<int> RevisionProperty = AvaloniaProperty.Register<BarChart, int>(nameof(Revision));
    public static readonly StyledProperty<int> BarsProperty = AvaloniaProperty.Register<BarChart, int>(nameof(Bars), 24);

    static BarChart()
    {
        AffectsRender<BarChart>(HistoryProperty, RevisionProperty, BarsProperty);
    }

    public MetricHistory? History { get => GetValue(HistoryProperty); set => SetValue(HistoryProperty, value); }
    public int Revision { get => GetValue(RevisionProperty); set => SetValue(RevisionProperty, value); }
    public int Bars { get => GetValue(BarsProperty); set => SetValue(BarsProperty, value); }

    public override void Render(DrawingContext ctx)
    {
        var h = History;
        var b = Bounds;
        if (h is null || h.Count == 0 || b.Width < 10) return;

        var count = Math.Min(Bars, h.Count);
        float max = 1;
        for (var i = h.Count - count; i < h.Count; i++)
            if (h[i].Value is var v && !float.IsNaN(v) && v > max) max = v;

        var slot = b.Width / Bars;
        var w = Math.Max(2, slot * 0.55);
        for (var k = 0; k < count; k++)
        {
            var v = h[h.Count - count + k].Value;
            if (float.IsNaN(v)) continue;
            var frac = Math.Clamp(v / max, 0.04, 1);
            var bh = frac * b.Height;
            var x = b.Width - (count - k) * slot + (slot - w) / 2;
            var color = Lerp(Palette.Copper, Palette.Accent, frac);
            ctx.FillRectangle(new SolidColorBrush(color, 0.55 + 0.45 * frac), new Rect(x, b.Height - bh, w, bh), 1);
        }
    }

    private static Color Lerp(Color a, Color b, double t) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
}
