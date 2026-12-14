using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace FiftyCal.Dashboard.Controls;

/// <summary>
/// Логотип Bullet Monitor: пуля, летящая вправо-вверх, с линиями скорости.
/// <see cref="Colored"/> = false: плоский белый знак (заголовок окна), true: медная пуля с огненным следом (иконка).
/// </summary>
public sealed class BulletLogo : Control
{
    public static readonly StyledProperty<bool> ColoredProperty = AvaloniaProperty.Register<BulletLogo, bool>(nameof(Colored));

    // Сетка 100×60, пуля горизонтально; при отрисовке поворачиваем на -22°.
    private static readonly Geometry Tip = Geometry.Parse("M57,22 L66,22 C80,22 90,26.5 96,30 C90,33.5 80,38 66,38 L57,38 Z");
    private static readonly Geometry Case = Geometry.Parse("M31,22.5 L55,22.5 L55,37.5 L31,37.5 Z M27,21 L30,21 L30,39 L27,39 Z");
    private static readonly Geometry Swoosh = Geometry.Parse(
        "M25,25 C15,22.5 7,23 0,27 C8,25.5 16,26 25,28.5 Z " +
        "M25,32 C14,31 6,33.5 -1,39 C7,35.5 15,34.8 25,35 Z " +
        "M30,40 C17,43.5 8,50 5,60 C13,51 25,46.5 46,44 C40,42.5 35,41 30,40 Z");

    static BulletLogo()
    {
        AffectsRender<BulletLogo>(ColoredProperty);
    }

    public bool Colored { get => GetValue(ColoredProperty); set => SetValue(ColoredProperty, value); }

    public override void Render(DrawingContext ctx)
    {
        var b = Bounds;
        var scale = Math.Min(b.Width / 100, b.Height / 64);
        var ox = (b.Width - 100 * scale) / 2;
        var oy = (b.Height - 64 * scale) / 2;
        var m = Matrix.CreateTranslation(-50, -34) * Matrix.CreateRotation(-22 * Math.PI / 180) * Matrix.CreateScale(scale * 0.98, scale * 0.98)
                * Matrix.CreateTranslation(ox + 50 * scale, oy + 32 * scale);

        using (ctx.PushTransform(m))
        {
            if (!Colored)
            {
                var white = new SolidColorBrush(Color.Parse("#F4F5F7"));
                ctx.DrawGeometry(white, null, Swoosh);
                ctx.DrawGeometry(white, null, Case);
                ctx.DrawGeometry(white, null, Tip);
                return;
            }

            var fire = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.Parse("#00FF3B00"), 0),
                    new GradientStop(Color.Parse("#E0FF5A0A"), 0.45),
                    new GradientStop(Color.Parse("#FFFFB347"), 1),
                },
            };
            var copper = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.Parse("#FFE2B0"), 0),
                    new GradientStop(Color.Parse("#E08A3C"), 0.45),
                    new GradientStop(Color.Parse("#8A4316"), 1),
                },
            };
            var brass = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.Parse("#F1F3F5"), 0),
                    new GradientStop(Color.Parse("#9AA1A9"), 0.5),
                    new GradientStop(Color.Parse("#4A525B"), 1),
                },
            };
            ctx.DrawGeometry(fire, null, Swoosh);
            ctx.DrawGeometry(brass, null, Case);
            ctx.DrawGeometry(copper, null, Tip);
        }
    }
}
