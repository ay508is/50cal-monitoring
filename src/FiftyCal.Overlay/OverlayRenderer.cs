using System.Drawing.Drawing2D;
using System.Drawing.Text;
using FiftyCal.Core.Live;

namespace FiftyCal.Overlay;

/// <summary>
/// Рисует оверлей в 32-битную картинку с альфа-каналом. Одна отрисовка на тик (раз в секунду).
/// Блок: строка на группу (FPS, CPU, GPU…). Строка: все группы в ряд через тонкий разделитель, как у RTSS.
/// </summary>
internal sealed class OverlayRenderer : IDisposable
{
    private Font? _font;
    private Font? _labelFont;
    private float _fontPx;

    private static Color Parse(string hex, Color fallback) =>
        OverlayConfig.ParseColor(hex) is { } c ? Color.FromArgb(c.R, c.G, c.B) : fallback;

    private static Color ColorOf(OverlaySeverity s, OverlayColors c) => s switch
    {
        OverlaySeverity.Dim => Parse(c.Dim, Color.Silver),
        OverlaySeverity.Good => Parse(c.Good, Color.LightGreen),
        OverlaySeverity.Warn => Parse(c.Warn, Color.Gold),
        OverlaySeverity.Critical => Parse(c.Critical, Color.Red),
        _ => Parse(c.Value, Color.White),
    };

    private void EnsureFonts(float px)
    {
        if (_font is not null && Math.Abs(px - _fontPx) < 0.01f) return;
        _font?.Dispose();
        _labelFont?.Dispose();
        _font = new Font("Segoe UI Semibold", px, FontStyle.Regular, GraphicsUnit.Pixel);
        _labelFont = new Font("Segoe UI", px * 0.9f, FontStyle.Bold, GraphicsUnit.Pixel);
        _fontPx = px;
    }

    /// <param name="scale">DPI-масштаб (1.0 = 96 dpi).</param>
    /// <param name="stretchWidth">Ширина подложки для строки во всю ширину края; 0 = по содержимому.</param>
    public Bitmap Render(IReadOnlyList<OverlayRow> rows, OverlayConfig cfg, float scale, int stretchWidth = 0)
    {
        EnsureFonts(Math.Clamp(cfg.FontSize, 6f, 40f) * 96f / 72f * scale);
        var font = _font!;
        var labelFont = _labelFont!;
        var colors = cfg.Colors;
        var line = cfg.Layout == OverlayLayoutMode.Line;
        var labels = cfg.ShowLabels;

        var pad = MathF.Round((line ? 5 : 8) * scale);
        var gap = MathF.Round((line ? 6 : 10) * scale);
        var groupGap = MathF.Round(14 * scale);
        var lineH = MathF.Ceiling(font.GetHeight() * 1.05f);

        using var probe = new Bitmap(1, 1);
        using var pg = Graphics.FromImage(probe);
        pg.TextRenderingHint = TextRenderingHint.AntiAlias;
        var fmt = StringFormat.GenericTypographic;
        fmt.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;

        float Measure(string t, Font f) => pg.MeasureString(t, f, PointF.Empty, fmt).Width;

        var labelW = new float[rows.Count];
        var cellW = new float[rows.Count][];
        float maxLabel = 0;
        for (var i = 0; i < rows.Count; i++)
        {
            labelW[i] = labels ? Measure(rows[i].Label, labelFont) : 0;
            maxLabel = Math.Max(maxLabel, labelW[i]);
            cellW[i] = rows[i].Cells.Select(c => Measure(c.Text, font)).ToArray();
        }

        float RowWidth(int i, float label) =>
            (labels ? label + gap : 0) + cellW[i].Sum() + gap * Math.Max(0, cellW[i].Length - 1);

        float contentW, contentH;
        if (line)
        {
            contentW = 0;
            for (var i = 0; i < rows.Count; i++) contentW += RowWidth(i, labelW[i]) + (i > 0 ? groupGap : 0);
            contentH = lineH;
        }
        else
        {
            contentW = 0;
            for (var i = 0; i < rows.Count; i++) contentW = Math.Max(contentW, RowWidth(i, maxLabel));
            contentH = lineH * rows.Count;
        }

        var width = Math.Max((int)MathF.Ceiling(contentW + pad * 2), line ? stretchWidth : 0);
        var height = (int)MathF.Ceiling(contentH + pad * 2);
        var bmp = new Bitmap(Math.Max(width, 1), Math.Max(height, 1), System.Drawing.Imaging.PixelFormat.Format32bppArgb);

        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.Transparent);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        // ClearType на прозрачном фоне даёт цветную кайму, поэтому обычное сглаживание.
        g.TextRenderingHint = TextRenderingHint.AntiAlias;

        var alpha = (int)(Math.Clamp(cfg.BackgroundOpacity, 0f, 1f) * 255);
        if (alpha > 0)
        {
            using var bg = new SolidBrush(Color.FromArgb(alpha, Parse(colors.Background, Color.Black)));
            var radius = stretchWidth > 0 && line ? 0 : (line ? 4 : 6) * scale;
            using var path = RoundedRect(new RectangleF(0, 0, bmp.Width - 1, bmp.Height - 1), radius);
            g.FillPath(bg, path);
        }

        using var shadow = new SolidBrush(Color.FromArgb(200, 0, 0, 0));
        var labelColor = Parse(colors.Label, Color.DeepSkyBlue);
        var labelDy = (font.GetHeight() - labelFont.GetHeight()) / 2;
        var x = pad;
        var y = pad;
        using var sep = new Pen(Color.FromArgb(110, Parse(colors.Dim, Color.Gray)), MathF.Max(1, scale));
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (line && i > 0)
            {
                var sx = x + groupGap / 2 - groupGap;
                g.DrawLine(sep, sx, y + lineH * 0.2f, sx, y + lineH * 0.85f);
            }
            if (!line) x = pad;
            if (labels)
            {
                DrawText(g, row.Label, labelFont, labelColor, shadow, x, y + labelDy, fmt, scale);
                x += (line ? labelW[i] : maxLabel) + gap;
            }
            for (var c = 0; c < row.Cells.Count; c++)
            {
                var cell = row.Cells[c];
                DrawText(g, cell.Text, font, ColorOf(cell.Severity, colors), shadow, x, y, fmt, scale);
                x += cellW[i][c] + (c < row.Cells.Count - 1 ? gap : 0);
            }
            if (line) x += groupGap;
            else y += lineH;
        }
        return bmp;
    }

    private static void DrawText(Graphics g, string text, Font font, Color color, Brush shadow, float x, float y, StringFormat fmt, float scale)
    {
        // Лёгкая тень: текст читается и на светлой сцене, когда подложка выключена.
        var d = MathF.Max(1, MathF.Round(scale));
        g.DrawString(text, font, shadow, x + d, y + d, fmt);
        using var brush = new SolidBrush(color);
        g.DrawString(text, font, brush, x, y, fmt);
    }

    private static GraphicsPath RoundedRect(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        if (radius <= 0)
        {
            p.AddRectangle(r);
            return p;
        }
        var d = radius * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public void Dispose()
    {
        _font?.Dispose();
        _labelFont?.Dispose();
    }
}
