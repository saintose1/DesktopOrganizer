using DesktopOrganizer.Core.Desktop;
using DesktopOrganizer.Core.Storage;
using DesktopOrganizer.Infrastructure.Storage;
using Microsoft.Extensions.Logging.Abstractions;

namespace DesktopOrganizer.Tests;

public sealed class IconRecoveryStoreTests
{
    [Fact]
    public void JournalRoundTripAndAtomicReplacement()
    {
        using var directory = new TestDirectory();
        var store = new JsonIconRecoveryStore(directory.DirectoryPath, NullLogger<JsonIconRecoveryStore>.Instance);
        Assert.Empty(store.Load());
        DesktopIconTarget[] targets = [new("A", new(-500, 100)), new("B", new(200, 300))];
        store.Save(targets); Assert.Equal(targets, store.Load()); store.Save([]); Assert.Empty(store.Load());
        Assert.Empty(Directory.GetFiles(directory.DirectoryPath, "*.tmp"));
    }
    [Fact]
    public void CorruptJournalIsPreservedAndPreventsNewParking()
    {
        using var directory = new TestDirectory(); var path = System.IO.Path.Combine(directory.DirectoryPath, "parked-icons.json");
        File.WriteAllText(path, "{ broken");
        Assert.Throws<System.Text.Json.JsonException>(() => new JsonIconRecoveryStore(directory.DirectoryPath, NullLogger<JsonIconRecoveryStore>.Instance).Load());
        Assert.Equal("{ broken", File.ReadAllText(path));
    }
    [Fact]
    public void InvalidReturnCoordinatesCannotOverwriteExistingJournal()
    {
        using var directory = new TestDirectory(); var store = new JsonIconRecoveryStore(directory.DirectoryPath, NullLogger<JsonIconRecoveryStore>.Instance);
        store.Save([new("A", new(100, 200))]);
        Assert.Throws<InvalidDataException>(() => store.Save([new("A", new(double.NaN, 200))]));
        Assert.Equal(new DesktopPoint(100, 200), store.Load()[0].Position);
    }
    [Theory]
    [InlineData("null")]
    [InlineData("[null]")]
    [InlineData("[{\"StableId\":\"A\"}]")]
    [InlineData("{\"Version\":99,\"Pending\":[],\"Proposed\":[],\"Before\":[]}")]
    public void UnreadableDebtCannotBeOverwrittenEvenOnFirstSave(string content)
    {
        using var root = new TestDirectory();
        var path = Path.Combine(root.DirectoryPath, "parked-icons.json");
        File.WriteAllText(path, content);
        var store = new JsonIconRecoveryStore(root.DirectoryPath, NullLogger<JsonIconRecoveryStore>.Instance);
        Assert.Throws<InvalidDataException>(() => store.Save([]));
        Assert.Throws<InvalidDataException>(() => store.Save([]));
        Assert.Equal(content, File.ReadAllText(path));
    }

    [Theory]
    [InlineData(RecoveryPhase.Prepared)]
    [InlineData(RecoveryPhase.Applied)]
    [InlineData(RecoveryPhase.Committed)]
    public void ReopenAfterCrashRetainsOldAndNewEntries(RecoveryPhase phase)
    {
        using var root = new TestDirectory();
        JsonIconRecoveryStore Open() => new(root.DirectoryPath, NullLogger<JsonIconRecoveryStore>.Instance);
        DesktopIconTarget[] prior = [new("B", new(3, 5))];
        File.WriteAllText(Path.Combine(root.DirectoryPath, "parked-icons.json"), System.Text.Json.JsonSerializer.Serialize(prior));
        DesktopIconTarget[] pending = [.. Open().Load(), new("A", new(5, 6))];
        Open().SaveJournal(new(2, Guid.NewGuid(), phase, pending, [pending[1]], [new("A", new(8, 8))]));
        Assert.Equal(pending, Open().Load());
    }

    [Fact]
    public void OnlyVerifiedVisibleItemsAreRetired()
    {
        var pending = Enumerable.Range(0, 10).Select(i => new DesktopIconTarget($"i{i}", new(-100, 50))).ToArray();
        var icons = pending.Take(9).Select((t, i) => new DesktopIcon(i, t.StableId, "", t.Position, t.Position,
            new(i == 8 ? -9000 : -100, 50, 20, 20))).ToArray();
        var snapshot = new DesktopIconSnapshot(true, true, icons, default);
        DesktopArea[] monitors = [new(-1920, 0, 1920, 1080)];
        var rest = IconPlacement.Unresolved(pending, snapshot, monitors, new HashSet<string> { "i7" });
        Assert.Equal(pending[7..], rest);
        Assert.Equal(pending, IconPlacement.Unresolved(pending, snapshot with { Error = "incomplete" }, monitors));
        Assert.Equal(rest, IconPlacement.Unresolved(rest, snapshot, monitors, new HashSet<string> { "i7" }));
    }

    [Fact]
    public void DuplicateIdentitiesAreRejected()
    {
        using var directory = new TestDirectory();
        Assert.Throws<InvalidDataException>(() => new JsonIconRecoveryStore(directory.DirectoryPath, NullLogger<JsonIconRecoveryStore>.Instance)
            .Save([new("A", new(0, 0)), new("a", new(1, 1))]));
    }
}
