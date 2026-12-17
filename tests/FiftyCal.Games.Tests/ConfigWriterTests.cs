using System.Text;
using FiftyCal.Games.Settings;

namespace FiftyCal.Games.Tests;

public sealed class ConfigWriterTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);

    private const string Ini = "[/Script/Engine.GameUserSettings]\r\nbUseVSync=True\r\nResolutionSizeX=2560\r\n; comment\r\n\r\n[ScalabilityGroups]\r\nsg.ResolutionQuality=100.000000\r\nsg.ShadowQuality=3\r\nsg.EffectsQuality=3\r\n\r\n[/Script/Game.Other]\r\n+Array=1\r\n";

    [Fact]
    public void Writes_menu_keys_keeps_the_rest_and_backs_up_first()
    {
        using var t = new TempDir();
        var file = t.Make(@"Saved\Config\Windows\GameUserSettings.ini", Ini);
        var backups = new ConfigBackups(t.Path("backups"));

        var r = UnrealConfigWriter.Apply("Game", @"C:\G\Game.exe", file,
            [new("Shadows", "1 (Medium)"), new("V-Sync", "False"), new("Foliage", "0 (Low)"), new("Effects", "3 (Epic)"), new("Unknown thing", "1")],
            () => false, backups, T0);

        Assert.True(r.Ok, r.Error);
        Assert.Equal(["Shadows: 3 → 1", "V-Sync: True → False", "Foliage: — → 0"], r.Changed);
        Assert.Equal(["Unknown thing"], r.Skipped);
        var text = File.ReadAllText(file);
        Assert.Equal("[/Script/Engine.GameUserSettings]\r\nbUseVSync=False\r\nResolutionSizeX=2560\r\n; comment\r\n\r\n[ScalabilityGroups]\r\nsg.ResolutionQuality=100.000000\r\nsg.ShadowQuality=1\r\nsg.EffectsQuality=3\r\nsg.FoliageQuality=0\r\n\r\n[/Script/Game.Other]\r\n+Array=1\r\n", text);
        var b = Assert.Single(backups.List("Game"));
        Assert.Equal(Ini, File.ReadAllText(backups.CopyOf(b)));
        Assert.Equal(3, b.Changes.Count);

        var undo = UnrealConfigWriter.Restore(b, () => false, backups, T0.AddMinutes(5));
        Assert.True(undo.Ok, undo.Error);
        Assert.Equal(Ini, File.ReadAllText(file));
        var list = backups.List("Game");
        Assert.Equal(2, list.Count); // the state before the restore is kept too
        Assert.NotNull(list.Single(x => x.Id == b.Id).RestoredAt);
    }

    [Fact]
    public void Refuses_while_the_game_runs_on_read_only_files_and_damaged_backups()
    {
        using var t = new TempDir();
        var file = t.Make("GameUserSettings.ini", Ini);
        var backups = new ConfigBackups(t.Path("backups"));
        Assert.Equal("game-running", UnrealConfigWriter.Apply("G", "G.exe", file, [new("Shadows", "1")], () => true, backups, T0).ErrorCode);
        Assert.Equal("nothing-to-change", UnrealConfigWriter.Apply("G", "G.exe", file, [new("Shadows", "3 (Epic)")], () => false, backups, T0).ErrorCode);
        Assert.Empty(backups.List("G"));

        var ok = UnrealConfigWriter.Apply("G", "G.exe", file, [new("Shadows", "0")], () => false, backups, T0);
        var copy = backups.CopyOf(ok.Backup!);
        File.AppendAllText(copy, "tampered");
        Assert.Equal("damaged", UnrealConfigWriter.Restore(ok.Backup!, () => false, backups, T0).ErrorCode);

        File.SetAttributes(file, FileAttributes.ReadOnly);
        try
        {
            Assert.Equal("read-only", UnrealConfigWriter.Apply("G", "G.exe", file, [new("Shadows", "2")], () => false, backups, T0).ErrorCode);
        }
        finally { File.SetAttributes(file, FileAttributes.Normal); }
    }

    [Fact]
    public void Utf16_files_stay_utf16_and_missing_sections_are_added()
    {
        using var t = new TempDir();
        var file = t.Path("GameUserSettings.ini");
        File.WriteAllText(file, "[/Script/Engine.GameUserSettings]\nFrameRateLimit=0.000000\n", new UnicodeEncoding(false, true));
        var r = UnrealConfigWriter.Apply("G", "G.exe", file, [new("Frame rate limit", "141"), new("Textures", "2 (High)")], () => false, new ConfigBackups(t.Path("b")), T0);
        Assert.True(r.Ok, r.Error);
        var bytes = File.ReadAllBytes(file);
        Assert.Equal(0xFF, bytes[0]);
        Assert.Equal(0xFE, bytes[1]);
        Assert.Equal("[/Script/Engine.GameUserSettings]\nFrameRateLimit=141.000000\n\n[ScalabilityGroups]\nsg.TextureQuality=2\n", File.ReadAllText(file));
        var ini = IniFile.Parse(File.ReadAllText(file));
        Assert.Equal("2", ini.Get("ScalabilityGroups", "sg.TextureQuality"));
    }

    [Theory]
    [InlineData("sg.ShadowQuality", "1 (Medium)", "1")]
    [InlineData("sg.ShadowQuality", "7", null)]
    [InlineData("sg.ResolutionQuality", "75", "75.000000")]
    [InlineData("FrameRateLimit", "none", "0.000000")]
    [InlineData("bUseVSync", "yes", null)]
    [InlineData("FullscreenMode", "1 (Borderless window)", "1")]
    public void Shown_values_map_to_ini_values(string key, string shown, string? raw) => Assert.Equal(raw, UnrealConfigWriter.RawValue(key, shown));

    [Fact]
    public void A_game_specific_settings_section_is_used()
    {
        using var t = new TempDir();
        var file = t.Make("GameUserSettings.ini", "[/Script/Stalker2.S2GameUserSettings]\nbUseVSync=True\n[ScalabilityGroups]\nsg.ShadowQuality=3\n");
        var r = UnrealConfigWriter.Apply("G", "G.exe", file, [new("V-Sync", "False"), new("Frame rate limit", "60")], () => false, new ConfigBackups(t.Path("b")), T0);
        Assert.True(r.Ok, r.Error);
        Assert.Equal("[/Script/Stalker2.S2GameUserSettings]\nbUseVSync=False\nFrameRateLimit=60.000000\n[ScalabilityGroups]\nsg.ShadowQuality=3\n", File.ReadAllText(file));
    }
}
