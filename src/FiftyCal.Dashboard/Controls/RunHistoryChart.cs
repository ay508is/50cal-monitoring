using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace FiftyCal.Dashboard.Controls;

/// <summary>One saved run of a game: average FPS (bar), 1% low (dot), whether something changed before it.</summary>
public sealed record RunPoint(double? AvgFps, double? Low1Fps, bool Changed, bool Selected);

/// <summary>
/// FPS of the last runs of one game, oldest left: bars = average FPS, dots = 1% low, dashed line before a run where
/// settings, the driver, Windows or the game itself changed. The selected run is brighter.
/// </summary>
public sealed class RunHistoryChart : Control
{
    public static readonly StyledProperty<IReadOnlyList<RunPoint>?> RunsProperty =
        AvaloniaProperty.Register<RunHistoryChart, IReadOnlyList<RunPoint>?>(nameof(Runs));
    public static readonly StyledProperty<int> RevisionProperty = AvaloniaProperty.Register<RunHistoryChart, int>(nameof(Revision));

    private static readonly Typeface LabelFace = new(FontFamily.Default);

    static RunHistoryChart()
    {
        AffectsRender<RunHistoryChart>(RunsProperty, RevisionProperty);
    }

    public IReadOnlyList<RunPoint>? Runs { get => GetValue(RunsProperty); set => SetValue(RunsProperty, value); }
    public int Revision { get => GetValue(RevisionProperty); set => SetValue(RevisionProperty, value); }

    public override void Render(DrawingContext ctx)
    {
        var runs = Runs;
        var b = Bounds;
        if (runs is null || runs.Count == 0 || b.Width < 40 || b.Height < 30) return;

        const double left = 34, bottom = 4, top = 6;
        var plotW = b.Width - left;
        var plotH = b.Height - top - bottom;
        var max = runs.Select(r => Math.Max(r.AvgFps ?? 0, r.Low1Fps ?? 0)).DefaultIfEmpty(0).Max();
        max = max <= 0 ? 60 : Math.Ceiling(max * 1.1 / 10) * 10;
        double Y(double v) => top + plotH - v / max * plotH;

        var grid = new Pen(new SolidColorBrush(Palette.Line), 1);
        var labels = new SolidColorBrush(Palette.TextDim);
        for (var i = 0; i <= 2; i++)
        {
            var v = max * i / 2;
            var y = Y(v);
            ctx.DrawLine(grid, new Point(left, y), new Point(b.Width, y));
            var text = new FormattedText(v.ToString("0", CultureInfo.CurrentCulture), CultureInfo.CurrentCulture, FlowDirection.LeftToRight, LabelFace, 10.5, labels);
            ctx.DrawText(text, new Point(0, y - text.Height / 2));
        }

        var slot = plotW / runs.Count;
        var w = Math.Max(3, Math.Min(28, slot * 0.6));
        var marker = new Pen(new SolidColorBrush(Palette.Amber), 1, new DashStyle([3, 3], 0));
        var lowBrush = new SolidColorBrush(Palette.Steel);
        for (var i = 0; i < runs.Count; i++)
        {
            var r = runs[i];
            var cx = left + slot * i + slot / 2;
            if (r.Changed && i > 0)
                ctx.DrawLine(marker, new Point(left + slot * i, top), new Point(left + slot * i, top + plotH));
            if (r.AvgFps is { } avg && avg > 0)
            {
                var color = r.Selected ? Palette.Accent : Palette.Copper;
                ctx.FillRectangle(new SolidColorBrush(color, r.Selected ? 1 : 0.55), new Rect(cx - w / 2, Y(avg), w, top + plotH - Y(avg)), 2);
            }
            if (r.Low1Fps is { } low && low > 0)
                ctx.DrawEllipse(lowBrush, null, new Point(cx, Y(low)), 3.2, 3.2);
        }
    }
}
