namespace FiftyCal.Core.Games;

/// <summary>
/// Graphics settings of a game at the moment a session started: what the game's own config file says and what the
/// NVIDIA driver profile forces for its exe. Goes into session reports and black-box reports, so an AI sees
/// "Ultra textures on an 8 GB card" or "FPS capped by the driver at 60" without asking.
/// Every part is optional: unknown engine, no config file yet, no NVIDIA GPU.
/// </summary>
public sealed record GameGraphics
{
    /// <summary>"Unreal Engine", "Unity"... or null if not recognised.</summary>
    public string? Engine { get; init; }
    /// <summary>Config file the settings were read from (user name in the path is replaced with %USER%).</summary>
    public string? ConfigFile { get; init; }
    /// <summary>Settings from the game's config, e.g. "sg.ShadowQuality" = "3 (Epic)". Ordered, most important first.</summary>
    public List<NameValue> Settings { get; init; } = [];
    /// <summary>NVIDIA driver profile the exe belongs to, null if none / not NVIDIA.</summary>
    public string? DriverProfile { get; init; }
    /// <summary>Driver settings that differ from the defaults for this exe (profile or global).</summary>
    public List<NameValue> DriverSettings { get; init; } = [];
    /// <summary>When 50cal last changed the driver profile of this game (UTC), null if never.</summary>
    public DateTimeOffset? TunedAt { get; init; }
    /// <summary>Why something could not be read (no admin, unknown engine...). English, for the report.</summary>
    public List<string> Notes { get; init; } = [];

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsEmpty => Engine is null && Settings.Count == 0 && DriverProfile is null && DriverSettings.Count == 0;
}

public sealed record NameValue(string Name, string Value);

/// <summary>Markdown block for session and crash reports (English, like all AI reports).</summary>
public static class GameGraphicsMarkdown
{
    public static void Append(System.Text.StringBuilder sb, GameGraphics? g, string heading = "## Graphics settings at session start")
    {
        sb.AppendLine(heading);
        if (g is null || (g.IsEmpty && g.Notes.Count == 0))
        {
            sb.AppendLine("- Not recorded.");
            sb.AppendLine();
            return;
        }
        if (g.Engine is not null) sb.AppendLine($"- **Engine:** {g.Engine}");
        if (g.ConfigFile is not null) sb.AppendLine($"- **Game config:** `{g.ConfigFile}`");
        if (g.Settings.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("| Game setting | Value |");
            sb.AppendLine("|---|---|");
            foreach (var s in g.Settings) sb.AppendLine($"| {Cell(s.Name)} | {Cell(s.Value)} |");
            sb.AppendLine();
        }
        sb.AppendLine($"- **NVIDIA driver profile:** {g.DriverProfile ?? "none (global settings apply)"}");
        if (g.TunedAt is { } t)
            sb.AppendLine($"- **Driver settings changed by 50cal:** {t.UtcDateTime:yyyy-MM-dd HH:mm} UTC (can be rolled back in Bullet Monitor → Games)");
        if (g.DriverSettings.Count == 0) sb.AppendLine("- Driver settings: all at defaults.");
        foreach (var d in g.DriverSettings) sb.AppendLine($"- Driver: {d.Name} = {d.Value}");
        foreach (var n in g.Notes) sb.AppendLine($"- Note: {n}");
        sb.AppendLine();
    }

    private static string Cell(string s) => s.Replace("|", "\\|").Replace("\n", " ");
}
