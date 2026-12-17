namespace FiftyCal.Games.Settings;

/// <summary>
/// Reader of Unreal-style ini files: [Section] headers, key=value lines, ; and # comments. Keys may repeat
/// (Unreal's +Key= arrays); the last plain value wins, which is how the engine reads scalar settings.
/// </summary>
public sealed class IniFile
{
    private readonly List<(string Section, string Key, string Value)> _entries = [];

    public IReadOnlyList<(string Section, string Key, string Value)> Entries => _entries;

    public static IniFile Parse(string text)
    {
        var ini = new IniFile();
        var section = "";
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim().TrimEnd('\r');
            if (line.Length == 0 || line[0] is ';' or '#') continue;
            if (line[0] == '[' && line[^1] == ']')
            {
                section = line[1..^1].Trim();
                continue;
            }
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var key = line[..eq].Trim().TrimStart('+', '-', '.', '!');
            ini._entries.Add((section, key, line[(eq + 1)..].Trim()));
        }
        return ini;
    }

    public static IniFile? TryLoad(string path)
    {
        try { return File.Exists(path) ? Parse(File.ReadAllText(path)) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Value of the key in the section, or in any section when <paramref name="section"/> is null.</summary>
    public string? Get(string? section, string key)
    {
        for (var i = _entries.Count - 1; i >= 0; i--)
        {
            var e = _entries[i];
            if ((section is null || e.Section.Equals(section, StringComparison.OrdinalIgnoreCase)) && e.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
                return e.Value;
        }
        return null;
    }

    public IEnumerable<(string Key, string Value)> Section(string section) =>
        _entries.Where(e => e.Section.Equals(section, StringComparison.OrdinalIgnoreCase)).Select(e => (e.Key, e.Value));
}
