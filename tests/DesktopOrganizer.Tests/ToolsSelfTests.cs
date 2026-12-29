using System.Text.Json;
using DesktopOrganizer.Core.Desktop;
using DesktopOrganizer.Infrastructure.Interop;

namespace DesktopOrganizer.Tests;

public sealed class ToolsSelfTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(52)]
    [InlineData(520)]
    public void CleanupRequiresExactInventoryAndCompletePositions(int count)
    {
        var items = Enumerable.Range(0, count).Select(i => new DesktopIcon(i, $"item{i}", "item", new(i, i), default, default)).ToArray();
        var baseline = items.Select(i => new DesktopIconTarget(i.StableId, i.Position)).ToArray();
        var snapshot = new DesktopIconSnapshot(true, true, items, default);
        Assert.True(DesktopDiagnostics.Unchanged(snapshot, baseline));
        Assert.False(DesktopDiagnostics.Unchanged(snapshot with { Retryable = true }, baseline));
        Assert.False(DesktopDiagnostics.Unchanged(snapshot with { Icons = [.. items, new(count, "extra", "extra", default, default, default)] }, baseline));
        if (count > 0) Assert.False(DesktopDiagnostics.Unchanged(snapshot with { Icons = items[1..] }, baseline));
    }

    [Fact]
    public void PositionFilesRequireCompletenessAndRetainLegacyReadSupport()
    {
        using var directory = new TestDirectory();
        var path = Path.Combine(directory.DirectoryPath, "positions.json");
        var snapshot = new DesktopIconSnapshot(true, true, [new(0, "test", "item", new(-10, 5), default, default)], default);
        DesktopDiagnostics.SavePositions(path, snapshot);
        var saved = DesktopDiagnostics.LoadPositions(path);
        Assert.Equal("test", Assert.Single(saved).StableId);
        Assert.Throws<InvalidDataException>(() => DesktopDiagnostics.SavePositions(path, snapshot, new HashSet<string> { "missing" }));
        Assert.Equal(saved, DesktopDiagnostics.LoadPositions(path));
        File.WriteAllText(path, """{"Complete":false,"Count":0,"Positions":[]}""");
        Assert.Throws<InvalidDataException>(() => DesktopDiagnostics.LoadPositions(path));
        File.WriteAllText(path, JsonSerializer.Serialize(saved));
        Assert.Equal(saved, DesktopDiagnostics.LoadPositions(path));
    }

    [Fact]
    public void SelfTestRejectsUnknownStaleAndNegativeEvidence()
    {
        Assert.Equal(0, DesktopDiagnostics.SelfTest(["--self-test"]));
        foreach (var failure in new[] { "missing-ack", "partial", "unsupported", "missing-member" })
            Assert.NotEqual(0, DesktopDiagnostics.SelfTest(["--self-test", failure]));
        Assert.False(ShellHookBridge.ConfirmsDetach(9, true, 0, ~8UL));
        Assert.False(ShellHookBridge.ConfirmsDetach(9, false, 0, ~9UL));
        Assert.False(ShellHookBridge.ConfirmsDetach(9, true, 1, ~9UL));
    }
}
