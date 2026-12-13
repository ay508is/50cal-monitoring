using System.Text.Json;
using System.Text.Json.Serialization;

namespace FiftyCal.Dashboard.Services;

/// <summary>Настройки окна: %LocalAppData%\FiftyCal\dashboard.json. Пороги подобраны под игровой ноутбук.</summary>
public sealed class DashboardSettings
{
    public static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FiftyCal", "dashboard.json");

    /// <summary>Окно графиков, минуты: 1, 5, 15 или 60.</summary>
    public int ChartMinutes { get; set; } = 5;
    public bool AlwaysOnTop { get; set; }

    // Ryzen 9 8940HX: Tjmax 100 °C, под нагрузкой в ноутбуке 90+ это норма.
    public double CpuTempWarn { get; set; } = 90;
    public double CpuTempCrit { get; set; } = 98;
    // RTX 5070 Laptop: троттлинг около 87 °C.
    public double GpuTempWarn { get; set; } = 82;
    public double GpuTempCrit { get; set; } = 88;
    public double GpuHotSpotWarn { get; set; } = 95;
    public double GpuHotSpotCrit { get; set; } = 105;
    public double RamWarn { get; set; } = 85;
    public double RamCrit { get; set; } = 95;
    public double VramWarn { get; set; } = 90;
    public double VramCrit { get; set; } = 98;
    public double DiskTempWarn { get; set; } = 65;
    public double DiskTempCrit { get; set; } = 75;
    public double BatteryWarn { get; set; } = 20;
    public double BatteryCrit { get; set; } = 10;

    public static DashboardSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize(File.ReadAllText(FilePath), SettingsJson.Default.DashboardSettings) ?? new();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
        }
        return new();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, SettingsJson.Default.DashboardSettings));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    public static Level Above(float? v, double warn, double crit) =>
        v is not { } x ? Level.Offline : x >= crit ? Level.Critical : x >= warn ? Level.Warning : Level.Ok;

    public static Level Below(float? v, double warn, double crit) =>
        v is not { } x ? Level.Offline : x <= crit ? Level.Critical : x <= warn ? Level.Warning : Level.Ok;
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(DashboardSettings))]
internal sealed partial class SettingsJson : JsonSerializerContext;
