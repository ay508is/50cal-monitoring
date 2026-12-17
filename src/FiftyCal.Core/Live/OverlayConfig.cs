using System.Text.Json;
using System.Text.Json.Serialization;

namespace FiftyCal.Core.Live;

/// <summary>Как раскладывать метрики: блоком (строка на устройство) или одной строкой вдоль края экрана.</summary>
public enum OverlayLayoutMode { Block, Line }

/// <summary>Куда прижать оверлей: углы, середины краёв.</summary>
public enum OverlayPosition { TopLeft, Top, TopRight, Left, Right, BottomLeft, Bottom, BottomRight }

/// <summary>Одна метрика оверлея из каталога: id для настроек, группа (подпись слева) и имя для меню.</summary>
public sealed record OverlayMetric(string Id, string Group, string Title);

/// <summary>Набор цветов оверлея (#RRGGBB).</summary>
public sealed record OverlayColors(string Label, string Value, string Dim, string Good, string Warn, string Critical, string Background);

/// <summary>
/// Настройки оверлея: %LocalAppData%\FiftyCal\overlay.json. Общие для оверлея и Bullet Monitor:
/// окно настроек пишет файл, оверлей следит за ним и применяет изменения сразу, без перезапуска.
/// Лежит в Core, чтобы оба приложения читали и писали один и тот же формат.
/// </summary>
public sealed class OverlayConfig
{
    /// <summary>Все метрики в порядке по умолчанию.</summary>
    public static readonly IReadOnlyList<OverlayMetric> Catalog =
    [
        new("fps", "FPS", "FPS"),
        new("frametime", "FPS", "Время кадра, мс"),
        new("low1", "FPS", "1% low"),
        new("low01", "FPS", "0.1% low"),
        new("stutters", "FPS", "Фризы за секунду"),
        new("cpu.load", "CPU", "Загрузка CPU"),
        new("cpu.temp", "CPU", "Температура CPU"),
        new("cpu.power", "CPU", "Мощность CPU"),
        new("cpu.clock", "CPU", "Частота CPU"),
        new("gpu.load", "GPU", "Загрузка GPU"),
        new("gpu.temp", "GPU", "Температура GPU"),
        new("gpu.hotspot", "GPU", "Hot spot GPU"),
        new("gpu.power", "GPU", "Мощность GPU"),
        new("gpu.clock", "GPU", "Частота GPU"),
        new("vram", "VRAM", "Видеопамять"),
        new("ram", "RAM", "Оперативная память"),
        new("battery", "BAT", "Заряд батареи"),
        new("battery.power", "BAT", "Разряд батареи, Вт"),
        new("time", "TIME", "Часы"),
    ];

    public static readonly IReadOnlyList<string> DefaultMetrics =
    [
        "fps", "frametime", "low1", "stutters",
        "cpu.load", "cpu.temp", "cpu.power", "cpu.clock",
        "gpu.load", "gpu.temp", "gpu.power", "gpu.clock",
        "vram", "ram", "battery", "battery.power",
    ];

    /// <summary>Готовые темы. "Custom" = цвета из <see cref="CustomColors"/>.</summary>
    public static readonly IReadOnlyDictionary<string, OverlayColors> Themes = new Dictionary<string, OverlayColors>
    {
        // Цвета UI-кита Bullet Monitor: оранжевый акцент, тёмный графит.
        ["Bullet"] = new("#FF6A1A", "#F2F3F5", "#9AA3AD", "#34D17A", "#FFB020", "#FF3B3B", "#0E0F12"),
        ["Classic"] = new("#78B9FF", "#F0F0F0", "#AFAFAF", "#7DE17D", "#FFC83C", "#FF5A5A", "#0C0E12"),
        ["Mono"] = new("#C9D1DA", "#FFFFFF", "#9AA3AD", "#FFFFFF", "#FFB020", "#FF3B3B", "#000000"),
        ["Neon"] = new("#00E5FF", "#FFFFFF", "#8AB4C0", "#39FF88", "#FFE600", "#FF2E63", "#05060A"),
    };

    public const string CustomTheme = "Custom";

