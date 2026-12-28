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
                NullLogger<DesktopDiscovery>.Instance, null, Path.Combine(blocked, HiddenItemsRecovery.JournalName)) { FileSystemOnly = true };

            var error = await Record.ExceptionAsync(() => service.ConcealAsync([file], TestContext.Current.CancellationToken));

            Assert.IsAssignableFrom<IOException>(error);
            Assert.Empty(service.Concealed);
            Assert.False(File.GetAttributes(file).HasFlag(FileAttributes.Hidden));
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task RevealingDeletedItemClearsJournalWithoutRedrawingExplorer()
    {
        var directory = Directory.CreateTempSubdirectory("DesktopOrganizer-conceal-");
        var file = Path.Combine(directory.FullName, "deleted.lnk");
        var journal = Path.Combine(directory.FullName, HiddenItemsRecovery.JournalName);
        File.WriteAllText(journal, System.Text.Json.JsonSerializer.Serialize(new[] { file }));
        try
        {
            using var service = new DesktopIconService(NullLogger<DesktopIconService>.Instance,
                NullLogger<DesktopDiscovery>.Instance, null, journal) { FileSystemOnly = true };
            Assert.Contains(file, service.Concealed);
            var before = service.PositionCounters;

            await service.RevealAsync([(file, null)], TestContext.Current.CancellationToken);

            Assert.Empty(service.Concealed);
            Assert.Equal("[]", File.ReadAllText(journal));
            Assert.Equal(before, service.PositionCounters);
        }
        finally { directory.Delete(true); }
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
    public void RestoreAllUnhidesJournaledItemsAndKeepsOnlyFailures()
    {
        var directory = Directory.CreateTempSubdirectory("DesktopOrganizer-recovery-").FullName;
        var file = Path.Combine(directory, "item.lnk");
        File.WriteAllText(file, "x");
        File.SetAttributes(file, File.GetAttributes(file) | FileAttributes.Hidden);
        var journal = Path.Combine(directory, HiddenItemsRecovery.JournalName);
        File.WriteAllText(journal, System.Text.Json.JsonSerializer.Serialize(new[] { file, Path.Combine(directory, "gone.lnk") }));
        try
        {
            var result = HiddenItemsRecovery.RestoreAll(directory, notifyShell: false);
            Assert.Equal(1, result.Restored);
            Assert.Equal(1, result.Missing);
            Assert.Empty(result.Failed);
            Assert.True((File.GetAttributes(file) & FileAttributes.Hidden) == 0);
            Assert.Equal("[]", File.ReadAllText(journal));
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
