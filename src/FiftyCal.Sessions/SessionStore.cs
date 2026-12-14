using System.Text;
using System.Text.Json;

namespace FiftyCal.Sessions;

/// <summary>
/// Files of game session reports:
/// {root}\{game}\{id}.json + {id}.md for finished runs, {root}\_active\{id}.json for the run in progress (checkpoint).
/// A checkpoint that is still there after a restart means Windows went down during the game.
/// </summary>
public sealed class SessionStore(string root)
{
    public const string ActiveFolder = "_active";

    public string Root { get; } = root;

    public string GameFolder(string game) => Path.Combine(Root, SafeName(game));

    public static string SafeName(string game)
    {
        var name = game.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? game[..^4] : game;
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(name.Length);
        foreach (var c in name) sb.Append(invalid.Contains(c) || c is '\\' or '/' or ':' ? '_' : c);
        var s = sb.ToString().Trim().Trim('.');
        return s.Length == 0 ? "game" : s.Length > 60 ? s[..60] : s;
    }

    /// <summary>Writes {id}.json and {id}.md into the game's folder. Returns the .md path.</summary>
    public string Save(GameSession s)
    {
        var dir = GameFolder(s.Game);
        Directory.CreateDirectory(dir);
        var json = Path.Combine(dir, s.Id + ".json");
        var md = Path.Combine(dir, s.Id + ".md");
        WriteAtomic(md, SessionMarkdown.Render(s));
        WriteAtomic(json, JsonSerializer.Serialize(s, GameSession.Json));
        return md;
    }

    public void SaveCheckpoint(GameSession s)
    {
        var dir = Path.Combine(Root, ActiveFolder);
        Directory.CreateDirectory(dir);
        WriteAtomic(Path.Combine(dir, s.Id + ".json"), JsonSerializer.Serialize(s, GameSession.Json));
    }

    public void DeleteCheckpoint(string id)
    {
        try { File.Delete(Path.Combine(Root, ActiveFolder, id + ".json")); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Checkpoints left from a previous run of the agent (the agent never got to finish them).</summary>
    public List<GameSession> LoadCheckpoints()
    {
        var dir = Path.Combine(Root, ActiveFolder);
        var list = new List<GameSession>();
        if (!Directory.Exists(dir)) return list;
        foreach (var f in SafeEnumerate(dir, "*.json"))
            if (TryLoad(f) is { } s) list.Add(s);
        return list;
    }

    /// <summary>Finished runs of one game, newest first.</summary>
    public List<GameSession> LoadGame(string game) => LoadFolder(GameFolder(game));

    /// <summary>Deletes the oldest reports of a game beyond <paramref name="keep"/>.</summary>
    public void Prune(string game, int keep)
    {
        var files = SafeEnumerate(GameFolder(game), "*.json").OrderByDescending(Path.GetFileName, StringComparer.Ordinal).Skip(Math.Max(1, keep));
        foreach (var f in files)
        {
            try
            {
                File.Delete(f);
                File.Delete(Path.ChangeExtension(f, ".md"));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>All reports under the given roots (finished and in progress), newest first. Used by Bullet Monitor.</summary>
    public static List<GameSession> Scan(IEnumerable<string> roots, int max = 300)
    {
        var list = new List<GameSession>();
        var seen = new HashSet<string>();
        foreach (var root in roots)
        {
            if (!Directory.Exists(root)) continue;
            // Finished reports first: if a checkpoint is left next to its finished report, the finished one wins.
            foreach (var dir in SafeEnumerateDirs(root).OrderBy(d => Path.GetFileName(d) == ActiveFolder))
                foreach (var s in LoadFolder(dir))
                    if (seen.Add(s.Game + "/" + s.Id)) list.Add(s);
        }
        list.Sort((a, b) => b.Start.CompareTo(a.Start));
        if (list.Count > max) list.RemoveRange(max, list.Count - max);
        return list;
    }

    /// <summary>Path of the .md report next to a session's .json (finished runs only).</summary>
    public static string? FindMarkdown(IEnumerable<string> roots, GameSession s)
    {
        foreach (var root in roots)
        {
            var md = Path.Combine(root, SafeName(s.Game), s.Id + ".md");
            if (File.Exists(md)) return md;
        }
        return null;
    }

    public static GameSession? TryLoad(string file)
    {
        try
        {
            var s = JsonSerializer.Deserialize<GameSession>(File.ReadAllBytes(file), GameSession.Json);
            return s is { Game.Length: > 0, Id.Length: > 0 } ? s : null;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    private static List<GameSession> LoadFolder(string dir)
    {
        var list = new List<GameSession>();
        foreach (var f in SafeEnumerate(dir, "*.json"))
            if (TryLoad(f) is { } s) list.Add(s);
        list.Sort((a, b) => b.Start.CompareTo(a.Start));
        return list;
    }

    private static List<string> SafeEnumerate(string dir, string pattern)
    {
        try { return Directory.Exists(dir) ? Directory.EnumerateFiles(dir, pattern).ToList() : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    private static List<string> SafeEnumerateDirs(string root)
    {
        try { return Directory.EnumerateDirectories(root).ToList(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    private static void WriteAtomic(string path, string text)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, text, new UTF8Encoding(false));
        File.Move(tmp, path, overwrite: true);
    }
}
