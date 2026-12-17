using FiftyCal.Core.Games;
using FiftyCal.Games.Advisor;
using FiftyCal.Games.Driver;
using FiftyCal.Sessions;
using C = FiftyCal.Games.Driver.DriverSettingCatalog;

namespace FiftyCal.Games.Tests;

public class AdvisorTests : IDisposable
{
    private readonly TempDir _t = new();
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);
    private static readonly GameGoal Competitive = new(PlayStyle.Competitive, 144);
    private static readonly GameGoal Story = new(PlayStyle.Story, 60);

    public void Dispose() => _t.Dispose();

    private static GameGraphics Unreal(string shadows = "3 (Epic)", string vsync = "False") => new()
    {
        Engine = "Unreal",
        Settings =
        [
            new("V-Sync", vsync), new("View distance", "2 (High)"), new("Shadows", shadows), new("Global illumination", "2 (High)"),
            new("Reflections", "2 (High)"), new("Post-processing", "3 (Epic)"), new("Textures", "3 (Epic)"), new("Effects", "2 (High)"),
            new("Foliage", "2 (High)"), new("Anti-aliasing", "2 (High)"),
        ],
    };

    private static GameSession Run(double avg, double low, double gpuLoad, double minutes = 20, double stutters = 1, int daysAgo = 0,
        GameGraphics? graphics = null, double? maxFps = null, double? vramUsed = null, int hotSeconds = 0, string id = "s")
    {
        var start = Now.AddDays(-daysAgo).AddMinutes(-minutes);
        return new GameSession
        {
            Id = id + daysAgo, Game = "Stalker2-Win64-Shipping.exe", Start = start, End = start.AddMinutes(minutes), DurationSeconds = minutes * 60,
            EndReason = EndReasons.GameClosed,
            Frames = new FrameSummary { AvgFps = avg, Low1Fps = low, StuttersPerMinute = stutters, MaxFps1s = maxFps ?? avg * 1.4 },
            Hardware = new HardwareSummary
            {
                GpuLoad = new Stat(gpuLoad - 10, gpuLoad, 100, 100),
                VramUsedMb = vramUsed is null ? null : new Stat(1000, vramUsed.Value - 100, vramUsed.Value, 100), VramTotalMb = 8192,
                GpuHotSeconds = hotSeconds,
            },
            Graphics = graphics ?? Unreal(),
        };
    }

    [Fact]
    public void No_finished_sessions_gives_no_verdict()
    {
        Assert.Null(GraphicsAdvisor.Analyze([], Story));
        Assert.Null(GraphicsAdvisor.Analyze([Run(60, 50, 99) with { EndReason = EndReasons.InProgress }], Story));
    }

    [Fact]
    public void Competitive_gpu_bound_lowers_heavy_effects_to_minimum_and_keeps_textures()
    {
        var v = GraphicsAdvisor.Analyze([Run(95, 70, 98)], Competitive)!;

        Assert.True(v.GpuBound);
        Assert.False(v.CpuBound);
        var shadows = v.Advice.Single(a => a.Setting == "Shadows");
        Assert.Equal(("3 (Epic)", "0 (Low)"), (shadows.Current, shadows.Suggested));
        Assert.Contains(v.Advice, a => a.Setting == "Post-processing" && a.Suggested == "0 (Low)");
        Assert.DoesNotContain(v.Advice, a => a.Setting == "Textures");
        Assert.Contains(v.Advice, a => a.DriverSettingId == C.DlssSrMode && a.DriverValue == 0);
        Assert.Contains("98%", v.Summary.Ru);
    }

    [Fact]
    public void Cpu_bound_lowers_cpu_settings_and_suggests_reflex_and_one_queued_frame()
    {
        var v = GraphicsAdvisor.Analyze([Run(110, 60, 55)], Competitive)!;

        Assert.True(v.CpuBound);
        Assert.Equal("1 (Medium)", v.Advice.Single(a => a.Setting == "View distance").Suggested);
        Assert.DoesNotContain(v.Advice, a => a.Setting == "Shadows");
        Assert.Contains(v.Advice, a => a.DriverSettingId == C.PreRenderLimit && a.DriverValue == 1);
        Assert.Contains(v.Advice, a => a.Area == AdviceArea.Info && a.Title.Ru.Contains("Reflex"));
    }

    [Fact]
    public void Competitive_turns_vsync_off()
    {
        var v = GraphicsAdvisor.Analyze([Run(95, 70, 98, graphics: Unreal(vsync: "True"))], Competitive)!;
        Assert.Equal(("True", "False"), v.Advice.Single(a => a.Setting == "V-Sync") is var a ? (a.Current, a.Suggested) : default);
    }

    [Fact]
    public void Story_below_target_and_gpu_bound_lowers_one_step_and_suggests_dlss_quality()
    {
        var v = GraphicsAdvisor.Analyze([Run(48, 38, 99)], Story)!;

        Assert.True(v.BelowTarget);
        Assert.Equal("2 (High)", v.Advice.Single(a => a.Setting == "Shadows").Suggested);
        Assert.Contains(v.Advice, a => a.DriverSettingId == C.DlssSrMode && a.DriverValue == 2);
        Assert.DoesNotContain(v.Advice, a => a.Setting == "Textures");
    }

    [Fact]
    public void Story_unstable_above_target_gets_frame_cap_that_the_game_can_hold()
    {
        // 90 average but 1% low 50: a 60 FPS cap feels smoother than jumping between 50 and 120.
        var v = GraphicsAdvisor.Analyze([Run(90, 50, 85)], Story)!;

        Assert.True(v.Unstable);
        var cap = v.Advice.Single(a => a.DriverSettingId == C.FrameRateLimit);
        Assert.Equal(60u, cap.DriverValue);
    }

    [Fact]
    public void Story_headroom_raises_quality()
    {
        var v = GraphicsAdvisor.Analyze([Run(120, 95, 60, maxFps: 180, graphics: Unreal(shadows: "2 (High)"))], Story)!;

        Assert.True(v.Headroom);
        Assert.Equal("3 (Epic)", v.Advice.Single(a => a.Setting == "Shadows").Suggested);
        Assert.Contains(v.Advice, a => a.DriverSettingId == C.DlssSrMode && a.DriverValue == 4);
    }

    [Fact]
    public void Full_vram_lowers_textures()
    {
        var v = GraphicsAdvisor.Analyze([Run(55, 30, 97, vramUsed: 8100, stutters: 25)], Story)!;
        Assert.True(v.VramFull);
        Assert.Equal("2 (High)", v.Advice.Single(a => a.Setting == "Textures").Suggested);
    }

    [Fact]
    public void Steady_capped_game_needs_no_changes()
    {
        var v = GraphicsAdvisor.Analyze([Run(60, 57, 70, maxFps: 61)], Story)!;

        Assert.True(v.Capped);
        Assert.DoesNotContain(v.Advice, a => a.Area != AdviceArea.Info);
        Assert.Contains(v.Advice, a => a.Title.Ru == "Менять ничего не нужно");
    }

    [Fact]
    public void Hot_session_suggests_frame_cap()
    {
        var v = GraphicsAdvisor.Analyze([Run(150, 110, 97, minutes: 20, hotSeconds: 600)], Competitive)!;
        Assert.True(v.Hot);
        Assert.Equal(141u, v.Advice.Single(a => a.DriverSettingId == C.FrameRateLimit).DriverValue);
    }

    [Fact]
    public void Older_sessions_with_other_settings_are_ignored()
    {
        var latest = Run(95, 70, 98, minutes: 10);
        var older = Run(40, 20, 99, minutes: 60, daysAgo: 2, graphics: Unreal(shadows: "4 (Cinematic)"));
        var same = Run(97, 72, 98, minutes: 10, daysAgo: 1);

        var v = GraphicsAdvisor.Analyze([older, latest, same], Competitive)!;

        Assert.Equal([latest.Id, same.Id], v.SessionIds);
        Assert.Equal(96, v.AvgFps);
    }

    [Fact]
    public void Driver_advice_already_applied_is_dropped()
    {
        var driver = new DriverProfileState
        {
            Exe = "stalker2-win64-shipping.exe",
            Settings = C.All.Select(d => new DriverSettingState { Id = d.Id, Value = d.Id == C.DlssSrMode ? 0u : 99u, Source = "profile" }).ToList(),
        };
        var v = GraphicsAdvisor.Analyze([Run(95, 70, 98)], Competitive, driver)!;
        Assert.DoesNotContain(v.Advice, a => a.DriverSettingId == C.DlssSrMode);
    }

    [Fact]
    public void Short_play_is_marked_as_approximate()
    {
        var v = GraphicsAdvisor.Analyze([Run(95, 70, 98, minutes: 1)], Competitive)!;
        Assert.Contains(v.Advice, a => a.Title.Ru == "Мало данных");
    }

    [Fact]
    public void Advice_text_exists_in_all_languages()
    {
        var v = GraphicsAdvisor.Analyze([Run(48, 38, 99)], Story)!;
        foreach (var a in v.Advice.Append(new Advice { Title = v.Summary, Why = v.Summary }))
        {
            Assert.False(string.IsNullOrWhiteSpace(a.Title.En));
            Assert.False(string.IsNullOrWhiteSpace(a.Title.Uk));
            Assert.DoesNotMatch("[а-яА-ЯёЁ]", a.Title.En + a.Why.En);
        }
    }

    [Fact]
    public void Goals_default_by_exe_and_persist()
    {
        var path = _t.Path("games.json");
        var goals = new GameGoals(path);
        Assert.Equal(PlayStyle.Competitive, goals.Get(@"C:\Games\Counter-Strike Global Offensive\game\bin\win64\cs2.exe").Style);
        Assert.Equal(new GameGoal(PlayStyle.Story, 60), goals.Get(@"C:\Games\Witcher 3\bin\x64_dx12\witcher3.exe"));

        goals.Set(@"D:\Witcher 3\witcher3.exe", new GameGoal(PlayStyle.Story, 75));

        Assert.Equal(75, new GameGoals(path).Get("witcher3.exe").TargetFps);
    }
}
