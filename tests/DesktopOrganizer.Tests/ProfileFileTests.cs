using DesktopOrganizer.Core.Models;
using DesktopOrganizer.Core.Storage;
using DesktopOrganizer.Infrastructure.Storage;
using Microsoft.Extensions.Logging.Abstractions;

namespace DesktopOrganizer.Tests;

public sealed class ProfileFileTests
{
    [Fact]
    public void BoundsAndOffsetsAreRepresentableBeforeLayout()
    {
        var id = Guid.NewGuid();
        var group = new Fence(id, "A", -3840, 0, 100, 100);
        foreach (var size in new[] { 1e200, 1e-200, int.MaxValue, double.NaN, double.PositiveInfinity })
            Assert.Throws<ArgumentException>(() => group.WithBounds(0, 0, size, 1));
        Assert.Throws<ArgumentException>(() => new DesktopIconAssignment("id", "item", 0, -1e200));
        Assert.Throws<ArgumentException>(() => group.WithBounds(Fence.CoordinateLimit, 0, 2, 1));
        Assert.Throws<ArgumentException>(() => group.WithIcons([new("id", "item", -Fence.CoordinateLimit, 0)]));
    }

    [Fact]
    public void OversizeOrFutureDocumentStaysAtOriginalPath()
    {
        using var root = new TestDirectory();
        var store = new JsonFenceStore(root.DirectoryPath, NullLogger<JsonFenceStore>.Instance);
        foreach (var content in new[] { "{\"Version\":99}", "[" + string.Join(',', Enumerable.Repeat("{}", 4097)) + "]" })
        {
            File.WriteAllText(store.FilePath, content);
            Assert.False(store.Load().CanWrite);
            Assert.Throws<FenceStorageException>(() => store.Save([]));
            Assert.Equal(content, File.ReadAllText(store.FilePath));
        }
    }

    [Fact]
    public void ByteLimitIncludesBytesReadBeyondReportedLength()
    {
        using var exact = new MemoryStream("[]"u8.ToArray());
        Assert.Equal(2, ProfileFile.Read(exact, 2).Length);
        using var grown = new GrowingStream();
        Assert.Throws<IOException>(() => ProfileFile.Read(grown, 2));
    }

    private sealed class GrowingStream() : MemoryStream("[] "u8.ToArray())
    {
        public override long Length => 2;
    }

    [Fact]
    public void ReplacementPreservesOneGenerationAndPrimaryFailure()
    {
        using var root = new TestDirectory();
        var path = Path.Combine(root.DirectoryPath, "data.json");
        ProfileFile.Write(path, s => s.Write("[]"u8), 10, true);
        ProfileFile.Write(path, s => s.Write("[1]"u8), 10, true);
        Assert.Equal("[]", File.ReadAllText(path + ".previous"));
        var failure = new IOException("primary");
        Assert.Same(failure, Assert.Throws<IOException>(() => ProfileFile.Write(path, _ => throw failure, 10)));
        Assert.Equal("[1]", File.ReadAllText(path));
        Assert.Empty(Directory.GetFiles(root.DirectoryPath, "*.tmp"));
    }
}
