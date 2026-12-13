using Avalonia.Media;

namespace FiftyCal.Dashboard;

/// <summary>Цвета из UI-кита Bullet Monitor (тёмная тема) + цвета статусов.</summary>
public static class Palette
{
    public static readonly Color Bg = Color.Parse("#0E0F12");
    public static readonly Color Card = Color.Parse("#16181D");
    public static readonly Color Line = Color.Parse("#2A2F36");
    public static readonly Color Muted = Color.Parse("#4A525B");
    public static readonly Color Accent = Color.Parse("#FF6A1A");
    public static readonly Color Copper = Color.Parse("#C8742E");
    public static readonly Color Amber = Color.Parse("#FFA94D");
    public static readonly Color Track = Color.Parse("#23272E");
    public static readonly Color Text = Color.Parse("#F2F3F5");
    public static readonly Color TextDim = Color.Parse("#9AA3AD");
    public static readonly Color Steel = Color.Parse("#C9D1DA");

    public static readonly Color Ok = Color.Parse("#34D17A");
    public static readonly Color Warn = Color.Parse("#FFB020");
    public static readonly Color Crit = Color.Parse("#FF3B3B");
    public static readonly Color Offline = Color.Parse("#6B7280");

    public static readonly IBrush TextBrush = new SolidColorBrush(Text);
    public static readonly IBrush TextDimBrush = new SolidColorBrush(TextDim);
    public static readonly IBrush LineBrush = new SolidColorBrush(Line);

    public static Color For(Level level) => level switch
    {
        Level.Ok => Ok,
        Level.Warning => Warn,
        Level.Critical => Crit,
        _ => Offline,
    };
}

/// <summary>Состояние показателя, как индикаторы статуса в ките.</summary>
public enum Level
{
    Offline,
    Ok,
    Warning,
    Critical,
}
