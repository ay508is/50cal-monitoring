using Avalonia.Headless.XUnit;
using C = FiftyCal.Games.Driver.DriverSettingCatalog;

namespace FiftyCal.Dashboard.Tests;

public sealed class GamesPageTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bullet-games-" + Guid.NewGuid().ToString("N"));

    [AvaloniaFact]
    public void Scan_select_apply_and_roll_back()
    {
        var sessions = Path.Combine(_dir, "sessions");
        DemoSessions.Write(sessions);
        var toasts = new List<string>();
        var (vm, driver) = DemoGames.Create(_dir, sessions, toasts);

        vm.EnsureScanned();
        DemoGames.Pump(() => vm.HasGames && vm.HasSelection);

        Assert.Equal(7, vm.Items.Count);
        // Игры, в которые играли, наверху, с FPS последнего запуска.
        Assert.Equal("Cyberpunk 2077", vm.Items[0].Name);
        Assert.EndsWith("FPS", vm.Items[0].FpsText);
        Assert.StartsWith("Найдено игр: 7 (Steam 3", vm.Status);

        vm.Filter = "stalker";
        var stalker = Assert.Single(vm.Items);
        vm.Selected = stalker;
        DemoGames.Pump(() => vm.DriverRows.Count > 0 && vm.HasSettings);

        Assert.Contains(vm.SettingRows, r => r.Name == "Тени" && r.Value == "3 (Epic)");
        // Совместимость и кэш шейдеров: кэш NVIDIA у предела 4 ГБ, очистка в два нажатия.
        DemoGames.Pump(() => vm.HasCompat);
        Assert.Equal("Внимание", vm.CompatRows[0].LevelText);
        Assert.StartsWith("Кэш шейдеров NVIDIA занимает 3.8 ГБ", vm.CompatRows[0].Text);
        Assert.Contains("NVIDIA DirectX: 3.8 ГБ", vm.ShaderCacheText);
        Assert.Equal("Очистить кэш шейдеров (4126 МБ)", vm.ClearShaderCacheLabel);
        vm.ClearShaderCacheCommand.Execute(null);
        Assert.Equal("Точно очистить? Нажмите ещё раз", vm.ClearShaderCacheLabel);
        vm.ClearShaderCacheCommand.Execute(null);
        Assert.Contains(toasts, x => x.StartsWith("Кэш шейдеров очищен: освобождено 4126 МБ"));
        Assert.True(vm.HasConfigFile);
        Assert.Contains("S.T.A.L.K.E.R. 2", vm.DriverProfileText);
        Assert.True(vm.CanRollback);
        var fps = vm.DriverRows.Single(r => r.Def.Id == C.FrameRateLimit);
        Assert.Equal("141 FPS", fps.Selected!.Label);
        Assert.Equal("изменено 50cal", fps.SourceText);
        Assert.False(vm.HasPendingChanges);

        // Пользователь выбирает «Макс. производительность» и лимит 117: применяем через службу (здесь — в памяти).
        vm.DriverRows.Single(r => r.Def.Id == C.PowerMode).Selected = vm.DriverRows.Single(r => r.Def.Id == C.PowerMode).Options.Single(o => o.Value == 1);
        fps.Selected = fps.Options.Single(o => o.Value == 117);
        Assert.True(vm.HasPendingChanges);
        Assert.Equal("будет изменено", fps.SourceText);
        var t = vm.ApplyAsync();
        DemoGames.Pump(() => t.IsCompleted);

        var p = driver.Profiles.Values.Single(x => x.Name.StartsWith("S.T.A.L.K.E.R."));
        Assert.Equal(117u, p.UserValues[C.FrameRateLimit]);
        Assert.Equal(1u, p.UserValues[C.PowerMode]);
        Assert.Contains(toasts, x => x.StartsWith("Профиль драйвера сохранён: изменено настроек 2"));
        Assert.False(vm.HasPendingChanges);

        // «Откатить» убирает всё, что делал 50cal, включая изменения двухдневной давности.
        t = vm.RollbackAsync();
        DemoGames.Pump(() => t.IsCompleted);
        Assert.Empty(p.UserValues);
        Assert.False(vm.CanRollback);
        Assert.Equal("Выкл.", vm.DriverRows.Single(r => r.Def.Id == C.FrameRateLimit).Selected!.Label);

        var md = vm.Markdown();
        Assert.Contains("# 50cal game settings: S.T.A.L.K.E.R. 2", md);
        Assert.Contains("| Shadows | 3 (Epic) |", md);
    }

    [AvaloniaFact]
    public void Advisor_reads_sessions_and_prepares_driver_advice()
    {
        var sessions = Path.Combine(_dir, "sessions");
        DemoSessions.Write(sessions);
        var toasts = new List<string>();
        var (vm, _) = DemoGames.Create(_dir, sessions, toasts);
        vm.EnsureScanned();
        DemoGames.Pump(() => vm.HasGames && vm.HasSelection);

        vm.Selected = vm.Items.Single(i => i.Name.StartsWith("S.T.A.L.K.E.R."));
        DemoGames.Pump(() => vm.DriverRows.Count > 0 && vm.HasVerdict);

        // Сюжетная игра по умолчанию: цель 60, а в логах 49-51 FPS при загрузке видеокарты 98%.
        Assert.Equal(1, vm.StyleIndex);
        Assert.Equal(60, vm.TargetFps);
        Assert.Contains("Упор в видеокарту", vm.AdvisorSummary);
        Assert.Contains(vm.AdviceRows, r => r.Advice.Setting == "Shadows" && r.Advice.Current == "3 (Epic)" && r.Advice.Suggested == "2 (High)");
        Assert.DoesNotContain(vm.AdviceRows, r => r.Advice.Setting == "Textures");
        Assert.True(vm.HasDriverAdvice);
        var ab = Assert.Single(vm.ImpactRows);
        Assert.Equal("Тени: 3 (Epic) → 1 (Medium)", ab.Changes);
        Assert.Equal("FPS 50 → 59 (+16.3%)", ab.FpsText);
        Assert.StartsWith("Замеров: 2.", vm.BenchmarkNote);

        vm.PrepareDriverAdviceCommand.Execute(null);
        Assert.Equal(2u, vm.DriverRows.Single(r => r.Def.Id == C.DlssSrMode).Selected!.Value);
        Assert.True(vm.HasPendingChanges);
        Assert.Contains(toasts, t => t.StartsWith("Подставлено советов: 1"));

        // Соревновательный режим: цель 144 и всё тяжёлое на минимум.
        vm.StyleIndex = 0;
        Assert.Equal(144, vm.TargetFps);
        Assert.Contains(vm.AdviceRows, r => r.Advice.Setting == "Shadows" && r.Advice.Suggested == "0 (Low)");
        Assert.Contains("## 50cal advisor", vm.Markdown());
        Assert.Equal(PlayStyleCompetitive(), new FiftyCal.Games.Advisor.GameGoals(Path.Combine(_dir, "games.json")).Get("stalker2-win64-shipping.exe").Style);
    }

    [AvaloniaFact]
    public void Game_advice_is_written_to_the_unreal_config_and_can_be_restored()
    {
        var sessions = Path.Combine(_dir, "sessions");
        DemoSessions.Write(sessions);
        var toasts = new List<string>();
        var (vm, _) = DemoGames.Create(_dir, sessions, toasts);
        vm.EnsureScanned();
        DemoGames.Pump(() => vm.HasGames && vm.HasSelection);
        vm.Selected = vm.Items.Single(i => i.Name.StartsWith("S.T.A.L.K.E.R."));
        DemoGames.Pump(() => vm.DriverRows.Count > 0 && vm.HasVerdict);

        Assert.True(vm.HasWritableAdvice);
        Assert.Contains(vm.AdviceRows, r => r.Writable && r.Advice.Setting == "Shadows" && r.AreaText.Contains("Записать"));
        var ini = vm.ConfigPath!;
        var before = File.ReadAllText(ini);
        vm.WriteGameAdviceCommand.Execute(null);
        Assert.Contains(toasts, t => t.StartsWith("Записано в файл настроек игры: Shadows: 3 → 2"));
        Assert.Contains("sg.ShadowQuality=2", File.ReadAllText(ini));
        DemoGames.Pump(() => vm.HasConfigBackups && vm.SettingRows.Any(r => r.Value == "2 (High)" && r.Name == "Тени"));
        var row = Assert.Single(vm.ConfigBackupRows);
        Assert.Contains("Shadows: 3 → 2", row.Changes);
        Assert.DoesNotContain(vm.AdviceRows, r => r.Advice.Setting == "Shadows" && r.Advice.Suggested == "2 (High)");

        row.RestoreCommand.Execute(null);
        Assert.Equal(before, File.ReadAllText(ini));
        DemoGames.Pump(() => vm.ConfigBackupRows.Count == 2);
        Assert.Contains(vm.ConfigBackupRows, r => r.RestoredText.StartsWith("возвращена"));
    }

    [AvaloniaFact]
    public void Config_is_not_written_while_the_game_runs()
    {
        var sessions = Path.Combine(_dir, "sessions");
        DemoSessions.Write(sessions);
        var toasts = new List<string>();
        var (vm, _) = DemoGames.Create(_dir, sessions, toasts, running: true);
        vm.EnsureScanned();
        DemoGames.Pump(() => vm.HasGames && vm.HasSelection);
        vm.Selected = vm.Items.Single(i => i.Name.StartsWith("S.T.A.L.K.E.R."));
        DemoGames.Pump(() => vm.DriverRows.Count > 0 && vm.HasVerdict);
        var before = File.ReadAllText(vm.ConfigPath!);
        vm.WriteGameAdviceCommand.Execute(null);
        Assert.Equal(before, File.ReadAllText(vm.ConfigPath!));
        Assert.Contains(toasts, t => t.StartsWith("Игра запущена: закройте её"));
        Assert.False(vm.HasConfigBackups);
    }

    private static FiftyCal.Games.Advisor.PlayStyle PlayStyleCompetitive() => FiftyCal.Games.Advisor.PlayStyle.Competitive;

    [AvaloniaFact]
    public void Service_errors_are_explained()
    {
        Assert.Contains("NVIDIA", ViewModels.GamesViewModel.ErrorText(new() { ErrorCode = "no-nvidia" }));
        Assert.Contains("FiftyCal Monitor", ViewModels.GamesViewModel.ErrorText(new() { ErrorCode = "service-unavailable" }));
        Assert.EndsWith("boom", ViewModels.GamesViewModel.ErrorText(new() { ErrorCode = "failed", Error = "boom" }));
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }
}
