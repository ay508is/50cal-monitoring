using System.Text.Json;
using System.Text.Json.Serialization;

namespace FiftyCal.Dashboard.Services;

/// <summary>Настройки окна: %LocalAppData%\FiftyCal\dashboard.json.</summary>
public sealed class DashboardSettings
{
    public static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FiftyCal", "dashboard.json");

    /// <summary>Окно графиков, минуты: 1, 5, 15 или 60.</summary>
    public int ChartMinutes { get; set; } = 5;
    public bool AlwaysOnTop { get; set; }

    // Пороги переехали в alerts.json (FiftyCal.Core.Alerts.AlertSettings): их читает и оверлей для уведомлений.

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
