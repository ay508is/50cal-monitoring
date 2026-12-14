using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using FiftyCal.Dashboard.Services;

namespace FiftyCal.Dashboard.Controls;

/// <summary>Одна линия графика: история показателя и цвет.</summary>
public sealed record ChartSeries(string Name, MetricHistory History, Color Color, bool Fill = true);

/// <summary>
/// Линейный график в стиле UI-кита: оранжевая линия, заливка градиентом вниз, светящаяся точка на конце,
/// сетка и подписи осей. Перерисовывается при смене <see cref="Revision"/>.
/// </summary>
public sealed class LineChart : Control
{
    public static readonly StyledProperty<IReadOnlyList<ChartSeries>?> SeriesProperty =
        AvaloniaProperty.Register<LineChart, IReadOnlyList<ChartSeries>?>(nameof(Series));
    public static readonly StyledProperty<int> RevisionProperty = AvaloniaProperty.Register<LineChart, int>(nameof(Revision));
    public static readonly StyledProperty<double> WindowSecondsProperty = AvaloniaProperty.Register<LineChart, double>(nameof(WindowSeconds), 300);
    public static readonly StyledProperty<double> YMinProperty = AvaloniaProperty.Register<LineChart, double>(nameof(YMin));
    /// <summary>Верх шкалы; NaN = подобрать по данным.</summary>
    public static readonly StyledProperty<double> YMaxProperty = AvaloniaProperty.Register<LineChart, double>(nameof(YMax), double.NaN);
    public static readonly StyledProperty<bool> ShowAxesProperty = AvaloniaProperty.Register<LineChart, bool>(nameof(ShowAxes), true);
    public static readonly StyledProperty<bool> ShowDotProperty = AvaloniaProperty.Register<LineChart, bool>(nameof(ShowDot), true);

    private static readonly Typeface LabelFace = new(FontFamily.Default);
    private static readonly IBrush GridBrush = new SolidColorBrush(Color.Parse("#22262D"));
    private static readonly IPen GridPen = new Pen(GridBrush, 1);
    private static readonly IPen AxisPen = new Pen(new SolidColorBrush(Color.Parse("#3A4048")), 1);

    static LineChart()
    {
        AffectsRender<LineChart>(SeriesProperty, RevisionProperty, WindowSecondsProperty, YMinProperty, YMaxProperty, ShowAxesProperty, ShowDotProperty);
    }

    public IReadOnlyList<ChartSeries>? Series { get => GetValue(SeriesProperty); set => SetValue(SeriesProperty, value); }
    public int Revision { get => GetValue(RevisionProperty); set => SetValue(RevisionProperty, value); }
    public double WindowSeconds { get => GetValue(WindowSecondsProperty); set => SetValue(WindowSecondsProperty, value); }
    public double YMin { get => GetValue(YMinProperty); set => SetValue(YMinProperty, value); }
    public double YMax { get => GetValue(YMaxProperty); set => SetValue(YMaxProperty, value); }
    public bool ShowAxes { get => GetValue(ShowAxesProperty); set => SetValue(ShowAxesProperty, value); }
    public bool ShowDot { get => GetValue(ShowDotProperty); set => SetValue(ShowDotProperty, value); }

    public override void Render(DrawingContext ctx)
    {
        var series = Series;
        var b = Bounds;
        if (b.Width < 20 || b.Height < 20) return;

        DateTimeOffset? end = null;
        if (series is not null)
            foreach (var s in series)
                if (s.History.LastTime is { } t && (end is null || t > end)) end = t;
        var right = end ?? DateTimeOffset.UtcNow;
        var window = TimeSpan.FromSeconds(Math.Max(10, WindowSeconds));
        var left = right - window;

        var yMin = YMin;
        var yMax = YMax;
        if (double.IsNaN(yMax))
        {
            double max = 0;
            if (series is not null)
                foreach (var s in series)
                    if (s.History.Max(left) is { } m && m > max) max = m;
            yMax = NiceCeiling(Math.Max(max * 1.15, yMin + 1));
        }
        if (yMax <= yMin) yMax = yMin + 1;

        var plot = ShowAxes
            ? new Rect(36, 8, b.Width - 36 - 10, b.Height - 8 - 22)
            : new Rect(2, 6, b.Width - 4, b.Height - 8);
        if (plot.Width < 10 || plot.Height < 10) return;

        if (ShowAxes)
            DrawAxes(ctx, plot, yMin, yMax, left, right);

        if (series is null) return;
        foreach (var s in series)
            DrawSeries(ctx, plot, s, left, window, yMin, yMax);
    }

