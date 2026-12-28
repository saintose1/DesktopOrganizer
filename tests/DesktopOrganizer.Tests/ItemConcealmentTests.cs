using DesktopOrganizer.Core.Desktop;
using DesktopOrganizer.Infrastructure.Interop;
using Microsoft.Extensions.Logging.Abstractions;

namespace DesktopOrganizer.Tests;

/// <summary>Hidden-attribute journal on temporary files outside the desktop; Explorer presentation is not verified here.</summary>
public sealed class ItemConcealmentTests
{
    [Theory]
    [InlineData("null")]
    [InlineData("[null]")]
    [InlineData("{")]
    public async Task DamagedJournalBlocksConcealment(string json)
    {
        using var root = new TestDirectory();
        var journal = Path.Combine(root.DirectoryPath, HiddenItemsRecovery.JournalName);
        var path = Path.Combine(root.DirectoryPath, "item.txt");
        File.WriteAllText(journal, json);
        File.WriteAllText(path, "fixture");
        using var service = new DesktopIconService(NullLogger<DesktopIconService>.Instance,
            NullLogger<DesktopDiscovery>.Instance, null, journal) { FileSystemOnly = true };
        await Assert.ThrowsAsync<InvalidDataException>(() => service.ConcealAsync([path], TestContext.Current.CancellationToken));
        Assert.False(File.GetAttributes(path).HasFlag(FileAttributes.Hidden));
        Assert.Equal(json, File.ReadAllText(journal));
    }

