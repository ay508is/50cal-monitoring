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

    /// <summary>Like <see cref="Write"/>, but returns the error instead of throwing (no access, disk full...).</summary>
    public static Exception? TryWrite(string path, SessionState state)
    {
        try { Write(path, state); return null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            try { File.Delete(path + ".tmp"); } catch (Exception) { /* best effort */ }
            return e;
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

/// <summary>
/// Ids of previous sessions that were already reported. Needed when the folder of the crashed session is read-only
/// for us (its marker cannot be reset), so the same crash is not reported again on every start.
/// </summary>
public static class HandledSessions
{
    private const string FileName = "handled-sessions.txt";

    public static bool Contains(IEnumerable<string> directories, string sessionId) =>
        directories.Any(d =>
        {
            try
            {
                var path = Path.Combine(d, FileName);
                return File.Exists(path) && File.ReadLines(path).Any(l => l.Trim() == sessionId);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        });

    public static void Add(string directory, string sessionId)
    {
        try
        {
            var path = Path.Combine(directory, FileName);
            // Keep the file small: only the last 50 ids matter.
            var lines = File.Exists(path) ? File.ReadAllLines(path).TakeLast(49).ToList() : new List<string>();
            lines.Add(sessionId);
            File.WriteAllLines(path, lines);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
