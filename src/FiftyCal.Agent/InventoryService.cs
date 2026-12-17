using FiftyCal.Core.Inventory;
using FiftyCal.Games.Inventory;
using FiftyCal.Games.Library;

namespace FiftyCal.Agent;

/// <summary>
/// Checks the system inventory (Windows build, GPU driver, BIOS, power plan, displays) at start and every 30 minutes and
/// writes what changed to %ProgramData%\FiftyCal\inventory\history.jsonl. Crash reports list these changes
/// (recent_changes), game sessions compare them with the previous run.
/// </summary>
public sealed class InventoryService(ILogger<InventoryService> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(30);
    private readonly object _lock = new();
    private InventoryHistory? _history;

    public SystemInventory? Current { get; private set; }

    /// <summary>Reads the inventory now and records changes. Safe from any thread; never throws.</summary>
    public SystemInventory? ReadNow()
    {
        lock (_lock)
        {
            try
            {
                var now = InventoryReader.Read(Registries.System, DateTimeOffset.UtcNow, DisplayProbe.LoadNewest());
                Current = now;
                _history ??= OpenHistory();
                if (_history is not null)
                {
                    var changes = _history.Record(now);
                    foreach (var c in changes) logger.LogInformation("Изменение системы: {Change}", c.Text);
                }
                return now;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                logger.LogWarning("Инвентаризация системы: {Error}", e.Message);
                return Current;
            }
        }
    }

    /// <summary>Version of a running game by process name, for session reports.</summary>
    public static GameVersion? GameVersion(string processName) =>
        GameTuningService.ExePath(processName) is { } exe ? GameVersionReader.Read(exe) : null;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await Task.Yield();
        while (!ct.IsCancellationRequested)
        {
            ReadNow();
            try { await Task.Delay(Interval, ct); }
            catch (OperationCanceledException) { break; }
        }
    }

    private InventoryHistory? OpenHistory()
    {
        foreach (var dir in new[]
        {
            InventoryHistory.DefaultDirectory,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FiftyCal", "inventory"),
        })
        {
            try
            {
                Directory.CreateDirectory(dir);
                var probe = Path.Combine(dir, ".write-test");
                File.WriteAllText(probe, "");
                File.Delete(probe);
                return new InventoryHistory(dir);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                logger.LogDebug("Инвентаризация: папка {Dir} недоступна: {Error}", dir, e.Message);
            }
        }
        logger.LogWarning("Инвентаризация: нет папки для истории изменений");
        return null;
    }
}
