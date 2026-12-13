using System.Drawing.Drawing2D;
using System.Drawing.Text;
using FiftyCal.Core.Live;

namespace FiftyCal.Overlay;

/// <summary>Рисует строки оверлея в 32-битную картинку с альфа-каналом. Одна отрисовка на тик (раз в секунду).</summary>
internal sealed class OverlayRenderer : IDisposable
{
    private static readonly Color LabelColor = Color.FromArgb(120, 185, 255);
    private Font? _font;
    private Font? _labelFont;
    private float _fontPx;

    private static Color ColorOf(OverlaySeverity s) => s switch
    {
        OverlaySeverity.Dim => Color.FromArgb(175, 175, 175),
        OverlaySeverity.Good => Color.FromArgb(125, 225, 125),
        OverlaySeverity.Warn => Color.FromArgb(255, 200, 60),
        OverlaySeverity.Critical => Color.FromArgb(255, 90, 90),
        _ => Color.FromArgb(240, 240, 240),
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
    public Bitmap Render(IReadOnlyList<OverlayRow> rows, OverlaySettings settings, float scale)
    {
        EnsureFonts(settings.FontSize * 96f / 72f * scale);
        var font = _font!;
        var labelFont = _labelFont!;

        var pad = (int)MathF.Round(8 * scale);
        var gap = MathF.Round(10 * scale);
        var lineH = MathF.Ceiling(font.GetHeight() * 1.05f);

        using var probe = new Bitmap(1, 1);
        using var pg = Graphics.FromImage(probe);
        pg.TextRenderingHint = TextRenderingHint.AntiAlias;
        var fmt = StringFormat.GenericTypographic;
        fmt.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;

        float labelW = 0;
        foreach (var r in rows)
            labelW = Math.Max(labelW, pg.MeasureString(r.Label, labelFont, PointF.Empty, fmt).Width);

        // Цифры у Segoe UI одинаковой ширины, поэтому значения не «прыгают» при смене чисел.
        var widths = new float[rows.Count][];
        float contentW = 0;
        for (var i = 0; i < rows.Count; i++)
        {
            widths[i] = rows[i].Cells.Select(c => pg.MeasureString(c.Text, font, PointF.Empty, fmt).Width).ToArray();
            var w = labelW + gap + widths[i].Sum() + gap * Math.Max(0, widths[i].Length - 1);
            contentW = Math.Max(contentW, w);
        }

        var width = (int)MathF.Ceiling(contentW) + pad * 2;
        var height = (int)MathF.Ceiling(lineH * rows.Count) + pad * 2;
        var bmp = new Bitmap(Math.Max(width, 1), Math.Max(height, 1), System.Drawing.Imaging.PixelFormat.Format32bppArgb);

        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.Transparent);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        // ClearType на прозрачном фоне даёт цветную кайму, поэтому обычное сглаживание.
        g.TextRenderingHint = TextRenderingHint.AntiAlias;

        var alpha = (int)(Math.Clamp(settings.BackgroundOpacity, 0f, 1f) * 255);
        if (alpha > 0)
        {
            using var bg = new SolidBrush(Color.FromArgb(alpha, 12, 14, 18));
            using var path = RoundedRect(new RectangleF(0, 0, bmp.Width - 1, bmp.Height - 1), 6 * scale);
            g.FillPath(bg, path);
        }

        using var shadow = new SolidBrush(Color.FromArgb(200, 0, 0, 0));
        var y = (float)pad;
        var labelDy = (font.GetHeight() - labelFont.GetHeight()) / 2;
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            DrawText(g, row.Label, labelFont, LabelColor, shadow, pad, y + labelDy, fmt, scale);
            var x = pad + labelW + gap;
            for (var c = 0; c < row.Cells.Count; c++)
            {
                var cell = row.Cells[c];
                DrawText(g, cell.Text, font, ColorOf(cell.Severity), shadow, x, y, fmt, scale);
                x += widths[i][c] + gap;
            }
            y += lineH;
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
        var d = radius * 2;
        var p = new GraphicsPath();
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
