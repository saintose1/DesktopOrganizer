using DesktopOrganizer.App.Desktop;
using DesktopOrganizer.Infrastructure.Interop;

namespace DesktopOrganizer.Tests;

public sealed class ShellViewLeaseTests
{
    private static readonly ViewGeneration Owner = new(1, 200, 300, 400);

    [Fact]
    public void ReopenOnlyRestoresSameViewAndOriginallyEnabledGrid()
    {
        using var root = new TestDirectory();
        var path = Path.Combine(root.DirectoryPath, "shell-view.json");
        var lease = new ShellViewLease(path, Owner);
        lease.DisableGrid(0, () => Assert.Fail("User disabled grid"));
        Assert.False(File.Exists(path));
        lease.DisableGrid(4, () => Assert.True(new ShellViewLease(path, Owner).Grid));
        Assert.False(new ShellViewLease(path, Owner with { Started = 201 }).Grid);
        Assert.False(new ShellViewLease(path, Owner with { List = 500 }).Grid);
        var recovered = new ShellViewLease(path, Owner);
        recovered.RestoreGrid(4, () => Assert.Fail("Already restored by the user"));
        Assert.False(File.Exists(path));
        recovered.DisableGrid(4, () => { });
        var enabled = false;
        recovered.RestoreGrid(0, () => enabled = true);
        Assert.True(enabled);
        Assert.False(File.Exists(path));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void RedrawFailureRetainsOnlyUnfinishedReturn(int fault)
    {
        using var root = new TestDirectory();
        var path = Path.Combine(root.DirectoryPath, "shell-view.json");
        var lease = new ShellViewLease(path, Owner);
        var changes = new List<bool>();
        Assert.Throws<IOException>(() => lease.WithRedraw(enabled =>
        {
            changes.Add(enabled);
            Assert.True(new ShellViewLease(path, Owner).Redraw);
            if (fault == (enabled ? 2 : 0)) throw new IOException();
        }, () => { if (fault == 1) throw new IOException(); }));
        Assert.Equal([false, true], changes);
        var retry = new ShellViewLease(path, Owner);
        Assert.Equal(fault == 2, retry.Redraw);
        retry.FinishRedraw(enabled => Assert.True(enabled));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void BrokenRecordAndPointerMessagesFailClosed()
    {
        using var root = new TestDirectory();
        var path = Path.Combine(root.DirectoryPath, "shell-view.json");
        File.WriteAllText(path, "{}");
        Assert.Throws<InvalidDataException>(() => new ShellViewLease(path, Owner));
        Assert.Equal("{}", File.ReadAllText(path));
        Assert.Throws<ArgumentOutOfRangeException>(() => ExplorerIconLayer.Scalar(0, 0x1010, 0, 0));
    }

    [Fact]
    public void RpcFailureBackoff()
    {
        Assert.True(ShellViewLease.Rebind(unchecked((int)0x800706BA), 1));
        Assert.True(ShellViewLease.Rebind(unchecked((int)0x80010108), 1));
        Assert.False(ShellViewLease.Rebind(unchecked((int)0x80010001), 1));
        Assert.True(ShellViewLease.Rebind(unchecked((int)0x80004005), 3));
        Assert.Equal([250, 500, 1000, 2000, 5000, 15000, 15000],
            Enumerable.Range(1, 7).Select(i => (int)DesktopIconCoordinator.RetryDelay(i).TotalMilliseconds));
    }
}
