using DesktopOrganizer.Core.Desktop;
using DesktopOrganizer.Infrastructure.Interop;
using DesktopOrganizer.Infrastructure.Storage;
using Microsoft.Extensions.Logging.Abstractions;

namespace DesktopOrganizer.Tests;

public sealed class MaintenanceTests
{
    [Fact]
    public void InstallerAndMaintenanceProcessUseTheSameGateAndExplicitAcknowledgement()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "DesktopOrganizer.sln"))) root = root.Parent;
        var script = File.ReadAllText(Path.Combine(root!.FullName, "installer", "DesktopOrganizer.iss"));
        Assert.Contains($"GateName = '{DesktopSession.MaintenanceGate}'", script);
        Assert.Contains("--PrepareForMaintenance=true --Quiet=true", script);
        Assert.Contains($"{(int)MaintenanceResult.Ready}: Result := '';", script);
        Assert.NotEqual(0, (int)MaintenanceResult.Ready);
        foreach (var result in Enum.GetValues<MaintenanceResult>().Where(r => r != MaintenanceResult.Ready))
            Assert.Contains($"{(int)result}: Result := CustomMessage('{result}')", script);
        Assert.Contains("CloseApplications=no", script);
        Assert.Contains("RestartApplications=no", script);
        Assert.Contains("UninstallLogMode=overwrite", script);
        Assert.Contains("WaitForUpdatingProcess", script);
        Assert.Contains("ShouldRelaunchAfterUpdate", script);
        Assert.Contains("{param:WAITPID|0}", script);
        Assert.Contains("{param:RELAUNCH|0}", script);
        Assert.DoesNotContain("uninsdeletevalue", script, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SessionGateExcludesConcurrentStartsAndRequiresInstaller()
    {
        var name = @"Local\DesktopOrganizer.Tests." + Guid.NewGuid().ToString("N");
        Mutex? Try(bool maintenance) => DesktopSession.TryAcquire(name, name + ".old", name + ".installer", maintenance);
        Assert.Null(Try(true));
        using (var running = Try(false))
        {
            Assert.NotNull(running);
            using var setup = new Mutex(false, name + ".installer");
            Assert.Null(Try(true));
        }
        using (var setup = new Mutex(false, name + ".installer"))
        {
            Assert.Null(Try(false));
            using (var helper = Try(true))
            {
                Assert.NotNull(helper);
                Assert.Null(Try(true));
            }
            Assert.Null(Try(false));
        }
        using var restarted = Try(false);
        Assert.NotNull(restarted);
    }

    [Fact]
    public void PreviousViewIsRetainedUntilConfirmedGone()
    {
        using var root = new TestDirectory();
        var path = Path.Combine(root.DirectoryPath, "shell-view.json");
        var original = new ViewGeneration(1, 200, 300, 400);
        var replacement = original with { List = 500 };
        new ShellViewLease(path, original).DisableGrid(4, () => { });
        Assert.Throws<IOException>(() => new ShellViewLease(path, replacement, _ => false));
        Assert.True(new ShellViewLease(path, original).Grid);
        Assert.False(new ShellViewLease(path, replacement, owner => owner == original).Grid);
        Assert.False(File.Exists(path));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RecoveryKeepsVisiblePositionsAndRequiresReadback(bool accepted)
    {
        using var root = new TestDirectory();
        var store = new JsonIconRecoveryStore(root.DirectoryPath, NullLogger<JsonIconRecoveryStore>.Instance);
        store.Save([new("visible", new(100, 100)), new("parked", new(200, 100))]);
        var icons = new Desktop(accepted);
        var result = await DesktopMaintenance.ReturnParkedAsync(store, icons, Monitors, TestContext.Current.CancellationToken);
        Assert.Equal(accepted, result);
        Assert.Equal("parked", Assert.Single(icons.Moved).StableId);
        if (accepted) Assert.Empty(store.Load());
        else
        {
            Assert.Equal("parked", Assert.Single(store.Load()).StableId);
            Assert.True(await DesktopMaintenance.ReturnParkedAsync(store, new Desktop(true), Monitors, TestContext.Current.CancellationToken));
            Assert.Empty(store.Load());
        }
    }

    [Fact]
    public async Task IncompleteSnapshotDoesNotMoveOrForgetPendingItems()
    {
        using var root = new TestDirectory();
        var store = new JsonIconRecoveryStore(root.DirectoryPath, NullLogger<JsonIconRecoveryStore>.Instance);
        store.Save([new("parked", new(200, 100))]);
        var icons = new Desktop(true, "partial");
        Assert.False(await DesktopMaintenance.ReturnParkedAsync(store, icons, Monitors, TestContext.Current.CancellationToken));
        Assert.Empty(icons.Moved);
        Assert.Equal("parked", Assert.Single(store.Load()).StableId);
    }

    private static IReadOnlyList<DesktopArea> Monitors() => [new(-500, 0, 1000, 500)];

    private sealed class Desktop(bool accepted, string? error = null) : IDesktopIconService, IDesktopDropPositioner
    {
        public IReadOnlyList<DesktopIconTarget> Moved { get; private set; } = [];
        private static DesktopIcon Icon(int index, string id, DesktopPoint point) =>
            new(index, id, id, point, point, new(point.X, point.Y, 80, 90));

        public Task<DesktopIconSnapshot> ReadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new DesktopIconSnapshot(true, true,
                [Icon(0, "visible", new(-200, 100)), Icon(1, "parked", accepted && Moved.Count != 0
                    ? Moved.Single().Position : new(5000, 100))], IconGridMetrics.Default, error));

        public Task PositionDropAsync(IReadOnlyList<DesktopIconTarget> targets, CancellationToken cancellationToken = default)
        {
            Moved = targets;
            return Task.CompletedTask;
        }

        public Task PositionAsync(IReadOnlyList<DesktopIconTarget> targets, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
