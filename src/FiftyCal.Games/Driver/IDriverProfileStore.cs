namespace FiftyCal.Games.Driver;

/// <summary>A driver profile: NVIDIA's own (predefined, e.g. "Cyberpunk 2077") or one created by the user / 50cal.</summary>
public sealed record DriverProfileRef(string Name, bool Predefined, nint Handle);

/// <summary>Where a setting's value comes from: set in the game's profile, inherited from the global profile, or the driver default.</summary>
public enum SettingSource { Profile, Global, Default }

/// <summary>A setting as the driver reports it for a profile. <see cref="Predefined"/> = the value is NVIDIA's, not the user's.</summary>
public sealed record DriverSettingValue(uint Value, SettingSource Source, bool Predefined);

public sealed class DriverException(string message, int status = 0) : Exception(message)
{
    public int Status { get; } = status;
}

/// <summary>
/// The driver's profile database (NVIDIA DRS). One instance = one loaded snapshot; <see cref="Save"/> writes it back.
/// The real one is <see cref="NvidiaDriverStore"/>; tests use an in-memory fake.
/// </summary>
public interface IDriverProfileStore : IDisposable
{
    /// <summary>Profile the exe belongs to, or null if no profile lists it.</summary>
    DriverProfileRef? FindProfile(string exePath);
    DriverProfileRef? FindProfileByName(string name);
    /// <summary>Creates a user profile and adds the exe (file name) to it.</summary>
    DriverProfileRef CreateProfile(string name, string exeFileName);
    void AddApplication(DriverProfileRef profile, string exeFileName);
    /// <summary>The setting as seen by the profile (may be inherited), or null if the driver does not know it.</summary>
    DriverSettingValue? GetSetting(DriverProfileRef profile, uint id);
    DriverSettingValue? GetGlobalSetting(uint id);
    void SetSetting(DriverProfileRef profile, uint id, uint value);
    /// <summary>Removes the user's value; a predefined value (if any) applies again.</summary>
    void DeleteSetting(DriverProfileRef profile, uint id);
    /// <summary>Puts NVIDIA's predefined value of the setting back (for settings of NVIDIA's own game profiles).</summary>
    void RestoreDefault(DriverProfileRef profile, uint id);
    void DeleteProfile(DriverProfileRef profile);
    void Save();
}
