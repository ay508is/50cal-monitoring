using System.Text.Json;
using System.Text.Json.Serialization;

namespace FiftyCal.BlackBox.Buffer;

/// <summary>
/// Small file that says whether the previous monitoring session ended cleanly.
/// "running" left on disk at startup means the previous session was cut off (crash, BSOD, power loss).
/// </summary>
public sealed record SessionState(
    [property: JsonPropertyName("sessionId")] string SessionId,
    [property: JsonPropertyName("startedAt")] DateTimeOffset StartedAt,
    [property: JsonPropertyName("bootTime")] DateTimeOffset BootTime,
    [property: JsonPropertyName("state")] string State,
    [property: JsonPropertyName("endedAt")] DateTimeOffset? EndedAt = null,
    [property: JsonPropertyName("machine")] string? Machine = null)
{
    public const string Running = "running";
    public const string Clean = "clean";
}

public static class SessionMarker
{
    public static SessionState? Read(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            return JsonSerializer.Deserialize<SessionState>(File.ReadAllText(path));
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Writes atomically (temp file + move) and flushes to disk.</summary>
    public static void Write(string path, SessionState state)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(fs, state, new JsonSerializerOptions { WriteIndented = true });
            fs.Flush(flushToDisk: true);
        }
        File.Move(tmp, path, overwrite: true);
    }
}
