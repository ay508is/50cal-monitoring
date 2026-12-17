namespace FiftyCal.Games.Library;

/// <summary>A game found on the PC by one of the launcher scanners.</summary>
public sealed record InstalledGame
{
    /// <summary>"steam:1091500", "epic:Fortnite", "gog:1207664643", "xbox:Forza Horizon 5"... Stable between scans.</summary>
    public required string Id { get; init; }
    public required string Name { get; init; }
    /// <summary>One of <see cref="Launchers"/>.</summary>
    public required string Launcher { get; init; }
    public required string InstallDir { get; init; }
    /// <summary>Full path of the game's main exe if known or found, else null.</summary>
    public string? MainExe { get; init; }
    /// <summary>"Unreal Engine", "Unity"... or null.</summary>
    public string? Engine { get; init; }

    public string? ExeName => MainExe is null ? null : Path.GetFileName(MainExe);
}

public static class Launchers
{
    public const string Steam = "Steam";
    public const string Epic = "Epic Games";
    public const string Gog = "GOG";
    public const string Ubisoft = "Ubisoft Connect";
    public const string Ea = "EA app";
    public const string BattleNet = "Battle.net";
    public const string HoYoPlay = "HoYoPlay";
    public const string Xbox = "Xbox";
    public const string Riot = "Riot Client";
    public const string Rockstar = "Rockstar Games";
}
