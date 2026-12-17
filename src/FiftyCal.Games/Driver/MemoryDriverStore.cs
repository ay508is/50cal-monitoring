

namespace FiftyCal.Games.Driver;

/// <summary>In-memory driver profiles (tests and the demo data of Bullet Monitor screenshots): profiles with apps, NVIDIA predefined values, user values and a global profile.</summary>
public sealed class MemoryDriverStore : IDriverProfileStore
{
    public sealed class Profile
    {
        public required string Name { get; init; }
        public bool Predefined { get; init; }
        public List<string> Apps { get; } = [];
        public Dictionary<uint, uint> PredefinedValues { get; } = [];
        public Dictionary<uint, uint> UserValues { get; } = [];
    }

    private nint _next = 1;
    public Dictionary<nint, Profile> Profiles { get; } = [];
    public Dictionary<uint, uint> Global { get; } = [];
    public int Saves { get; private set; }
    public bool FailSave { get; set; }

    public Profile Add(string name, bool predefined, params string[] apps)
    {
        var p = new Profile { Name = name, Predefined = predefined };
        p.Apps.AddRange(apps.Select(a => a.ToLowerInvariant()));
        Profiles[_next++] = p;
        return p;
    }

    private DriverProfileRef Ref(nint h) => new(Profiles[h].Name, Profiles[h].Predefined, h);

    public DriverProfileRef? FindProfile(string exePath)
    {
        var exe = Path.GetFileName(exePath.Replace('\\', '/')).ToLowerInvariant();
        var hit = Profiles.FirstOrDefault(kv => kv.Value.Apps.Contains(exe));
        return hit.Value is null ? null : Ref(hit.Key);
    }

    public DriverProfileRef? FindProfileByName(string name)
    {
        var hit = Profiles.FirstOrDefault(kv => kv.Value.Name == name);
        return hit.Value is null ? null : Ref(hit.Key);
    }

    public DriverProfileRef CreateProfile(string name, string exeFileName)
    {
        if (FindProfileByName(name) is not null) throw new DriverException("profile name in use", -164);
        Add(name, false, exeFileName);
        return Ref(_next - 1);
    }

    public void AddApplication(DriverProfileRef profile, string exeFileName) => Profiles[profile.Handle].Apps.Add(exeFileName.ToLowerInvariant());

    public DriverSettingValue? GetSetting(DriverProfileRef profile, uint id)
    {
        var p = Profiles[profile.Handle];
        if (p.UserValues.TryGetValue(id, out var u)) return new DriverSettingValue(u, SettingSource.Profile, false);
        if (p.PredefinedValues.TryGetValue(id, out var v)) return new DriverSettingValue(v, SettingSource.Profile, true);
        return GetGlobalSetting(id);
    }

    public DriverSettingValue? GetGlobalSetting(uint id) => Global.TryGetValue(id, out var g) ? new DriverSettingValue(g, SettingSource.Global, false) : null;

    public void SetSetting(DriverProfileRef profile, uint id, uint value) => Profiles[profile.Handle].UserValues[id] = value;

    public void DeleteSetting(DriverProfileRef profile, uint id) => Profiles[profile.Handle].UserValues.Remove(id);

    public void RestoreDefault(DriverProfileRef profile, uint id)
    {
        if (!Profiles[profile.Handle].Predefined) throw new DriverException("not predefined");
        Profiles[profile.Handle].UserValues.Remove(id);
    }

    public void DeleteProfile(DriverProfileRef profile) => Profiles.Remove(profile.Handle);

    public void Save()
    {
        if (FailSave) throw new DriverException("administrator rights required (-137)", -137);
        Saves++;
    }

    // Shared between requests like the real driver database: nothing to release.
    public void Dispose() { }
}
