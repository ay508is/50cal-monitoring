using System.Text.Json;
using System.Text.Json.Serialization;
using FiftyCal.Core.Games;

namespace FiftyCal.Games.Driver;

/// <summary>A curated setting as it applies to the game right now.</summary>
public sealed record DriverSettingState
{
    public uint Id { get; init; }
    public string Key { get; init; } = "";
    public uint Value { get; init; }
    /// <summary>"profile", "global" or "default".</summary>
    public string Source { get; init; } = "default";
    /// <summary>50cal changed it and has not rolled it back.</summary>
    public bool ChangedBy50cal { get; init; }
}

/// <summary>Driver profile of a game: which profile the exe belongs to and the curated settings.</summary>
public sealed record DriverProfileState
{
    public string Exe { get; init; } = "";
    public string? ProfileName { get; init; }
    public bool ProfilePredefined { get; init; }
    public List<DriverSettingState> Settings { get; init; } = [];
    public DateTimeOffset? LastChange { get; init; }
    public bool CanRollback { get; init; }
}

/// <summary>One "Apply" press: what was changed in which profile, with the values before (the backup).</summary>
public sealed record TuningChange
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N")[..12];
    public DateTimeOffset Time { get; init; }
    /// <summary>Exe file name, lower case.</summary>
    public string Exe { get; init; } = "";
    public string? Game { get; init; }
    public string Profile { get; init; } = "";
    public bool ProfilePredefined { get; init; }
    /// <summary>50cal created the profile (rollback deletes it).</summary>
    public bool CreatedProfile { get; init; }
    public List<SettingChange> Settings { get; init; } = [];
    public bool RolledBack { get; init; }
}

/// <summary><see cref="Before"/> null = the profile had no own value; <see cref="After"/> null = the own value was removed.</summary>
public sealed record SettingChange(uint Id, uint? Before, bool BeforePredefined, uint? After);

/// <summary>Journal of driver changes, %ProgramData%\FiftyCal\tuning\journal.json. It is the backup used by rollback.</summary>
public sealed class TuningJournal
{
    public const int MaxEntries = 500;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FiftyCal", "tuning", "journal.json");

    public TuningJournal(string? path = null)
    {
        FilePath = path ?? DefaultPath;
        try
        {
            if (File.Exists(FilePath))
                Entries = JsonSerializer.Deserialize<List<TuningChange>>(File.ReadAllText(FilePath), Json) ?? [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            // A broken journal must not block tuning: keep it aside for a human and start a new one.
            try { File.Copy(FilePath, FilePath + ".broken", overwrite: true); } catch (Exception) { }
        }
    }

    public string FilePath { get; }
    public List<TuningChange> Entries { get; private set; } = [];

    public IEnumerable<TuningChange> Active(string exe) =>
        Entries.Where(e => !e.RolledBack && e.Exe.Equals(ExeKey(exe), StringComparison.OrdinalIgnoreCase));

    public void Add(TuningChange change)
    {
        Entries.Add(change);
        if (Entries.Count > MaxEntries) Entries = Entries.Where(e => !e.RolledBack).TakeLast(MaxEntries).ToList();
        Save();
    }

    public void MarkRolledBack(IEnumerable<string> ids)
    {
        var set = ids.ToHashSet();
        Entries = Entries.Select(e => set.Contains(e.Id) ? e with { RolledBack = true } : e).ToList();
        Save();
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(Entries, Json));
        File.Move(tmp, FilePath, overwrite: true);
    }

    public static string ExeKey(string exe) => ExeFileName(exe).ToLowerInvariant();

    /// <summary>File name of a Windows path, also when tests run on Linux.</summary>
    public static string ExeFileName(string exe) => exe[(exe.LastIndexOfAny(['\\', '/']) + 1)..];
}

/// <summary>
/// Reads, changes and rolls back the curated driver settings of one game. Every change is journaled with the value
/// before it, so "Вернуть как было" restores exactly what the user had, including NVIDIA's predefined values.
/// </summary>
public sealed class DriverTuner(TuningJournal journal)
{
    public TuningJournal Journal { get; } = journal;

    public DriverProfileState Read(IDriverProfileStore store, string exePath)
    {
        var profile = store.FindProfile(exePath);
        var active = Journal.Active(exePath).ToList();
        var changed = active.SelectMany(e => e.Settings).Select(s => s.Id).ToHashSet();
        var settings = DriverSettingCatalog.All.Select(def =>
        {
            var v = (profile is null ? null : store.GetSetting(profile, def.Id)) ?? store.GetGlobalSetting(def.Id);
            return new DriverSettingState
            {
                Id = def.Id, Key = def.Key, Value = v?.Value ?? def.Default,
                Source = v?.Source switch { SettingSource.Profile => "profile", SettingSource.Global => "global", _ => "default" },
                ChangedBy50cal = changed.Contains(def.Id),
            };
        }).ToList();
        return new DriverProfileState
        {
            Exe = TuningJournal.ExeKey(exePath), ProfileName = profile?.Name, ProfilePredefined = profile?.Predefined ?? false,
            Settings = settings, LastChange = active.Count > 0 ? active.Max(e => e.Time) : null, CanRollback = active.Count > 0,
        };
    }