    private void DrawAxes(DrawingContext ctx, Rect plot, double yMin, double yMax, DateTimeOffset left, DateTimeOffset right)
    {
        const int rows = 4;
        for (var i = 0; i <= rows; i++)
        {
            var y = plot.Bottom - plot.Height * i / rows;
            ctx.DrawLine(i == 0 ? AxisPen : GridPen, new Point(plot.Left, y), new Point(plot.Right, y));
            var value = yMin + (yMax - yMin) * i / rows;
            var ft = Label(FormatAxis(value));
            ctx.DrawText(ft, new Point(plot.Left - 6 - ft.Width, y - ft.Height / 2));
        }
        ctx.DrawLine(AxisPen, plot.TopLeft, plot.BottomLeft);

        const int cols = 5;
        var span = right - left;
        var fmt = span.TotalMinutes >= 5 ? "HH:mm" : "HH:mm:ss";
        for (var i = 0; i <= cols; i++)
        {
            var t = left + span * i / cols;
            var ft = Label(t.ToLocalTime().ToString(fmt, CultureInfo.InvariantCulture));
            var x = plot.Left + plot.Width * i / cols - ft.Width / 2;
            x = Math.Clamp(x, plot.Left - 4, plot.Right - ft.Width + 4);
            ctx.DrawText(ft, new Point(x, plot.Bottom + 5));
        }
    }

    private void DrawSeries(DrawingContext ctx, Rect plot, ChartSeries s, DateTimeOffset left, TimeSpan window, double yMin, double yMax)
    {
        var h = s.History;
        var first = h.FirstIndexAtOrAfter(left);
        if (first >= h.Count) return;

        // Прореживание: не больше одной точки на 2 пикселя, значения в корзине усредняются.
        var buckets = Math.Max(2, (int)(plot.Width / 2));
        var bucketSpan = window.TotalSeconds / buckets;
        var segments = new List<List<Point>>();
        List<Point>? current = null;
        int bucket = -1;
        double sum = 0;
        int n = 0;
        double bucketX = 0;

        void Flush()
        {
            if (n == 0) return;
            var v = sum / n;
            var y = plot.Bottom - (Math.Clamp(v, yMin, yMax) - yMin) / (yMax - yMin) * plot.Height;
            current ??= [];
            current.Add(new Point(bucketX, y));
            sum = 0;
            n = 0;
        }

        for (var i = first; i < h.Count; i++)
        {
            var (t, v) = h[i];
            var sec = (t - left).TotalSeconds;
            var bi = (int)Math.Min(buckets - 1, sec / bucketSpan);
            if (bi != bucket)
            {
                Flush();
                bucket = bi;
            }
            if (float.IsNaN(v))
            {
                if (current is { Count: > 0 }) segments.Add(current);
                current = null;
                continue;
            }
            bucketX = plot.Left + sec / window.TotalSeconds * plot.Width;
            sum += v;
            n++;
        }
        Flush();
        if (current is { Count: > 0 }) segments.Add(current);
        if (segments.Count == 0) return;

        var linePen = new Pen(new SolidColorBrush(s.Color), 2, lineJoin: PenLineJoin.Round, lineCap: PenLineCap.Round);
        foreach (var pts in segments)
        {
            if (s.Fill && pts.Count > 1)
            {
                var area = new StreamGeometry();
                using (var g = area.Open())
                {
                    g.BeginFigure(new Point(pts[0].X, plot.Bottom), true);
                    foreach (var p in pts) g.LineTo(p);
                    g.LineTo(new Point(pts[^1].X, plot.Bottom));
                    g.EndFigure(true);
                }
                var fill = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                    GradientStops = { new GradientStop(Color.FromArgb(110, s.Color.R, s.Color.G, s.Color.B), 0), new GradientStop(Color.FromArgb(0, s.Color.R, s.Color.G, s.Color.B), 1) },
                };
                ctx.DrawGeometry(fill, null, area);
            }

            var line = new StreamGeometry();
            using (var g = line.Open())
            {
                g.BeginFigure(pts[0], false);
                for (var i = 1; i < pts.Count; i++) g.LineTo(pts[i]);
                g.EndFigure(false);
            }
            ctx.DrawGeometry(null, linePen, line);
        }

        if (ShowDot)
        {
            var lastPts = segments[^1];
            var p = lastPts[^1];
            ctx.DrawEllipse(new SolidColorBrush(s.Color, 0.25), null, p, 8, 8);
            ctx.DrawEllipse(new SolidColorBrush(Color.FromRgb(255, 236, 220)), new Pen(new SolidColorBrush(s.Color), 2), p, 3.5, 3.5);
        }
    }

    private static FormattedText Label(string text) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, LabelFace, 11, Palette.TextDimBrush);

    private static string FormatAxis(double v) =>
        v >= 10000 ? $"{v / 1000:0}k" : v >= 1000 ? $"{v / 1000:0.#}k" : v.ToString(v % 1 != 0 ? "0.#" : "0", CultureInfo.InvariantCulture);

    internal static double NiceCeiling(double v)
    {
        if (v <= 0) return 1;
        var exp = Math.Pow(10, Math.Floor(Math.Log10(v)));
        foreach (var m in new[] { 1, 2, 2.5, 4, 5, 8, 10 })
            if (m * exp >= v) return m * exp;
        return 10 * exp;
    }
}
