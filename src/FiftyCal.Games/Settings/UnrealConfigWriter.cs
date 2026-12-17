using System.Globalization;
using System.Text;

namespace FiftyCal.Games.Settings;

/// <summary>A setting to write: report name ("Shadows") and the value as the advisor shows it ("1 (Medium)", "False", "120").</summary>
public sealed record ConfigChange(string Setting, string Value);

public sealed record ConfigWriteResult
{
    public bool Ok { get; init; }
    /// <summary>game-running | no-config | read-only | nothing-to-change | unsupported | io.</summary>
    public string? ErrorCode { get; init; }
    public string? Error { get; init; }
    public ConfigBackup? Backup { get; init; }
    /// <summary>"Shadows: 3 → 1" per written setting.</summary>
    public List<string> Changed { get; init; } = [];
    /// <summary>Settings that have no known key in GameUserSettings.ini (left alone).</summary>
    public List<string> Skipped { get; init; } = [];

    public static ConfigWriteResult Fail(string code, string error) => new() { ErrorCode = code, Error = error };
}

/// <summary>
/// Writes graphics settings into an Unreal game's GameUserSettings.ini, the same file its own menu writes.
/// Safety rules: only menu-equivalent keys (scalability groups, resolution, window mode, V-Sync, frame cap), never
/// Engine.ini tweaks or files in the install folder; only while the game is closed (the game rewrites the file on exit);
/// a backup copy first; a read-only file is left alone (the user locked it on purpose); the rest of the file is kept as is.
/// </summary>
public static class UnrealConfigWriter
{
    public const string DefaultSettingsSection = "/Script/Engine.GameUserSettings";

