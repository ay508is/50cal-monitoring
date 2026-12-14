using FiftyCal.Core.Update;
using FiftyCal.Dashboard.ViewModels;

namespace FiftyCal.Dashboard.Tests;

public sealed class UpdateViewModelTests
{
    [Fact]
    public void Shows_ready_update_and_sends_install()
    {
        var sent = new List<string>();
        var vm = new UpdateViewModel(cmd => { sent.Add(cmd); return Task.FromResult("Устанавливаю 0.3.0"); });
        string? toast = null;
        vm.Notify = t => toast = t;

        vm.Apply(new UpdateStatus { State = UpdateState.Ready, CurrentVersion = "0.2.0", AvailableVersion = "0.3.0", AutoInstall = true });
        Assert.True(vm.HasUpdate);
        Assert.True(vm.CanInstall);
        Assert.Contains("0.3.0", vm.StatusText);
        Assert.Equal("Доступна версия 0.3.0", vm.BadgeText);

        vm.InstallCommand.Execute(null);
        Assert.Equal([UpdateProtocol.Install], sent);
        Assert.Equal("Устанавливаю 0.3.0", toast);
    }

    [Fact]
    public void Status_auto_install_does_not_echo_command()
    {
        var sent = new List<string>();
        var vm = new UpdateViewModel(cmd => { sent.Add(cmd); return Task.FromResult(UpdateProtocol.Ok); });
        vm.Apply(new UpdateStatus { State = UpdateState.UpToDate, CurrentVersion = "0.2.0", AutoInstall = false });
        Assert.False(vm.AutoInstall);
        Assert.Empty(sent);

        vm.AutoInstall = true;
        Assert.Equal([UpdateProtocol.AutoOn], sent);
    }

    [Fact]
    public void No_status_means_not_checked_yet()
    {
        var vm = new UpdateViewModel(_ => Task.FromResult(""));
        vm.Apply(null);
        Assert.False(vm.HasUpdate);
        Assert.False(vm.CanInstall);
        Assert.Contains("не проверяла", vm.StatusText);
    }
}
