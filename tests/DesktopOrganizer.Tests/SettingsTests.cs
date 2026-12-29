using DesktopOrganizer.App.ViewModels;
using DesktopOrganizer.Infrastructure.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace DesktopOrganizer.Tests;

public sealed class SettingsTests
{
    [Fact]
    public void ToggleWritesRealServiceAndRefreshReadsExternalChanges()
    {
        var registration = new FakeStartup();
        var vm = new SettingsViewModel(registration, NullLogger<SettingsViewModel>.Instance);
        Assert.False(vm.IsStartupEnabled);
        vm.IsStartupEnabled = true;
        Assert.True(registration.Enabled);
        Assert.True(vm.IsStartupEnabled);
        registration.Enabled = false;
        vm.RefreshCommand.Execute(null);
        Assert.False(vm.IsStartupEnabled);
        Assert.Equal(1, registration.Writes);
    }

    [Fact]
    public void FailedWriteKeepsPreviousStateAndReportsError()
    {
        var registration = new FakeStartup { FailWrite = true };
        var vm = new SettingsViewModel(registration, NullLogger<SettingsViewModel>.Instance);
        var notified = false;
        vm.PropertyChanged += (_, args) => notified |= args.PropertyName == nameof(vm.IsStartupEnabled);
        vm.IsStartupEnabled = true;
        Assert.False(vm.IsStartupEnabled);
        Assert.True(vm.HasError);
        Assert.DoesNotContain("write denied", vm.Error);
        Assert.True(notified);
        registration.FailWrite = false;
        vm.IsStartupEnabled = true;
        Assert.True(vm.IsStartupEnabled);
        Assert.False(vm.HasError);
    }

    [Fact]
    public void ReadFailureIsVisibleAndCanRecover()
    {
        var registration = new FakeStartup { FailRead = true };
        var vm = new SettingsViewModel(registration, NullLogger<SettingsViewModel>.Instance);
        Assert.True(vm.HasError);
        Assert.DoesNotContain("read denied", vm.Error);
        registration.FailRead = false;
        registration.Enabled = true;
        vm.Refresh();
        Assert.True(vm.IsStartupEnabled);
        Assert.False(vm.HasError);
    }

    [Fact]
    public void StartupCommandQuotesSpacesAndStartsInTray()
    {
        Assert.Equal("\"C:\\Program Files\\DesktopOrganizer\\DesktopOrganizer.App.exe\" --StartInTray=true",
            WindowsStartupRegistration.CreateCommand(@"C:\Program Files\DesktopOrganizer\DesktopOrganizer.App.exe"));
    }

    [Theory]
    [InlineData("relative.exe")]
    [InlineData("C:\\app.dll")]
    [InlineData("C:\\bad\"name.exe")]
    [InlineData("C:\\bad\nname.exe")]
    public void UnsafeStartupCommandsAreRejected(string path) =>
        Assert.Throws<ArgumentException>(() => WindowsStartupRegistration.CreateCommand(path));

    [Fact]
    public void OverlongRunCommandIsRejected() => Assert.Throws<ArgumentException>(() =>
        WindowsStartupRegistration.CreateCommand("C:\\" + new string('a', 250) + ".exe"));

    [Fact]
    public void LongPortablePathDisablesOnlyStartup()
    {
        var registration = new WindowsStartupRegistration(@"C:\" + new string('a', 250) + ".exe",
            NullLogger<WindowsStartupRegistration>.Instance);
        var vm = new SettingsViewModel(registration, NullLogger<SettingsViewModel>.Instance);
        Assert.True(vm.HasError);
        Assert.False(vm.CanChangeStartup);
        Assert.False(vm.IsStartupEnabled);
    }

    [Fact]
    public void OtherInstallationNeedsExplicitRebindAndCannotBeDeleted()
    {
        using var root = new TestDirectory();
        var copy = Path.Combine(root.DirectoryPath, "DesktopOrganizer.App.exe");
        var other = WindowsStartupRegistration.CreateCommand(copy);
        var ours = WindowsStartupRegistration.CreateCommand(Path.Combine(root.DirectoryPath, "A B", "DesktopOrganizer.App.exe"));
        Assert.Equal(WindowsStartupRegistration.Owner.Absent, WindowsStartupRegistration.Identify(null, ours));
        Assert.True(WindowsStartupRegistration.AllowChange(true, null, ours, null));
        Assert.True(WindowsStartupRegistration.AllowChange(false, ours.ToUpperInvariant(), ours, null));
        Assert.Equal(WindowsStartupRegistration.Owner.Stale, WindowsStartupRegistration.Identify(other, ours));
        Assert.False(WindowsStartupRegistration.AllowChange(true, other, ours, null));
        Assert.True(WindowsStartupRegistration.AllowChange(true, other, ours, stale => stale));
        File.WriteAllText(copy, "");
        Assert.Equal(WindowsStartupRegistration.Owner.Other, WindowsStartupRegistration.Identify(other, ours));
        Assert.False(WindowsStartupRegistration.AllowChange(false, other, ours, _ => true));
        Assert.False(WindowsStartupRegistration.AllowChange(true, other, ours, _ => false));
        Assert.True(WindowsStartupRegistration.AllowChange(true, other, ours, stale => !stale));
        Assert.False(WindowsStartupRegistration.AllowChange(false, ours + " --Extra", ours, null));
    }

    private sealed class FakeStartup : IStartupRegistration
    {
        public bool Enabled, FailWrite, FailRead;
        public int Writes;
        public bool IsEnabled() => FailRead ? throw new IOException("read denied") : Enabled;
        public void SetEnabled(bool enabled)
        {
            if (FailWrite) throw new IOException("write denied");
            Enabled = enabled; Writes++;
        }
    }
}
