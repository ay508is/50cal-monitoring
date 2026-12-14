using System.Text.Json;

namespace FiftyCal.Core.Update;

public enum UpdateState
{
    /// <summary>Ещё не проверяли.</summary>
    Idle,
    Checking,
    UpToDate,
    Downloading,
    /// <summary>Установщик скачан и проверен, ждёт установки (сам, когда нет игры, или по кнопке).</summary>
    Ready,
    Installing,
    /// <summary>Только что обновились: служба запущена уже новой версией.</summary>
    Installed,
    Failed,
    /// <summary>Автообновление выключено в настройках службы.</summary>
    Disabled,
}

/// <summary>
/// Состояние обновления. Служба пишет его в %ProgramData%\FiftyCal\updates\status.json (пользователям только чтение),
/// Bullet Monitor читает и показывает.
/// </summary>
public sealed record UpdateStatus
{
    public UpdateState State { get; init; }
    public string CurrentVersion { get; init; } = "";
    public string? AvailableVersion { get; init; }
    public string? ReleaseUrl { get; init; }
    public string? Notes { get; init; }
    /// <summary>Для ошибок и подсказок, по-русски.</summary>
    public string? Message { get; init; }
    /// <summary>0..1 при скачивании.</summary>
    public double? Progress { get; init; }
    public DateTimeOffset? LastCheckUtc { get; init; }
    public DateTimeOffset UpdatedUtc { get; init; }
    public bool AutoInstall { get; init; }
    /// <summary>Версия, которую ставили последней (для проверки после перезапуска службы).</summary>
    public string? InstallingVersion { get; init; }
    /// <summary>Версия, установка которой не удалась: автоматически её больше не ставим, только по кнопке.</summary>
    public string? FailedVersion { get; init; }

    public static UpdateStatus? TryRead(string path)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                if (!System.IO.File.Exists(path)) return null;
                return JsonSerializer.Deserialize(System.IO.File.ReadAllBytes(path), UpdateJsonContext.Default.UpdateStatus);
            }
            catch (JsonException)
            {
                return null;
            }
            catch (IOException)
            {
                Thread.Sleep(50);
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }
        }
        return null;
    }

    /// <summary>Атомарная запись: временный файл и замена, чтобы окно не прочитало половину.</summary>
    public void Write(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        System.IO.File.WriteAllBytes(tmp, JsonSerializer.SerializeToUtf8Bytes(this, UpdateJsonContext.Default.UpdateStatus));
        System.IO.File.Move(tmp, path, overwrite: true);
    }
}

/// <summary>Настройка пользователя, которую служба хранит в updates\preferences.json (меняется командой из Bullet Monitor).</summary>
public sealed record UpdatePreferences
{
    public bool? AutoInstall { get; init; }

    public static UpdatePreferences Read(string path)
    {
        try
        {
            if (System.IO.File.Exists(path))
                return JsonSerializer.Deserialize(System.IO.File.ReadAllBytes(path), UpdateJsonContext.Default.UpdatePreferences) ?? new();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
        }
        return new();
    }

    public void Write(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(this, UpdateJsonContext.Default.UpdatePreferences));
    }
}

/// <summary>Окно пользователя (оверлей, Bullet Monitor), которое установщик закрыл и которое нужно открыть снова после обновления.</summary>
public sealed record RelaunchEntry
{
    /// <summary>Путь относительно папки программы, например Overlay\FiftyCal.Overlay.exe.</summary>
    public string App { get; init; } = "";
    public int SessionId { get; init; }

    public static List<RelaunchEntry> Read(string path)
    {
        try
        {
            if (System.IO.File.Exists(path))
                return JsonSerializer.Deserialize(System.IO.File.ReadAllBytes(path), UpdateJsonContext.Default.ListRelaunchEntry) ?? [];
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
        }
        return [];
    }

    public static void Write(string path, List<RelaunchEntry> entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(entries, UpdateJsonContext.Default.ListRelaunchEntry));
    }
}
