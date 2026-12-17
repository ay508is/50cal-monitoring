using Avalonia.Headless.XUnit;
using FiftyCal.Dashboard.ViewModels;
using FiftyCal.Sessions;

namespace FiftyCal.Dashboard.Tests;

public sealed class SessionsPageTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bullet-sessions-" + Guid.NewGuid().ToString("N"));

    [AvaloniaFact]
    public void Newest_session_is_selected_with_findings_and_comparison()
    {
        DemoSessions.Write(_dir);
        var vm = new SessionsViewModel(new Services.SessionScanner([_dir]), _ => { });
        vm.Apply(vm.Scanner.Scan());

        Assert.Equal(6, vm.Items.Count);
        Assert.Equal(["Все игры", "Cyberpunk2077.exe", "eldenring.exe"], vm.Games);
        var s = vm.Selected!.Session;
        Assert.Equal("Cyberpunk2077.exe", s.Game);
        Assert.Contains(s.Findings, f => f.Code == "cpu-thermal-throttling");
        Assert.Contains(s.Findings, f => f.Code == "slower-than-before");
        Assert.Contains(s.Findings, f => f.Code == "vram-full");
        Assert.Equal(3, s.Comparison!.PreviousRuns);
        Assert.True(vm.HasComparison);
        Assert.Equal(6, vm.Tiles.Count);
        Assert.StartsWith("−", vm.Items[0].DeltaText);

        Assert.Equal(4, vm.RunHistory.Count);
        Assert.True(vm.RunHistory[^1].Selected);
        Assert.True(vm.RunHistory[^1].Changed);
        Assert.Contains("566.14 (2024-12-10) → 572.16", Assert.Single(vm.RunChanges));
        Assert.True(vm.HasPacing);
        Assert.Contains("упор в видеокарту", vm.PacingText);
        Assert.Contains("экран 165 Гц, V-Sync выкл.", vm.PacingText);

        Assert.Contains(vm.Items, i => i.Session.EndedBadly && i.StatusText == "оборвалась");

        vm.SelectedGame = "eldenring.exe";
        Assert.Equal(2, vm.Items.Count);
        Assert.All(vm.Items, i => Assert.Equal("eldenring.exe", i.Session.Game));

        // Пример отчёта для PR/документации.
        if (Environment.GetEnvironmentVariable("BULLET_SCREENSHOTS") is { } outDir)
        {
            Directory.CreateDirectory(outDir);
            File.WriteAllText(Path.Combine(outDir, "game-session-sample.md"), SessionMarkdown.Render(s));
        }
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }
}
