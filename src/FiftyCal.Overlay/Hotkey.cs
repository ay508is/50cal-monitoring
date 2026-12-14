namespace FiftyCal.Overlay;

internal static class Hotkey
{
    /// <summary>Разбор "Ctrl+Shift+O" в модификаторы RegisterHotKey и виртуальный код клавиши.</summary>
    public static bool TryParse(string text, out uint modifiers, out Keys key)
    {
        modifiers = 0;
        key = Keys.None;
        foreach (var raw in text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "ctrl" or "control": modifiers |= Native.MOD_CONTROL; break;
                case "shift": modifiers |= Native.MOD_SHIFT; break;
                case "alt": modifiers |= Native.MOD_ALT; break;
                case "win": modifiers |= Native.MOD_WIN; break;
                default:
                    if (key != Keys.None) return false;
                    var name = raw.Length == 1 && char.IsDigit(raw[0]) ? "D" + raw : raw;
                    if (!Enum.TryParse(name, ignoreCase: true, out key)) return false;
                    break;
            }
        }
        return key != Keys.None;
    }
}