    /// <summary>Горячая клавиша показать/скрыть, например "Ctrl+Shift+O", "Alt+F10".</summary>
    public string Hotkey { get; set; } = "Ctrl+Shift+O";

    /// <summary>Горячая клавиша A/B-замера (60 с кадров игры с её настройками); пусто = выключена.</summary>
    public string BenchmarkHotkey { get; set; } = "Ctrl+Shift+B";

    public OverlayLayoutMode Layout { get; set; } = OverlayLayoutMode.Block;
    public OverlayPosition Position { get; set; } = OverlayPosition.TopLeft;

    /// <summary>Только для строки: подложка во всю ширину края экрана, как панель.</summary>
    public bool StretchLine { get; set; }

    /// <summary>Какие метрики показывать и в каком порядке (id из <see cref="Catalog"/>).</summary>
    public List<string> Metrics { get; set; } = [.. DefaultMetrics];

    /// <summary>Показывать подписи групп (FPS, CPU, GPU…).</summary>
    public bool ShowLabels { get; set; } = true;

    /// <summary>Отступ от края экрана, пикселей при 100% масштабе.</summary>
    public int Margin { get; set; } = 12;

    /// <summary>Размер шрифта, pt.</summary>
    public float FontSize { get; set; } = 10f;

    /// <summary>Непрозрачность подложки 0..1 (текст всегда непрозрачный).</summary>
    public float BackgroundOpacity { get; set; } = 0.55f;

    /// <summary>Тема: Bullet, Classic, Mono, Neon или Custom.</summary>
    public string Theme { get; set; } = "Bullet";

    /// <summary>Свои цвета для темы Custom.</summary>
    public OverlayColors CustomColors { get; set; } = Themes["Bullet"];

    public bool StartVisible { get; set; } = true;

    /// <summary>Показывать только когда идёт игра (есть FPS).</summary>
    public bool OnlyWhenGameRunning { get; set; }

    /// <summary>Переезжать на монитор, где сейчас активное окно (игра).</summary>
    public bool FollowForegroundMonitor { get; set; } = true;

    [JsonIgnore]
    public OverlayColors Colors =>
        Theme == CustomTheme ? CustomColors : Themes.TryGetValue(Theme, out var c) ? c : Themes["Bullet"];

    /// <summary>Метрики из настроек без мусора и повторов; пустой список = по умолчанию.</summary>
    [JsonIgnore]
    public IReadOnlyList<string> EffectiveMetrics
    {
        get
        {
            var known = Catalog.Select(m => m.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var list = Metrics.Where(known.Contains).Select(m => m.ToLowerInvariant()).Distinct().ToList();
            return list.Count > 0 ? list : DefaultMetrics;
        }
    }

    public static string DefaultFilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FiftyCal", "overlay.json");

    public static OverlayConfig Load(string? path = null)
    {
        path ??= DefaultFilePath;
        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize(File.ReadAllText(path), OverlayConfigJson.Default.OverlayConfig) ?? new();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // Битый или занятый файл не должен мешать: работаем с настройками по умолчанию.
        }
        return new();
    }

    /// <summary>Сохранить; запись через временный файл, чтобы оверлей не прочитал половину.</summary>
    public bool Save(string? path = null)
    {
        path ??= DefaultFilePath;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, OverlayConfigJson.Default.OverlayConfig));
            File.Move(tmp, path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public OverlayConfig Clone() =>
        JsonSerializer.Deserialize(JsonSerializer.Serialize(this, OverlayConfigJson.Default.OverlayConfig), OverlayConfigJson.Default.OverlayConfig)!;

    /// <summary>"#RRGGBB" → (r, g, b); при ошибке null.</summary>
    public static (byte R, byte G, byte B)? ParseColor(string? hex)
    {
        if (hex is null) return null;
        var s = hex.Trim().TrimStart('#');
        if (s.Length != 6 || !uint.TryParse(s, System.Globalization.NumberStyles.HexNumber, null, out var v)) return null;
        return ((byte)(v >> 16), (byte)(v >> 8), (byte)v);
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true,
    ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true)]
[JsonSerializable(typeof(OverlayConfig))]
internal sealed partial class OverlayConfigJson : JsonSerializerContext;