    public static ConfigWriteResult Apply(string game, string exePath, string file, IReadOnlyList<ConfigChange> changes,
        Func<bool> gameRunning, ConfigBackups backups, DateTimeOffset now)
    {
        if (gameRunning()) return ConfigWriteResult.Fail("game-running", "The game is running: it would overwrite the file on exit. Close the game and try again.");
        if (!File.Exists(file)) return ConfigWriteResult.Fail("no-config", "GameUserSettings.ini not found: start and exit the game once.");
        if (new FileInfo(file).IsReadOnly) return ConfigWriteResult.Fail("read-only", "The settings file is read-only (locked on purpose?): not changed.");

        string text;
        try { text = File.ReadAllText(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ConfigWriteResult.Fail("io", e.Message); }

        var ini = IniFile.Parse(text);
        var edits = new List<(string Section, string Key, string Value)>();
        var changed = new List<string>();
        var skipped = new List<string>();
        foreach (var c in changes)
        {
            if (GraphicsSettingsReader.UnrealKey(c.Setting) is not { } k || RawValue(k.Key, c.Value) is not { } raw)
            {
                skipped.Add(c.Setting);
                continue;
            }
            // Games subclass the settings class ([/Script/Stalker2.S2GameUserSettings]): use the section the file already has.
            if (k.Section == DefaultSettingsSection) k = (SettingsSection(ini, k.Key), k.Key);
            var before = ini.Get(k.Section, k.Key);
            if (before is not null && Same(before, raw)) continue;
            edits.Add((k.Section, k.Key, raw));
            changed.Add($"{c.Setting}: {before ?? "—"} → {raw}");
        }
        if (edits.Count == 0) return new ConfigWriteResult { ErrorCode = "nothing-to-change", Error = "Every setting already has this value.", Skipped = skipped };

        var updated = Edit(text, edits);
        ConfigBackup backup;
        try
        {
            backup = backups.Create(game, Path.GetFileName(exePath), file, changed, now);
            WriteAtomically(file, updated);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return ConfigWriteResult.Fail("io", e.Message);
        }
        return new ConfigWriteResult { Ok = true, Backup = backup, Changed = changed, Skipped = skipped };
    }

    private static string SettingsSection(IniFile ini, string key)
    {
        var sections = ini.Entries.Select(e => e.Section).Where(x => x.EndsWith("GameUserSettings", StringComparison.OrdinalIgnoreCase)).Distinct().ToList();
        return ini.Entries.LastOrDefault(e => e.Key.Equals(key, StringComparison.OrdinalIgnoreCase) && sections.Contains(e.Section)).Section
            ?? sections.FirstOrDefault(x => !x.Equals(DefaultSettingsSection, StringComparison.OrdinalIgnoreCase))
            ?? DefaultSettingsSection;
    }

    /// <summary>Puts a backup copy back. The current file is backed up first, so a restore can be undone too.</summary>
    public static ConfigWriteResult Restore(ConfigBackup b, Func<bool> gameRunning, ConfigBackups backups, DateTimeOffset now)
    {
        if (gameRunning()) return ConfigWriteResult.Fail("game-running", "The game is running: close it first.");
        try
        {
            var copy = backups.CopyOf(b);
            ConfigBackup? before = null;
            if (File.Exists(b.File))
            {
                if (new FileInfo(b.File).IsReadOnly) return ConfigWriteResult.Fail("read-only", "The settings file is read-only: not changed.");
                before = backups.Create(b.Game, b.Exe, b.File, [$"before restoring the copy of {b.Time.UtcDateTime:yyyy-MM-dd HH:mm} UTC"], now);
            }
            else Directory.CreateDirectory(Path.GetDirectoryName(b.File)!);
            WriteAtomically(b.File, File.ReadAllText(copy));
            backups.MarkRestored(b, now);
            return new ConfigWriteResult { Ok = true, Backup = before, Changed = b.Changes.Select(c => "undo " + c).ToList() };
        }
        catch (InvalidDataException e) { return ConfigWriteResult.Fail("damaged", e.Message); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ConfigWriteResult.Fail("io", e.Message); }
    }

    /// <summary>Ini value for a shown value: "1 (Medium)" → "1", "none" frame cap → "0.000000", True/False as is.</summary>
    public static string? RawValue(string key, string shown)
    {
        var v = shown.Trim();
        var space = v.IndexOf(' ');
        if (space > 0 && v.EndsWith(')')) v = v[..space];
        if (key == "FrameRateLimit")
        {
            if (v.Equals("none", StringComparison.OrdinalIgnoreCase)) return "0.000000";
            return double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) && f >= 0 && f <= 1000
                ? f.ToString("0.000000", CultureInfo.InvariantCulture) : null;
        }
        if (key.StartsWith("b", StringComparison.Ordinal))
            return v.Equals("true", StringComparison.OrdinalIgnoreCase) ? "True" : v.Equals("false", StringComparison.OrdinalIgnoreCase) ? "False" : null;
        if (key == "sg.ResolutionQuality")
            return double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var r) && r >= 10 && r <= 200
                ? r.ToString("0.000000", CultureInfo.InvariantCulture) : null;
        if (key.StartsWith("sg.", StringComparison.Ordinal))
            return int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) && i >= 0 && i <= 4
                ? i.ToString(CultureInfo.InvariantCulture) : null;
        return int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n >= 0 ? n.ToString(CultureInfo.InvariantCulture) : null;
    }

    private static bool Same(string a, string b) =>
        string.Equals(a, b, StringComparison.OrdinalIgnoreCase)
        || (double.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out var x) && double.TryParse(b, NumberStyles.Float, CultureInfo.InvariantCulture, out var y) && x == y);

    /// <summary>Replaces the last plain "Key=" line of each section (the one the engine uses), or appends to the section, or adds the section.</summary>
    internal static string Edit(string text, IReadOnlyList<(string Section, string Key, string Value)> edits)
    {
        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
        var trailing = lines.Count > 0 && lines[^1].Length == 0;
        if (trailing) lines.RemoveAt(lines.Count - 1);

        foreach (var group in edits.GroupBy(e => e.Section, StringComparer.OrdinalIgnoreCase))
        {
            // Section bounds (the last occurrence of the header, like the reader's "last value wins").
            int start = -1;
            for (var i = 0; i < lines.Count; i++)
                if (Header(lines[i]) is { } h && h.Equals(group.Key, StringComparison.OrdinalIgnoreCase)) start = i;
            if (start < 0)
            {
                if (lines.Count > 0 && lines[^1].Trim().Length > 0) lines.Add("");
                lines.Add($"[{group.Key}]");
                foreach (var e in group) lines.Add($"{e.Key}={e.Value}");
                continue;
            }
            var end = start + 1;
            while (end < lines.Count && Header(lines[end]) is null) end++;
            foreach (var e in group)
            {
                var at = -1;
                for (var i = start + 1; i < end; i++)
                {
                    var l = lines[i].TrimStart();
                    var eq = l.IndexOf('=');
                    if (eq > 0 && l[0] is not (';' or '#' or '+' or '-' or '.' or '!') && l[..eq].Trim().Equals(e.Key, StringComparison.OrdinalIgnoreCase)) at = i;
                }
                if (at >= 0)
                {
                    var l = lines[at];
                    lines[at] = l[..(l.IndexOf('=') + 1)] + e.Value;
                }
                else
                {
                    // After the last non-empty line of the section.
                    var insert = end;
                    while (insert > start + 1 && lines[insert - 1].Trim().Length == 0) insert--;
                    lines.Insert(insert, $"{e.Key}={e.Value}");
                    end++;
                }
            }
        }
        var sb = new StringBuilder(string.Join(newline, lines));
        if (trailing) sb.Append(newline);
        return sb.ToString();
    }

    private static string? Header(string line)
    {
        var t = line.Trim();
        return t.Length >= 2 && t[0] == '[' && t[^1] == ']' ? t[1..^1].Trim() : null;
    }

    private static void WriteAtomically(string file, string text)
    {
        var tmp = file + ".50cal-tmp";
        // Unreal writes its ini as UTF-16 LE with BOM on some versions and as UTF-8/ANSI on others: keep the original encoding.
        var encoding = DetectEncoding(file);
        File.WriteAllText(tmp, text, encoding);
        File.Move(tmp, file, overwrite: true);
    }

    private static Encoding DetectEncoding(string file)
    {
        if (!File.Exists(file)) return new UTF8Encoding(false);
        Span<byte> bom = stackalloc byte[3];
        using var s = File.OpenRead(file);
        var n = s.Read(bom);
        if (n >= 2 && bom[0] == 0xFF && bom[1] == 0xFE) return new UnicodeEncoding(false, true);
        if (n >= 3 && bom[0] == 0xEF && bom[1] == 0xBB && bom[2] == 0xBF) return new UTF8Encoding(true);
        return new UTF8Encoding(false);
    }
}
