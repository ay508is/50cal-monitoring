using System.Text.Json;
using System.Text.Json.Serialization;

namespace FiftyCal.Overlay;

public enum OverlayCorner { TopLeft, TopRight, BottomLeft, BottomRight }

/// <summary>Настройки оверлея: %LocalAppData%\FiftyCal\overlay.json. Создаётся со значениями по умолчанию при первом запуске.</summary>
public sealed class OverlaySettings
{
    /// <summary>Горячая клавиша показать/скрыть, например "Ctrl+Shift+O", "Alt+F10".</summary>
    public string Hotkey { get; set; } = "Ctrl+Shift+O";

    public OverlayCorner Corner { get; set; } = OverlayCorner.TopLeft;

    /// <summary>Отступ от края экрана, пикселей при 100% масштабе.</summary>
    public int Margin { get; set; } = 12;

    /// <summary>Размер шрифта, pt.</summary>
    public float FontSize { get; set; } = 10f;

    /// <summary>Непрозрачность подложки 0..1 (текст всегда непрозрачный).</summary>
    public float BackgroundOpacity { get; set; } = 0.55f;

    /// <summary>Показывать оверлей сразу при запуске.</summary>
    public bool StartVisible { get; set; } = true;

    /// <summary>Показывать только когда идёт игра (есть FPS). По умолчанию выключено: FPS может быть недоступен.</summary>
    public bool OnlyWhenGameRunning { get; set; }

    /// <summary>Переезжать на монитор, где сейчас активное окно (игра).</summary>
    public bool FollowForegroundMonitor { get; set; } = true;

    [JsonIgnore]
    public static string FilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FiftyCal", "overlay.json");

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static OverlaySettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<OverlaySettings>(File.ReadAllText(FilePath), Json) ?? new();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // Битый файл не должен мешать запуску: работаем с настройками по умолчанию.
            return new();
        }

        var defaults = new OverlaySettings();
        defaults.Save();
        return defaults;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Не удалось сохранить: не критично.
        }
    }

    /// <summary>Разбор "Ctrl+Shift+O" в модификаторы RegisterHotKey и виртуальный код клавиши.</summary>
    public static bool TryParseHotkey(string text, out uint modifiers, out Keys key)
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