    [Fact]
    public async Task FailedConcealmentJournalDoesNotHideOrRegisterItems()
    {
        var directory = Directory.CreateTempSubdirectory("DesktopOrganizer-conceal-");
        var file = Path.Combine(directory.FullName, "item.lnk");
        var blocked = Path.Combine(directory.FullName, "blocked");
        File.WriteAllText(file, "fixture");
        File.WriteAllText(blocked, "blocks journal directory creation");
        try
        {
            using var service = new DesktopIconService(NullLogger<DesktopIconService>.Instance,
                NullLogger<DesktopDiscovery>.Instance, null, Path.Combine(blocked, HiddenItemsRecovery.JournalName)) { FileSystemOnly = true, FixtureRoot = directory.FullName };

            var error = await Record.ExceptionAsync(() => service.ConcealAsync([file], TestContext.Current.CancellationToken));

            Assert.IsAssignableFrom<IOException>(error);
            Assert.Empty(service.Concealed);
            Assert.False(File.GetAttributes(file).HasFlag(FileAttributes.Hidden));
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task MissingItemRetainsIdentityAndReportsPartialRevealWithoutExplorer()
    {
        using var root = new TestDirectory();
        var file = Path.Combine(root.DirectoryPath, "deleted.lnk");
        var other = Path.Combine(root.DirectoryPath, "present.lnk");
        File.WriteAllText(file, "x");
        File.WriteAllText(other, "y");
        using var service = Service(root);
        await service.ConcealAsync([file, other], TestContext.Current.CancellationToken);
        var before = service.PositionCounters;
        File.Delete(file);
        var error = await Assert.ThrowsAsync<IncompleteRevealException>(() =>
            service.RevealAsync([(file, null), (other, null)], TestContext.Current.CancellationToken));
        Assert.Equal(2, error.Requested);
        Assert.Equal(1, error.AttributesRestored);
        Assert.Equal(0, error.PositionVerified);
        Assert.False(File.GetAttributes(other).HasFlag(FileAttributes.Hidden));
        Assert.Equal([file], service.Concealed);
        Assert.True(service.HasPendingRecovery);
        Assert.Equal(before, service.PositionCounters);
        using var restarted = Service(root);
        Assert.Equal([file], restarted.Concealed);
    }

    private static DesktopIconService Service(TestDirectory root) =>
        new(NullLogger<DesktopIconService>.Instance, NullLogger<DesktopDiscovery>.Instance, null,
            Path.Combine(root.DirectoryPath, HiddenItemsRecovery.JournalName)) { FileSystemOnly = true };

    [Fact]
    public async Task HiddenPathReuseRestoresRenamedOriginalAndPreservesReplacement()
    {
        using var root = new TestDirectory();
        var original = Path.Combine(root.DirectoryPath, "a.txt");
        var renamed = Path.Combine(root.DirectoryPath, "b.txt");
        File.WriteAllText(original, "original");
        using (var service = Service(root))
            Assert.Equal([original], await service.ConcealAsync([original], TestContext.Current.CancellationToken));
        File.Move(original, renamed);
        File.SetAttributes(renamed, FileAttributes.Hidden | FileAttributes.Archive);
        File.WriteAllText(original, "replacement");
        File.SetAttributes(original, FileAttributes.Hidden);
        var result = HiddenItemsRecovery.RestoreAll(root.DirectoryPath, notifyShell: false);
        Assert.Equal(1, result.Restored);
        Assert.Empty(result.Failed);
        Assert.True(File.GetAttributes(original).HasFlag(FileAttributes.Hidden));
        Assert.Equal(FileAttributes.Archive, File.GetAttributes(renamed));
        Assert.Equal(0, HiddenItemsRecovery.RestoreAll(root.DirectoryPath, notifyShell: false).Restored);
    }

    [Fact]
    public async Task MovedOutOfRootReportsFailureAndCanBeRetried()
    {
        using var root = new TestDirectory();
        var path = Path.Combine(root.DirectoryPath, "locked.txt");
        File.WriteAllText(path, "value");
        using var service = Service(root);
        await service.ConcealAsync([path], TestContext.Current.CancellationToken);
        var outside = Directory.CreateDirectory(Path.Combine(root.DirectoryPath, "moved"));
        var moved = Path.Combine(outside.FullName, "locked.txt");
        File.Move(path, moved);
        await Assert.ThrowsAsync<IncompleteRevealException>(() =>
            service.RevealAsync([(path, null)], TestContext.Current.CancellationToken));
        Assert.True(File.GetAttributes(moved).HasFlag(FileAttributes.Hidden));
        File.Move(moved, path);
        await service.RevealAsync([(path, null)], TestContext.Current.CancellationToken);
        Assert.False(service.HasPendingRecovery);
        Assert.False(File.GetAttributes(path).HasFlag(FileAttributes.Hidden));
    }

    [Fact]
    public async Task LogoffUsesSameJournalAndDefersLegacyEntries()
    {
        using var root = new TestDirectory();
        var legacy = Path.Combine(root.DirectoryPath, "old.txt");
        var current = Path.Combine(root.DirectoryPath, "new.txt");
        File.WriteAllText(legacy, "old");
        File.WriteAllText(current, "new");
        File.SetAttributes(legacy, FileAttributes.Hidden);
        File.WriteAllText(Path.Combine(root.DirectoryPath, HiddenItemsRecovery.JournalName),
            System.Text.Json.JsonSerializer.Serialize(new[] { legacy }));
        using var service = Service(root);
        await service.ConcealAsync([current], TestContext.Current.CancellationToken);
        var result = await service.RestoreForLogoffAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, result.Restored);
        Assert.Equal([legacy], result.Failed);
        Assert.True(File.GetAttributes(legacy).HasFlag(FileAttributes.Hidden));
        Assert.False(File.GetAttributes(current).HasFlag(FileAttributes.Hidden));
        Assert.True(service.HasPendingRecovery);
        Assert.Empty(service.Concealed);
    }

    [Fact]
    public async Task ForgedReceiptCannotAuthorizeAnotherIdentity()
    {
        using var root = new TestDirectory();
        var journal = Path.Combine(root.DirectoryPath, HiddenItemsRecovery.JournalName);
        var file = Path.Combine(root.DirectoryPath, "item.txt");
        File.WriteAllText(file, "x");
        using var service = Service(root);
        await service.ConcealAsync([file], TestContext.Current.CancellationToken);
        var entry = Assert.Single(HiddenItemsRecovery.Read(journal));
        var forged = File.ReadAllText(journal).Replace(entry.OperationId.ToString(), Guid.NewGuid().ToString());
        File.WriteAllText(journal, forged);
        Assert.Throws<InvalidDataException>(() => HiddenItemsRecovery.RestoreAll(root.DirectoryPath, false));
        Assert.Equal(forged, File.ReadAllText(journal));
        Assert.True(File.GetAttributes(file).HasFlag(FileAttributes.Hidden));
    }

    [Fact]
    public void PreparedIntentCannotClaimConcurrentHiddenChange()
    {
        using var root = new TestDirectory();
        var file = Path.Combine(root.DirectoryPath, "item.txt");
        File.WriteAllText(file, "x");
        var journal = Path.Combine(root.DirectoryPath, HiddenItemsRecovery.JournalName);
        using (var item = HiddenItemFile.Open(file, [root.DirectoryPath])!)
        {
            HiddenItemsRecovery.Save(journal, [], [new(file, Guid.NewGuid(), item.Identity, item.Attributes)]);
            File.SetAttributes(file, FileAttributes.Hidden);
            Assert.False(item.SetHidden(true));
        }
        var result = HiddenItemsRecovery.RestoreAll(root.DirectoryPath, false);
        Assert.Equal([file], result.Failed);
        Assert.True(File.GetAttributes(file).HasFlag(FileAttributes.Hidden));
        Assert.Equal(1, HiddenItemsRecovery.RestoreAll(root.DirectoryPath, false, p => p == file).Restored);
    }

    [Fact]
    public void LegacyOutsideRootIsNeverOfferedForConfirmation()
    {
        using var root = new TestDirectory();
        using var other = new TestDirectory();
        var file = Path.Combine(other.DirectoryPath, "other.txt");
        File.WriteAllText(file, "x");
        File.SetAttributes(file, FileAttributes.Hidden);
        File.WriteAllText(Path.Combine(root.DirectoryPath, HiddenItemsRecovery.JournalName),
            System.Text.Json.JsonSerializer.Serialize(new[] { file }));
        var result = HiddenItemsRecovery.RestoreAll(root.DirectoryPath, false, _ => throw new InvalidOperationException());
        Assert.Equal([file], result.Failed);
        Assert.True(File.GetAttributes(file).HasFlag(FileAttributes.Hidden));
    }

    [Fact]
    public async Task ConcealJournalsOwnedFilesAndSkipsVirtualAndAlreadyHiddenItems()
    {
        var directory = Directory.CreateTempSubdirectory("DesktopOrganizer-conceal-").FullName;
        var file = Path.Combine(directory, "item.txt");
        var userHidden = Path.Combine(directory, "user-hidden.txt");
        var journal = Path.Combine(directory, "hidden-icons.json");
        File.WriteAllText(file, "x"); File.WriteAllText(userHidden, "x");
        File.SetAttributes(userHidden, File.GetAttributes(userHidden) | FileAttributes.Hidden);
        try
        {
            using (var service = new DesktopIconService(NullLogger<DesktopIconService>.Instance, NullLogger<DesktopDiscovery>.Instance, null, journal) { FileSystemOnly = true })
            {
                var hidden = await service.ConcealAsync([file, userHidden, "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}"],
                    TestContext.Current.CancellationToken);
                Assert.Equal([file], hidden);
                Assert.True((File.GetAttributes(file) & FileAttributes.Hidden) != 0);
                Assert.Contains("item.txt", File.ReadAllText(journal));
                Assert.DoesNotContain("user-hidden", File.ReadAllText(journal)); // never take ownership of a user's hidden file
            }
            // A new process reads the journal: the item is still known as hidden by this application.
            using var restarted = new DesktopIconService(NullLogger<DesktopIconService>.Instance, NullLogger<DesktopDiscovery>.Instance, null, journal) { FileSystemOnly = true };
            Assert.Contains(file, restarted.Concealed);
        }
        finally
        {
            foreach (var path in new[] { file, userHidden }) File.SetAttributes(path, FileAttributes.Normal);
            Directory.Delete(directory, true);
        }
    }
}

public sealed class HiddenItemsRecoveryTests
{
    [Fact]
    public void LegacyRequiresConfirmationAndMissingRemainsJournaled()
    {
        var directory = Directory.CreateTempSubdirectory("DesktopOrganizer-recovery-").FullName;
        var file = Path.Combine(directory, "item.lnk");
        File.WriteAllText(file, "x");
        File.SetAttributes(file, File.GetAttributes(file) | FileAttributes.Hidden);
        var journal = Path.Combine(directory, HiddenItemsRecovery.JournalName);
        File.WriteAllText(journal, System.Text.Json.JsonSerializer.Serialize(new[] { file, Path.Combine(directory, "gone.lnk") }));
        try
        {
            var quiet = HiddenItemsRecovery.RestoreAll(directory, notifyShell: false);
            Assert.Equal(0, quiet.Restored);
            Assert.Equal(2, quiet.Failed.Count);
            Assert.True(File.GetAttributes(file).HasFlag(FileAttributes.Hidden));
            var result = HiddenItemsRecovery.RestoreAll(directory, notifyShell: false, p => p == file);
            Assert.Equal(1, result.Restored);
            Assert.Equal(1, result.Missing);
            Assert.Equal([Path.Combine(directory, "gone.lnk")], result.Failed);
            Assert.False(File.GetAttributes(file).HasFlag(FileAttributes.Hidden));
            Assert.Equal(result.Failed[0], Assert.Single(HiddenItemsRecovery.Read(journal)).Path);
        }
        finally { File.SetAttributes(file, FileAttributes.Normal); Directory.Delete(directory, true); }
    }

    [Fact]
    public void RestoreAllWithoutJournalDoesNothing()
    {
        var directory = Directory.CreateTempSubdirectory("DesktopOrganizer-recovery-").FullName;
        try { Assert.Equal(0, HiddenItemsRecovery.RestoreAll(directory, notifyShell: false).Restored); }
        finally { Directory.Delete(directory, true); }
    }
}
