using System.Text.Json;

namespace FiftyCal.Core.Inventory;

/// <summary>One detected change set: when it was noticed and what changed.</summary>
public sealed record InventoryHistoryEntry(DateTimeOffset Time, List<InventoryChange> Changes);

/// <summary>
/// The latest inventory (current.json) and every change ever noticed (history.jsonl, one JSON object per line) in
/// %ProgramData%\FiftyCal\inventory. Changes are noticed when the agent checks (at start and every 30 minutes), so the
/// time is "noticed by", not "installed at". Readers never throw: a broken line is skipped.
/// </summary>
public sealed class InventoryHistory(string directory)
{
    public const string CurrentFile = "current.json";
    public const string HistoryFile = "history.jsonl";
    private const int KeepEntries = 500;

    public string Directory => directory;

    public static string DefaultDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FiftyCal", "inventory");

    public SystemInventory? LoadCurrent()
    {
        try
        {
            var p = Path.Combine(directory, CurrentFile);
            return File.Exists(p) ? JsonSerializer.Deserialize<SystemInventory>(File.ReadAllText(p), SystemInventory.Json) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    /// <summary>Compares with the saved inventory, appends the changes to the history and saves <paramref name="now"/> as current.</summary>
    public List<InventoryChange> Record(SystemInventory now)
    {
        var changes = InventoryDiff.Compare(LoadCurrent(), now);
        System.IO.Directory.CreateDirectory(directory);
        if (changes.Count > 0)
        {
            var line = JsonSerializer.Serialize(new InventoryHistoryEntry(now.Time, changes), SystemInventory.Json);
            var path = Path.Combine(directory, HistoryFile);
            File.AppendAllText(path, line + "\n");
            Trim(path);
        }
        var tmp = Path.Combine(directory, CurrentFile + ".tmp");
        File.WriteAllText(tmp, JsonSerializer.Serialize(now, SystemInventory.Json));
        File.Move(tmp, Path.Combine(directory, CurrentFile), overwrite: true);
        return changes;
    }

    /// <summary>Changes noticed in [from, to], oldest first.</summary>
    public List<InventoryHistoryEntry> Read(DateTimeOffset from, DateTimeOffset to) => ReadAll().Where(e => e.Time >= from && e.Time <= to).ToList();

    public List<InventoryHistoryEntry> ReadAll()
    {
        var list = new List<InventoryHistoryEntry>();
        try
        {
            var p = Path.Combine(directory, HistoryFile);
            if (!File.Exists(p)) return list;
            foreach (var line in File.ReadLines(p))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    if (JsonSerializer.Deserialize<InventoryHistoryEntry>(line, SystemInventory.Json) is { } e) list.Add(e);
                }
                catch (JsonException) { }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return list.OrderBy(e => e.Time).ToList();
    }

    private static void Trim(string path)
    {
        var lines = File.ReadAllLines(path);
        if (lines.Length > KeepEntries) File.WriteAllLines(path, lines[^KeepEntries..]);
    }
}
