using System.Text;

namespace FiftyCal.Games.Library;

/// <summary>
/// Minimal reader of Valve's text KeyValues format (libraryfolders.vdf, appmanifest_*.acf):
/// "key" "value" pairs and "key" { ... } blocks, // comments, backslash escapes inside quotes.
/// </summary>
public sealed class VdfNode
{
    public Dictionary<string, string> Values { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, VdfNode> Children { get; } = new(StringComparer.OrdinalIgnoreCase);

    public string? this[string key] => Values.TryGetValue(key, out var v) ? v : null;
    public VdfNode? Child(string key) => Children.TryGetValue(key, out var c) ? c : null;

    public static VdfNode Parse(string text)
    {
        var tokens = Tokenize(text).GetEnumerator();
        var root = new VdfNode();
        Read(tokens, root, depth: 0);
        return root;
    }

    public static VdfNode? TryLoad(string path)
    {
        try { return File.Exists(path) ? Parse(File.ReadAllText(path)) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private static void Read(IEnumerator<string> tokens, VdfNode node, int depth)
    {
        while (tokens.MoveNext())
        {
            var key = tokens.Current;
            if (key == "}") return;
            if (key == "{") continue; // malformed: stray brace
            if (!tokens.MoveNext()) return;
            var next = tokens.Current;
            if (next == "{")
            {
                var child = new VdfNode();
                if (depth < 32) Read(tokens, child, depth + 1);
                node.Children[key] = child;
            }
            else if (next == "}")
            {
                return;
            }
            else
            {
                node.Values[key] = next;
            }
        }
    }

    private static IEnumerable<string> Tokenize(string s)
    {
        var i = 0;
        while (i < s.Length)
        {
            var c = s[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == '/' && i + 1 < s.Length && s[i + 1] == '/')
            {
                while (i < s.Length && s[i] != '\n') i++;
                continue;
            }
            if (c is '{' or '}') { yield return c.ToString(); i++; continue; }
            var sb = new StringBuilder();
            if (c == '"')
            {
                i++;
                while (i < s.Length && s[i] != '"')
                {
                    if (s[i] == '\\' && i + 1 < s.Length)
                    {
                        i++;
                        sb.Append(s[i] switch { 'n' => '\n', 't' => '\t', _ => s[i] });
                    }
                    else sb.Append(s[i]);
                    i++;
                }
                i++;
            }
            else
            {
                while (i < s.Length && !char.IsWhiteSpace(s[i]) && s[i] is not ('{' or '}' or '"')) sb.Append(s[i++]);
            }
            yield return sb.ToString();
        }
    }
}
