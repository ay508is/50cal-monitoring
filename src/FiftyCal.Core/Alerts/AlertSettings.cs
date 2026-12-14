using System.Text.Json;
using System.Text.Json.Serialization;

namespace FiftyCal.Core.Alerts;

/// <summary>
/// Пороги и поведение предупреждений: %LocalAppData%\FiftyCal\alerts.json.
/// Общий файл для Bullet Monitor (настройки, цвета плиток, события) и оверлея (уведомления в трее и строка поверх игры):
/// окно пишет файл, оверлей следит за ним и применяет сразу.
/// Значения по умолчанию подобраны под игровой ноутбук (Ryzen 9 8940HX, Tjmax 100 °C; RTX 5070 Laptop, троттлинг ~87 °C).
/// </summary>
public sealed class AlertSettings
{
    public static string DefaultFilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FiftyCal", "alerts.json");

    /// <summary>Предупреждения вообще (выкл = только цвета в окне).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Всплывающие уведомления Windows из значка в трее.</summary>
    public bool Toasts { get; set; } = true;

    /// <summary>Строка с предупреждением в оверлее поверх игры (в полноэкранной игре уведомления Windows не видно).</summary>
    public bool OverlayBanner { get; set; } = true;

    /// <summary>Сколько секунд показатель должен держаться за порогом, прежде чем предупредить. Короткие пики не считаются.</summary>
    public double HoldSeconds { get; set; } = 15;

    /// <summary>Одно и то же предупреждение того же уровня не повторяется чаще, минут. Рост до «критично» сообщается сразу.</summary>
    public double CooldownMinutes { get; set; } = 10;

    // ---- Температуры, °C ----
    public double CpuTempWarn { get; set; } = 95;
    public double CpuTempCrit { get; set; } = 99;
    public double GpuTempWarn { get; set; } = 85;
    public double GpuTempCrit { get; set; } = 90;
    public double GpuHotSpotWarn { get; set; } = 100;
    public double GpuHotSpotCrit { get; set; } = 108;
    public double DiskTempWarn { get; set; } = 65;
    public double DiskTempCrit { get; set; } = 75;

    // ---- Память, % ----
    public double RamWarn { get; set; } = 90;
    public double RamCrit { get; set; } = 97;
    public double VramWarn { get; set; } = 95;
    public double VramCrit { get; set; } = 99;

    // ---- Батарея (снизу), % ----
    public double BatteryWarn { get; set; } = 15;
    public double BatteryCrit { get; set; } = 7;

    // ---- Диск ----
    /// <summary>Диск заполнен на столько процентов или больше: Windows не хватает места под файл подкачки и обновления.</summary>
    public double DiskFullWarn { get; set; } = 95;
    /// <summary>Остаток ресурса SSD, % (100 = новый), ниже которого предупреждать.</summary>
    public double SsdLifeWarn { get; set; } = 10;

    // ---- Троттлинг ----
    public bool Throttling { get; set; } = true;
    /// <summary>Насколько частота должна упасть от недавнего пика под нагрузкой, %.</summary>
    public double ThrottleDropPercent { get; set; } = 20;

    // ---- Системные события ----
    /// <summary>WHEA (исправленные и фатальные аппаратные ошибки CPU/RAM/PCIe).</summary>
    public bool Whea { get; set; } = true;
    /// <summary>Сброс драйвера видеокарты (TDR) и ошибки драйвера GPU.</summary>
    public bool GpuDriver { get; set; } = true;
    /// <summary>Ошибки диска и контроллера.</summary>
    public bool StorageErrors { get; set; } = true;
    /// <summary>Windows сообщила о нехватке памяти.</summary>
    public bool LowMemory { get; set; } = true;

    [JsonIgnore]
    public TimeSpan Hold => TimeSpan.FromSeconds(Math.Clamp(HoldSeconds, 0, 600));

    [JsonIgnore]
    public TimeSpan Cooldown => TimeSpan.FromMinutes(Math.Clamp(CooldownMinutes, 0, 24 * 60));

    public static AlertSettings Load(string? path = null)
    {
        path ??= DefaultFilePath;
        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize(File.ReadAllText(path), AlertSettingsJson.Default.AlertSettings) ?? new();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // Битый или занятый файл не должен выключать предупреждения: работаем по умолчанию.
        }
        return new();
    }

    /// <summary>Сохранить через временный файл, чтобы оверлей не прочитал половину.</summary>
    public bool Save(string? path = null)
    {
        path ??= DefaultFilePath;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, AlertSettingsJson.Default.AlertSettings));
            File.Move(tmp, path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public AlertSettings Clone() =>
        JsonSerializer.Deserialize(JsonSerializer.Serialize(this, AlertSettingsJson.Default.AlertSettings), AlertSettingsJson.Default.AlertSettings)!;
}

[JsonSourceGenerationOptions(WriteIndented = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true)]
[JsonSerializable(typeof(AlertSettings))]
internal sealed partial class AlertSettingsJson : JsonSerializerContext;
