using DesktopOrganizer.App.Desktop;
using DesktopOrganizer.App.ViewModels;
using DesktopOrganizer.Core.Desktop;
using DesktopOrganizer.Core.Storage;
using DesktopOrganizer.Infrastructure;
using DesktopOrganizer.Infrastructure.Interop;
using DesktopOrganizer.Infrastructure.Settings;
using Microsoft.Extensions.DependencyInjection;
using Product = DesktopOrganizer.App.App;

namespace DesktopOrganizer.Tests;

public sealed class DesktopIsolationTests
{
    [Fact]
    public void NoDesktopCannotResolveDesktopServicesOrChangeCopiedJournals()
    {
        using var root = new TestDirectory();
        var journals = new[] { "desktop-presentation.json", "hidden-icons.json", "parked-icons.json" }
            .Select(name => Path.Combine(root.DirectoryPath, name)).ToArray();
        foreach (var journal in journals) File.WriteAllText(journal, "sentinel");
        var services = new ServiceCollection();
        services.AddLogging();
        Product.RegisterServices(services, root.DirectoryPath, noDesktop: true);
        using (var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true }))
        {
            foreach (var type in new[] { typeof(DesktopIntegrationService), typeof(IDesktopIntegration),
                typeof(Win32DesktopHost), typeof(IDesktopIconService), typeof(IIconRecoveryStore),
                typeof(DesktopDiscovery), typeof(SharedShortcutMigration), typeof(IStartupRegistration),
                typeof(TrayApplicationService), typeof(WindowsTrayIcon) })
                Assert.Null(provider.GetService(type));
            var vm = provider.GetRequiredService<MainWindowViewModel>();
            vm.CreateCommand.Execute(null);
            vm.OpenRulesCommand.Execute(null);
            Assert.False(vm.ShowDesktopCommand.CanExecute(null));
            Assert.False(provider.GetRequiredService<SettingsViewModel>().CanChangeStartup);
            Assert.True(vm.FlushAppearanceChanges());
        }
        foreach (var journal in journals) Assert.Equal("sentinel", File.ReadAllText(journal));
    }

    [Fact]
    public void NoDesktopDefaultsToASeparateProfileAndRejectsProduction()
    {
        var production = Product.ResolveStorage(null, false);
        Assert.NotEqual(production, Product.ResolveStorage(null, true));
        Assert.NotEqual(Product.ResolveStorage(null, true), Product.ResolveStorage(null, true));
        Assert.Throws<ArgumentException>(() => Product.ResolveStorage(production + @"\.", true));
    }

    [Fact]
    public void DesktopOwnershipIsIndependentOfProfileAndRejectsLegacyMapping()
    {
        var name = @"Local\DesktopOrganizer.Tests." + Guid.NewGuid().ToString("N");
        var old = name + ".legacy";
        using (var first = DesktopSession.TryAcquire(name, old))
        {
            Assert.NotNull(first);
            Assert.Null(DesktopSession.TryAcquire(name, old));
        }
        using (var mapping = System.IO.MemoryMappedFiles.MemoryMappedFile.CreateNew(old, 4096))
        using (var view = mapping.CreateViewAccessor())
        {
            view.Write(0, 0x1234);
            Assert.Null(DesktopSession.TryAcquire(name, old));
            Assert.Equal(0x1234, view.ReadInt32(0));
        }
        using var second = DesktopSession.TryAcquire(name, old);
        Assert.NotNull(second);
    }

    [Fact]
    public void SmokeRequiresExplicitDisposableSession()
    {
        string[] args = ["--shell-hook-probe"];
        Assert.False(DesktopDiagnostics.AllowSmoke(ref args));
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public void IncompleteInventoryCannotReplaceGoodSnapshot(bool connected, int count)
    {
        using var root = new TestDirectory();
        var path = Path.Combine(root.DirectoryPath, "positions.json");
        var icon = new DesktopIcon(0, "test", "test", default, default, default);
        DesktopDiagnostics.SavePositions(path, new(true, true, [icon], default));
        var good = File.ReadAllBytes(path);
        Assert.Throws<InvalidDataException>(() => DesktopDiagnostics.SavePositions(path,
            new(connected, false, count == 0 ? [] : [icon], default, "partial")));
        Assert.Equal(good, File.ReadAllBytes(path));
    }
}
