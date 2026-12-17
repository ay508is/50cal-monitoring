using System.Text.Json;

namespace FiftyCal.Games.Advisor;

/// <summary>What the player wants from a game: as many and as even frames as possible, or a steady frame rate with the best picture.</summary>
public enum PlayStyle { Competitive, Story }

public sealed record GameGoal(PlayStyle Style, int TargetFps);

/// <summary>
/// The player's choice per game (exe name, lower case): %LocalAppData%\FiftyCal\games.json.
/// Without a choice, known esports games are competitive with a 144 FPS goal, the rest story games with 60 FPS.
/// </summary>
public sealed class GameGoals
{
    public const int CompetitiveDefault = 144;
    public const int StoryDefault = 60;

    private static readonly HashSet<string> CompetitiveExes = new(StringComparer.OrdinalIgnoreCase)
    {
        "cs2.exe", "csgo.exe", "valorant.exe", "valorant-win64-shipping.exe", "fortniteclient-win64-shipping.exe", "r5apex.exe", "r5apex_dx12.exe",
        "overwatch.exe", "dota2.exe", "league of legends.exe", "tslgame.exe", "rainbowsix.exe", "rainbowsix_vulkan.exe", "cod.exe",
        "marvel-win64-shipping.exe", "deadlock.exe", "rocketleague.exe", "eft.exe", "escapefromtarkov.exe", "thefinals.exe", "discovery.exe",
        "warthunder.exe", "aces.exe", "worldoftanks.exe", "osu!.exe", "dbd.exe", "deadbydaylight-win64-shipping.exe", "pubg.exe",
    };

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly Dictionary<string, GameGoal> _goals = new(StringComparer.OrdinalIgnoreCase);

    public GameGoals(string? path = null)
    {
        FilePath = path ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FiftyCal", "games.json");
        try
        {
            if (File.Exists(FilePath) && JsonSerializer.Deserialize<Dictionary<string, GameGoal>>(File.ReadAllText(FilePath), Json) is { } d)
                foreach (var (k, v) in d) _goals[k] = v;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
    }

    public string FilePath { get; }

    public static GameGoal Default(string? exe) => exe is not null && CompetitiveExes.Contains(Driver.TuningJournal.ExeFileName(exe))
        ? new GameGoal(PlayStyle.Competitive, CompetitiveDefault)
        : new GameGoal(PlayStyle.Story, StoryDefault);

    public GameGoal Get(string? exe) => exe is not null && _goals.TryGetValue(Driver.TuningJournal.ExeFileName(exe), out var g) ? g : Default(exe);

    public void Set(string exe, GameGoal goal)
    {
        _goals[Driver.TuningJournal.ExeFileName(exe).ToLowerInvariant()] = goal;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(_goals, Json));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
