using FiftyCal.Games.Library;
using FiftyCal.Games.Settings;

namespace FiftyCal.Games.Tests;

public class SettingsTests
{
    [Fact]
    public void Ini_last_value_wins_and_sections_are_separate()
    {
        var ini = IniFile.Parse("""
            ; comment
            [ScalabilityGroups]
            sg.ShadowQuality=3
            sg.ShadowQuality=1
            [/Script/Engine.GameUserSettings]
            bUseVSync=False
            +Paths=a
            """);
        Assert.Equal("1", ini.Get("ScalabilityGroups", "sg.ShadowQuality"));
        Assert.Equal("False", ini.Get(null, "bUseVSync"));
        Assert.Null(ini.Get("ScalabilityGroups", "bUseVSync"));
        Assert.Equal("a", ini.Get(null, "Paths"));
    }

    [Fact]
    public void Unreal_settings_are_read_from_the_newest_config_and_the_user_name_is_hidden()
    {
        using var t = new TempDir();
        var exe = t.Make(@"Games\Stalker2\Stalker2\Binaries\Win64\Stalker2-Win64-Shipping.exe", size: 10);
        var user = new UserProfile(t.Path("Users", "Artem"), "HKCU");
        var old = t.Make(@"Users\Artem\AppData\Local\Stalker2\Saved\Config\WindowsNoEditor\GameUserSettings.ini", "[ScalabilityGroups]\nsg.ShadowQuality=0\n");
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-30));
        t.Make(@"Users\Artem\AppData\Local\Stalker2\Saved\Config\Windows\GameUserSettings.ini", """
            [/Script/Stalker2.S2GameUserSettings]
            ResolutionSizeX=2560
            ResolutionSizeY=1440
            FullscreenMode=1
            bUseVSync=False
            FrameRateLimit=0.000000
            [ScalabilityGroups]
            sg.ResolutionQuality=67
            sg.ShadowQuality=3
            sg.TextureQuality=4
            """);
        t.Make(@"Users\Artem\AppData\Local\Stalker2\Saved\Config\Windows\Engine.ini", "[SystemSettings]\nr.Streaming.PoolSize=4096\n[Core.System]\nPaths=x\n");

        var g = GraphicsSettingsReader.Read(exe, null, [user], new MemoryRegistry());

        Assert.Equal(EngineDetector.Unreal, g.Engine);
        Assert.StartsWith("%USERPROFILE%", g.ConfigFile);
        Assert.DoesNotContain("Artem", g.ConfigFile);
        var map = g.Settings.ToDictionary(s => s.Name, s => s.Value);
        Assert.Equal("2560", map["Resolution width"]);
        Assert.Equal("1 (Borderless window)", map["Window mode"]);
        Assert.Equal("none", map["Frame rate limit"]);
        Assert.Equal("67", map["Resolution scale, %"]);
        Assert.Equal("3 (Epic)", map["Shadows"]);
        Assert.Equal("4 (Cinematic)", map["Textures"]);
        Assert.Equal("4096", map["Engine.ini r.Streaming.PoolSize"]);
        Assert.False(map.ContainsKey("Engine.ini Paths"));
    }

    [Fact]
    public void Unreal_without_config_explains_why()
    {
        using var t = new TempDir();
        var exe = t.Make(@"Games\G\G\Binaries\Win64\G-Win64-Shipping.exe", size: 10);
        var g = GraphicsSettingsReader.Read(exe, EngineDetector.Unreal, [new UserProfile(t.Path("U"), "HKCU")], new MemoryRegistry());
        Assert.Empty(g.Settings);
        Assert.Contains(g.Notes, n => n.Contains("GameUserSettings.ini"));
    }

    [Fact]
    public void Unity_player_prefs_are_read_from_the_users_registry_root()
    {
        using var t = new TempDir();
        var exe = t.Make(@"G\Game.exe", size: 10);
        t.Make(@"G\UnityPlayer.dll", size: 1);
        t.Make(@"G\Game_Data\app.info", "Studio\nGame");
        var reg = new MemoryRegistry()
            .Set(@"HKU\S-1-5-21-1\Software\Studio\Game", "Screenmanager Resolution Width_h182942802", 1920)
            .Set(@"HKU\S-1-5-21-1\Software\Studio\Game", "Screenmanager Fullscreen mode_h3630240806", 1)
            .Set(@"HKU\S-1-5-21-1\Software\Studio\Game", "UnityGraphicsQuality_h1669003810", 2)
            .Set(@"HKU\S-1-5-21-1\Software\Studio\Game", "SomeGameSetting_h1", 5);

        var g = GraphicsSettingsReader.Read(exe, null, [new UserProfile(t.Path("U"), @"HKU\S-1-5-21-1")], reg);

        Assert.Equal(EngineDetector.Unity, g.Engine);
        Assert.Equal(["Resolution width", "Window mode", "Quality level index"], g.Settings.Select(s => s.Name));
        Assert.Equal("1 (Borderless fullscreen)", g.Settings[1].Value);
        Assert.DoesNotContain("S-1-5-21-1", g.ConfigFile);
    }

    [Fact]
    public void Logged_on_users_come_from_hku_and_profile_list()
    {
        using var t = new TempDir();
        var profile = t.Dir("Users\\Artem");
        var reg = new MemoryRegistry()
            .Set(@"HKU\S-1-5-21-5-6-7-1001\Software", "x", 1)
            .Set(@"HKU\S-1-5-21-5-6-7-1001_Classes\x", "x", 1)
            .Set(@"HKU\S-1-5-18\Software", "x", 1)
            .Set(@"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\S-1-5-21-5-6-7-1001", "ProfileImagePath", profile);

        var u = Assert.Single(UserProfile.LoggedOn(reg));
        Assert.Equal(profile, u.ProfileDir);
        Assert.Equal(@"HKU\S-1-5-21-5-6-7-1001", u.RegistryRoot);
    }
}
