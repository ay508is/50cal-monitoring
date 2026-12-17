using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FiftyCal.Games.Settings;

/// <summary>One saved copy of a game's config before 50cal (or the user through 50cal) changed it.</summary>
public sealed record ConfigBackup
{
    /// <summary>Folder name: yyyyMMdd-HHmmss-fff (UTC).</summary>
    public string Id { get; init; } = "";
    public string Game { get; init; } = "";
    public string? Exe { get; init; }
    public DateTimeOffset Time { get; init; }
    /// <summary>Full path of the original file.</summary>
    public string File { get; init; } = "";
    /// <summary>SHA-256 of the copy (to check it was not damaged).</summary>
    public string Sha256 { get; init; } = "";
    /// <summary>What was changed right after the copy: "Shadows: 3 → 1".</summary>
    public List<string> Changes { get; init; } = [];
    /// <summary>When it was put back, if it was.</summary>
    public DateTimeOffset? RestoredAt { get; init; }
}

/// <summary>
/// Backups of game config files in %LocalAppData%\FiftyCal\tuning\configs\&lt;game&gt;\&lt;id&gt;\ (copy + backup.json).
/// Every write to a game config goes through here first, so any change can be undone. Keeps the newest <see cref="Keep"/> per game.
/// </summary>
public sealed class ConfigBackups(string root)
{
    public const int Keep = 20;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public string Root { get; } = root;

    public static ConfigBackups Default() =>
        new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FiftyCal", "tuning", "configs"));

    public ConfigBackup Create(string game, string? exe, string file, IReadOnlyList<string> changes, DateTimeOffset now)
    {
        var dir = Path.Combine(Root, Safe(game));
        var id = now.UtcDateTime.ToString("yyyyMMdd-HHmmss-fff");
        var target = Path.Combine(dir, id);
        for (var n = 2; Directory.Exists(target); n++) target = Path.Combine(dir, $"{id}-{n}");
        Directory.CreateDirectory(target);
        var copy = Path.Combine(target, Path.GetFileName(file));
        System.IO.File.Copy(file, copy);
        var b = new ConfigBackup
        {
            Id = Path.GetFileName(target), Game = game, Exe = exe, Time = now, File = file, Sha256 = Hash(copy), Changes = changes.ToList(),
        };
        System.IO.File.WriteAllText(Path.Combine(target, "backup.json"), JsonSerializer.Serialize(b, Json));
        Prune(dir);
        return b;
    }

    /// <summary>Backups of a game, newest first.</summary>
    public List<ConfigBackup> List(string game)
    {
        var dir = Path.Combine(Root, Safe(game));
        var list = new List<ConfigBackup>();
        if (!Directory.Exists(dir)) return list;
        foreach (var d in Directory.EnumerateDirectories(dir))
        {
            try
            {
                if (JsonSerializer.Deserialize<ConfigBackup>(System.IO.File.ReadAllText(Path.Combine(d, "backup.json")), Json) is { } b)
                    list.Add(b with { Id = Path.GetFileName(d) });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        }
        return list.OrderByDescending(b => b.Time).ToList();
    }

    /// <summary>Path of the saved copy; throws <see cref="InvalidDataException"/> when the copy is missing or damaged.</summary>
    public string CopyOf(ConfigBackup b)
    {
        var copy = Path.Combine(Root, Safe(b.Game), b.Id, Path.GetFileName(b.File));
        if (!System.IO.File.Exists(copy)) throw new InvalidDataException("The backup copy is missing: " + copy);
        if (b.Sha256.Length > 0 && !string.Equals(Hash(copy), b.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The backup copy was changed or damaged: " + copy);
        return copy;
    }

    public void MarkRestored(ConfigBackup b, DateTimeOffset now)
    {
        var path = Path.Combine(Root, Safe(b.Game), b.Id, "backup.json");
        System.IO.File.WriteAllText(path, JsonSerializer.Serialize(b with { RestoredAt = now }, Json));
    }

    private static void Prune(string dir)
    {
        var old = Directory.EnumerateDirectories(dir).OrderByDescending(d => Path.GetFileName(d), StringComparer.Ordinal).Skip(Keep).ToList();
        foreach (var d in old)
        {
            try { Directory.Delete(d, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    internal static string Hash(string file)
    {
        using var s = System.IO.File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(s));
    }

    internal static string Safe(string name)
    {
        var bad = Path.GetInvalidFileNameChars().Concat([':', '\\', '/', '*', '?', '"', '<', '>', '|']).ToHashSet();
        var s = new string(name.Select(c => bad.Contains(c) ? '_' : c).ToArray()).Trim(' ', '.');
        return s.Length == 0 ? "game" : s;
    }
}