    /// <summary>
    /// Applies <paramref name="desired"/> (setting id → value, null = remove the profile's own value).
    /// Returns the journal entry, or null when nothing differed. Throws <see cref="ArgumentException"/> for a setting or
    /// value outside the catalog: the service accepts nothing else.
    /// </summary>
    public TuningChange? Apply(IDriverProfileStore store, string exePath, string? game, IReadOnlyDictionary<uint, uint?> desired, DateTimeOffset now)
    {
        var wanted = new Dictionary<uint, uint?>(desired);
        foreach (var (id, value) in desired)
        {
            var def = DriverSettingCatalog.Find(id) ?? throw new ArgumentException($"Setting 0x{id:X8} is not in the catalog");
            if (value is { } v && !DriverSettingCatalog.IsAllowed(id, v)) throw new ArgumentException($"Value {v} is not allowed for {def.Key}");
            if (value is { } x && x != def.Default && def.Requires is { } req && !wanted.ContainsKey(req.Id)) wanted[req.Id] = req.Value;
        }

        var exeName = TuningJournal.ExeFileName(exePath);
        var profile = store.FindProfile(exePath);
        var created = false;
        if (profile is null)
        {
            if (wanted.Values.All(v => v is null)) return null;
            var name = "50cal - " + (string.IsNullOrWhiteSpace(game) ? Path.GetFileNameWithoutExtension(exeName) : game.Trim());
            if (store.FindProfileByName(name) is { } existing)
            {
                store.AddApplication(existing, exeName);
                profile = existing;
            }
            else
            {
                profile = store.CreateProfile(name, exeName);
                created = true;
            }
        }

        var changes = new List<SettingChange>();
        foreach (var (id, value) in wanted)
        {
            var before = store.GetSetting(profile, id);
            var own = before is { Source: SettingSource.Profile } ? before : null;
            if (value is null)
            {
                if (own is null || own.Predefined) continue;
                Remove(store, profile, id);
                changes.Add(new SettingChange(id, own.Value, false, null));
            }
            else
            {
                if (own is not null && own.Value == value) continue;
                // Inherited (global/default) value is already what is wanted: no need for an own value.
                if (own is null && (before?.Value ?? DriverSettingCatalog.Find(id)?.Default) == value) continue;
                store.SetSetting(profile, id, value.Value);
                changes.Add(new SettingChange(id, own?.Value, own?.Predefined ?? false, value));
            }
        }
        if (changes.Count == 0 && !created) return null;

        store.Save();
        var entry = new TuningChange
        {
            Time = now, Exe = TuningJournal.ExeKey(exePath), Game = game, Profile = profile.Name, ProfilePredefined = profile.Predefined,
            CreatedProfile = created, Settings = changes,
        };
        Journal.Add(entry);
        return entry;
    }

    /// <summary>Undoes every change 50cal made for this exe, newest first. Returns how many settings were restored.</summary>
    public int Rollback(IDriverProfileStore store, string exePath)
    {
        var entries = Journal.Active(exePath).OrderByDescending(e => e.Time).ToList();
        if (entries.Count == 0) return 0;
        var restored = 0;
        foreach (var e in entries)
        {
            var profile = store.FindProfile(exePath) ?? store.FindProfileByName(e.Profile);
            if (profile is null) continue; // the user deleted the profile: nothing left to undo
            foreach (var s in Enumerable.Reverse(e.Settings))
            {
                if (s.Before is null) Remove(store, profile, s.Id);
                else if (s.BeforePredefined) Restore(store, profile, s.Id, s.Before.Value);
                else store.SetSetting(profile, s.Id, s.Before.Value);
                restored++;
            }
            if (e.CreatedProfile) store.DeleteProfile(profile);
        }
        store.Save();
        Journal.MarkRolledBack(entries.Select(e => e.Id));
        return restored;
    }

    /// <summary>Current non-default driver settings in English, for session and crash reports.</summary>
    public static (string? Profile, List<NameValue> Settings) Describe(DriverProfileState state)
    {
        var list = new List<NameValue>();
        foreach (var s in state.Settings)
        {
            if (DriverSettingCatalog.Find(s.Id) is not { } def || (s.Value == def.Default && !s.ChangedBy50cal)) continue;
            var where = s.Source == "profile" ? "game profile" : s.Source == "global" ? "global" : "default";
            list.Add(new NameValue(def.En, $"{def.EnValue(s.Value)} ({where}{(s.ChangedBy50cal ? ", set by 50cal" : "")})"));
        }
        return (state.ProfileName, list);
    }

    private static void Remove(IDriverProfileStore store, DriverProfileRef profile, uint id)
    {
        if (profile.Predefined)
        {
            try { store.RestoreDefault(profile, id); return; }
            catch (DriverException) { }
        }
        store.DeleteSetting(profile, id);
    }

    private static void Restore(IDriverProfileStore store, DriverProfileRef profile, uint id, uint value)
    {
        try { store.RestoreDefault(profile, id); }
        catch (DriverException) { store.SetSetting(profile, id, value); }
    }
}
