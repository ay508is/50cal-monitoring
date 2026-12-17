using FiftyCal.Games.Driver;
using C = FiftyCal.Games.Driver.DriverSettingCatalog;

namespace FiftyCal.Games.Tests;

public class DriverTunerTests : IDisposable
{
    private readonly TempDir _t = new();
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);
    private const string Exe = @"C:\Games\Cyberpunk 2077\bin\x64\Cyberpunk2077.exe";

    private DriverTuner Tuner() => new(new TuningJournal(_t.Path("journal.json")));

    public void Dispose() => _t.Dispose();

    [Fact]
    public void Read_shows_profile_global_and_default_values()
    {
        var store = new MemoryDriverStore();
        var p = store.Add("Cyberpunk 2077", true, "cyberpunk2077.exe");
        p.PredefinedValues[C.PowerMode] = 1;
        store.Global[C.VSync] = 0x08416747;

        var s = Tuner().Read(store, Exe);

        Assert.Equal("Cyberpunk 2077", s.ProfileName);
        Assert.True(s.ProfilePredefined);
        Assert.Equal(C.All.Count, s.Settings.Count);
        Assert.Equal(("profile", 1u), (s.Settings.Single(x => x.Id == C.PowerMode).Source, s.Settings.Single(x => x.Id == C.PowerMode).Value));
        Assert.Equal("global", s.Settings.Single(x => x.Id == C.VSync).Source);
        Assert.Equal(("default", 0u), (s.Settings.Single(x => x.Id == C.FrameRateLimit).Source, s.Settings.Single(x => x.Id == C.FrameRateLimit).Value));
        Assert.False(s.CanRollback);
    }

    [Fact]
    public void Apply_changes_only_differences_and_rollback_restores_user_and_predefined_values()
    {
        var store = new MemoryDriverStore();
        var p = store.Add("Cyberpunk 2077", true, "cyberpunk2077.exe");
        p.PredefinedValues[C.PowerMode] = 1;
        p.UserValues[C.TextureQuality] = 10;
        var tuner = Tuner();

        var change = tuner.Apply(store, Exe, "Cyberpunk 2077",
            new Dictionary<uint, uint?> { [C.FrameRateLimit] = 141, [C.PowerMode] = 5, [C.TextureQuality] = 0xFFFFFFF6, [C.VSync] = 0x60925292 }, Now);

        Assert.NotNull(change);
        Assert.False(change.CreatedProfile);
        Assert.Equal(3, change.Settings.Count); // V-Sync is already "application-controlled" by default: not written
        Assert.Equal(141u, p.UserValues[C.FrameRateLimit]);
        Assert.Equal(1, store.Saves);
        Assert.True(tuner.Read(store, Exe).CanRollback);
        Assert.True(tuner.Read(store, Exe).Settings.Single(x => x.Id == C.FrameRateLimit).ChangedBy50cal);

        var restored = tuner.Rollback(store, Exe);

        Assert.Equal(3, restored);
        Assert.False(p.UserValues.ContainsKey(C.FrameRateLimit));
        Assert.False(p.UserValues.ContainsKey(C.PowerMode)); // back to NVIDIA's predefined 1
        Assert.Equal(1u, store.GetSetting(store.FindProfile(Exe)!, C.PowerMode)!.Value);
        Assert.Equal(10u, p.UserValues[C.TextureQuality]);
        Assert.False(tuner.Read(store, Exe).CanRollback);
        Assert.Equal(0, Tuner().Rollback(store, Exe)); // journal on disk agrees
    }

    [Fact]
    public void Apply_creates_a_profile_when_the_exe_has_none_and_rollback_deletes_it()
    {
        var store = new MemoryDriverStore();
        var tuner = Tuner();

        var change = tuner.Apply(store, @"D:\Games\Indie\indie.exe", "Indie Game", new Dictionary<uint, uint?> { [C.FrameRateLimit] = 60 }, Now);

        Assert.True(change!.CreatedProfile);
        var p = Assert.Single(store.Profiles.Values);
        Assert.Equal("50cal - Indie Game", p.Name);
        Assert.Equal(["indie.exe"], p.Apps);

        tuner.Rollback(store, @"D:\Games\Indie\indie.exe");
        Assert.Empty(store.Profiles);
    }

    [Fact]
    public void Existing_50cal_profile_is_reused_instead_of_failing()
    {
        var store = new MemoryDriverStore();
        store.Add("50cal - Indie Game", false, "other.exe");
        var change = Tuner().Apply(store, @"D:\Indie\indie.exe", "Indie Game", new Dictionary<uint, uint?> { [C.FrameRateLimit] = 60 }, Now);
        Assert.False(change!.CreatedProfile);
        Assert.Contains("indie.exe", store.Profiles.Values.Single().Apps);
    }

    [Fact]
    public void Dlss_settings_switch_their_override_on()
    {
        var store = new MemoryDriverStore();
        var p = store.Add("G", false, "g.exe");

        var change = Tuner().Apply(store, "g.exe", "G", new Dictionary<uint, uint?> { [C.DlssSrPreset] = 0x00FFFFFF, [C.DlssMultiFrame] = 3 }, Now);

        Assert.Equal(0x00FFFFFFu, p.UserValues[C.DlssSrPreset]);
        Assert.Equal(1u, p.UserValues[C.DlssSrOverride]);
        Assert.Equal(1u, p.UserValues[C.DlssFgOverride]);
        Assert.Equal(4, change!.Settings.Count);
    }

    [Fact]
    public void Null_removes_the_own_value_and_nothing_to_do_returns_null()
    {
        var store = new MemoryDriverStore();
        var p = store.Add("G", false, "g.exe");
        p.UserValues[C.FrameRateLimit] = 90;
        var tuner = Tuner();

        Assert.NotNull(tuner.Apply(store, "g.exe", "G", new Dictionary<uint, uint?> { [C.FrameRateLimit] = null }, Now));
        Assert.Empty(p.UserValues);
        Assert.Null(tuner.Apply(store, "g.exe", "G", new Dictionary<uint, uint?> { [C.FrameRateLimit] = null }, Now));

        // Rollback puts the user's own 90 back.
        tuner.Rollback(store, "g.exe");
        Assert.Equal(90u, p.UserValues[C.FrameRateLimit]);
    }

    [Theory]
    [InlineData(0x12345678u, 1u)]          // not in the catalog
    [InlineData(C.VSync, 0x11111111u)]    // value not in the list
    [InlineData(C.FrameRateLimit, 5000u)] // above the driver's 1023 limit
    public void Settings_and_values_outside_the_catalog_are_refused(uint id, uint value)
    {
        var store = new MemoryDriverStore();
        store.Add("G", false, "g.exe");
        Assert.Throws<ArgumentException>(() => Tuner().Apply(store, "g.exe", "G", new Dictionary<uint, uint?> { [id] = value }, Now));
        Assert.Equal(0, store.Saves);
    }

    [Fact]
    public void Odd_frame_limits_are_allowed_like_in_nvidia_app()
    {
        Assert.True(C.IsAllowed(C.FrameRateLimit, 87));
        Assert.False(C.IsAllowed(C.PowerMode, 2));
    }

    [Fact]
    public void Describe_lists_only_non_default_settings_in_english()
    {
        var store = new MemoryDriverStore();
        var p = store.Add("G", true, "g.exe");
        p.PredefinedValues[C.PowerMode] = 1;
        var tuner = Tuner();
        tuner.Apply(store, "g.exe", "G", new Dictionary<uint, uint?> { [C.FrameRateLimit] = 141 }, Now);

        var (profile, settings) = DriverTuner.Describe(tuner.Read(store, "g.exe"));

        Assert.Equal("G", profile);
        Assert.Equal(2, settings.Count);
        Assert.Contains(settings, s => s.Name == "Max frame rate" && s.Value == "141 FPS (game profile, set by 50cal)");
        Assert.Contains(settings, s => s.Name == "Power management mode" && s.Value.StartsWith("Prefer maximum performance"));
    }

    [Fact]
    public void Handler_reports_errors_with_codes_and_never_throws()
    {
        var tuner = Tuner();
        var noNvidia = new TuningHandler(tuner, () => throw new DriverException("nvapi64.dll not found", -2));
        Assert.Equal("no-nvidia", noNvidia.Handle(new TuningRequest { Exe = "g.exe" }).ErrorCode);

        var store = new MemoryDriverStore { FailSave = true };
        store.Add("G", false, "g.exe");
        var handler = new TuningHandler(tuner, () => store, () => Now);
        Assert.Equal("invalid", handler.Handle(new TuningRequest { Exe = "notanexe" }).ErrorCode);
        Assert.Equal("invalid", handler.Handle(new TuningRequest { Exe = "g.exe", Op = "format-c" }).ErrorCode);
        var failed = handler.Handle(new TuningRequest { Op = TuningProtocol.Apply, Exe = "g.exe", Settings = new() { [C.FrameRateLimit.ToString()] = 60 } });
        Assert.Equal("failed", failed.ErrorCode);
        Assert.Contains("administrator", failed.Error);
        Assert.Empty(tuner.Journal.Entries); // nothing journaled when the driver refused to save

        store.Profiles.Values.Single().UserValues.Clear(); // a new NVAPI session would not see the unsaved change
        store.FailSave = false;
        var ok = handler.Handle(new TuningRequest { Op = TuningProtocol.Apply, Exe = "g.exe", Settings = new() { [C.FrameRateLimit.ToString()] = 60 } });
        Assert.True(ok.Ok);
        Assert.Equal(1, ok.Changed);
        Assert.Equal(60u, ok.State!.Settings.Single(s => s.Id == C.FrameRateLimit).Value);
    }

    [Fact]
    public void Journal_survives_a_broken_file()
    {
        File.WriteAllText(_t.Path("journal.json"), "{ broken");
        var j = new TuningJournal(_t.Path("journal.json"));
        Assert.Empty(j.Entries);
        Assert.True(File.Exists(_t.Path("journal.json.broken")));
    }

    [Fact]
    public void Nvapi_struct_sizes_match_nvapi_h()
    {
        // NVDRS_SETTING_V1 = 12328 bytes → NVDRS_SETTING_VER 0x13028; NVDRS_PROFILE_V1 0x11014; NVDRS_APPLICATION_V4 0x4500C.
        Assert.Equal([12328, 0x13028, 4116, 0x11014, 20492, 0x4500C, 8224], NvidiaDriverStore.LayoutForTests);
    }

    [Fact]
    public void Catalog_ids_are_unique_and_defaults_are_options()
    {
        var all = C.All.Concat(C.Dependencies).ToList();
        Assert.Equal(all.Count, all.Select(d => d.Id).Distinct().Count());
        Assert.All(all, d => Assert.NotNull(d.Option(d.Default)));
        Assert.All(C.All, d => Assert.False(string.IsNullOrWhiteSpace(d.HintRu)));
    }
}
