using DesktopOrganizer.Core.Desktop;
using DesktopOrganizer.Core.Models;
using DesktopOrganizer.Infrastructure.Storage;
using Microsoft.Extensions.Logging.Abstractions;

namespace DesktopOrganizer.Tests;

public sealed class FenceAutoSortTests
{
    private static DesktopIcon Icon(string path) => new(0, path, Path.GetFileNameWithoutExtension(path), new(0, 0), new(0, 0), new(0, 0, 100, 100));

    [Fact]
    public void AutoSortCountsOnlyNewCommittedIdentitiesEvenAfterRemovalOrFailedSave()
    {
        var items = Enumerable.Range(0, 10).Select(i => Icon(i < 3 ? $"{i}.png" : $"{i}.txt")).ToArray();
        var group = new Fence(Guid.NewGuid(), "Pics", 0, 0, 400, 300, autoSort: ["*.png"],
            icons: [new("Old.png", "Old", 0, 0)]);
        var existing = new HashSet<string>(FenceIconLayout.IdentityComparer) { "Old.png" };
        var proposed = FenceAutoSort.AssignNew([group], items, IconGridMetrics.Default, _ => 1);
        var final = FenceAutoSort.AssignNew([group], items[1..], IconGridMetrics.Default, _ => 1);
        var counts = App.Desktop.DesktopIconCoordinator.AutoSortCounts.Compare(
            [.. items, Icon("1.PNG"), Icon("old.PNG")], existing, proposed, final);
        Assert.Equal((10, 3, 2, 8), (counts.Seen, counts.Matched, counts.Assigned, counts.Skipped));
        var rejected = App.Desktop.DesktopIconCoordinator.AutoSortCounts.Compare(items, existing, proposed, null);
        Assert.Equal((3, 0, 10), (rejected.Matched, rejected.Assigned, rejected.Skipped));
        var skipped = App.Desktop.DesktopIconCoordinator.AutoSortCounts.Compare(items[3..], existing, [group], [group]);
        Assert.Equal((7, 0, 0, 7), (skipped.Seen, skipped.Matched, skipped.Assigned, skipped.Skipped));
    }

    [Fact]
    public void FailedCommitStaysPendingAndManualEjectIsNotANewcomer()
    {
        var baseline = new App.Desktop.DesktopIconCoordinator.AutoSortBaseline();
        baseline.Seed(["old"]);
        baseline.Seed(["new"]);
        Assert.False(baseline.Pending("OLD"));
        Assert.True(baseline.Pending("new"));
        Assert.True(baseline.Pending("new")); // retry without Accept
        baseline.Accept(["new", "ejected"]);
        baseline.Accept([]);
        Assert.False(baseline.Pending("EJECTED"));
        baseline.Removed("ejected");
        Assert.True(baseline.Pending("ejected"));
    }

    [Fact]
    public void SortAndRemovalPreserveCompactHeightAndClampBeforePositioning()
    {
        var fence = new Fence(Guid.NewGuid(), "Pics", 0, 0, 190, 210, autoSort: ["*.png"]);
        var items = Enumerable.Range(0, 10).Select(i => Icon($"{i}.png")).ToArray();
        var metrics = IconGridMetrics.Default;
        var before = FenceAutoSort.AssignNew([fence], items, metrics, _ => 1, allowScroll: true);
        Assert.Equal(210, before[0].Height);
        var after = FenceIconLayout.ReconcileMembership(before, new(true, true, items[..3], metrics),
            items[3..].Select(i => i.StableId).ToHashSet(), new Dictionary<string, string>(), _ => 1, true);
        Assert.Equal(210, after[0].Height);
        var targets = IconPlacement.ChangedFenceTargets(before, after, [], metrics,
            new Dictionary<Guid, double> { [fence.Id] = 900 }, new Dictionary<Guid, double> { [fence.Id] = 1 });
        Assert.Equal(IconPlacement.Normal(after[0], after[0].Icons[0], FenceScrollGeometry.MaxOffset(after[0], metrics, 1)), targets[0].Position);
        Assert.True(FenceAutoSort.AssignNew([fence], items, metrics, _ => 1)[0].Height > 210);
    }

    [Fact]
    public void QuotedPatternsRoundTripAndQuestionMarkConsumesOneUnicodeScalar()
    {
        string[] rules = ["Мои фото*.jpg", "Отчёт, 1*", "*.ТХТ", "a?b"];
        Assert.Equal(rules, FenceAutoSort.Parse(FenceAutoSort.Format(rules)));
        Assert.True(FenceAutoSort.Matches("a🌍b", "a?b"));
        Assert.Throws<ArgumentException>(() => FenceAutoSort.Parse("\"abc"));
        Assert.Throws<ArgumentException>(() => FenceAutoSort.Parse(string.Join(';', Enumerable.Range(0, 33).Select(i => $"item{i}*"))));
    }

    [Theory]
    [InlineData("file.tmp")]
    [InlineData("file.part")]
    [InlineData("file.crdownload")]
    [InlineData("::{virtual}")]
    public void BroadMaskDoesNotCaptureUnfinishedOrVirtualItems(string id)
    {
        var group = new Fence(Guid.NewGuid(), "All", 0, 0, 300, 300, autoSort: ["*"]);
        Assert.Null(FenceAutoSort.TargetFor([group], id));
        Assert.Same(group, FenceAutoSort.TargetFor([group], "file.pdf"));
    }

    [Fact]
    public void ExternalDropRequiresTheCompleteCreatedSetAndRelease()
    {
        var drop = new ExplorerDrop(["a", "b"], "a", new(1, 1), true);
        Assert.True(App.Desktop.DesktopIconCoordinator.ConfirmedExternal(drop, [Icon("a"), Icon("b")]));
        Assert.False(App.Desktop.DesktopIconCoordinator.ConfirmedExternal(drop, [Icon("a"), Icon("c")]));
        Assert.False(App.Desktop.DesktopIconCoordinator.ConfirmedExternal(drop with { Point = new(101, 2) }, [Icon("a"), Icon("b")]));
    }

    [Fact]
    public void RulesExcludeSearchAndKeepDraftUntilOrdinaryTargetExists()
    {
        using var root = new TestDirectory();
        var store = new JsonFenceStore(root.DirectoryPath, NullLogger<JsonFenceStore>.Instance);
        store.Save([new Fence(Guid.NewGuid(), "Search", 0, 0, 320, 220, isSearch: true)]);
        using var vm = new App.ViewModels.MainWindowViewModel(store, NullLogger<App.ViewModels.MainWindowViewModel>.Instance);
        vm.OpenRulesCommand.Execute(null);
        vm.NewRuleMask = "*.png";
        Assert.Empty(vm.RuleTargets);
        Assert.False(vm.AddRuleCommand.CanExecute(null));
        Assert.Equal("*.png", vm.NewRuleMask);
        var preview = App.ViewModels.MainWindowViewModel.ReadDesktopNames(TestContext.Current.CancellationToken,
            [root.DirectoryPath, Path.Combine(root.DirectoryPath, "missing")]);
        Assert.True(preview.Partial);
    }

    [Fact]
    public void ParseNormalizesExtensionsAndKeepsWildcards()
    {
        Assert.Equal(["*.png", "*.jpg", "Steam*", "*.lnk"], FenceAutoSort.Parse("png; .jpg, Steam*  *.lnk png"));
        Assert.Empty(FenceAutoSort.Parse("  "));
        Assert.Throws<ArgumentException>(() => FenceAutoSort.Parse(@"C:\*.png"));
    }

    [Theory]
    [InlineData(@"C:\Users\u\Desktop\cat.PNG", "*.png", true)]
    [InlineData(@"C:\Users\u\Desktop\Steam.lnk", "Steam*", true)]
    [InlineData(@"C:\Users\u\Desktop\notes.txt", "*.png", false)]
    [InlineData(@"C:\Users\u\Desktop\a1.txt", "a?.txt", true)]
    [InlineData(@"C:\Users\u\Desktop\Folder", "Fold*", true)]
    public void MatchesFileNamesCaseInsensitively(string identity, string pattern, bool expected) =>
        Assert.Equal(expected, FenceAutoSort.Matches(identity, pattern));

    [Fact]
    public void OnlyUnassignedNewcomersJoinTheFirstMatchingGroup()
    {
        var pictures = new Fence(Guid.NewGuid(), "Pictures", 0, 0, 400, 300, autoSort: ["*.png"]);
        var games = new Fence(Guid.NewGuid(), "Games", 500, 0, 400, 300,
            icons: [new DesktopIconAssignment(@"C:\D\old.png", "old", 20, 50)], autoSort: ["*.png", "*.lnk"]);
        var result = FenceAutoSort.AssignNew([pictures, games],
            [Icon(@"C:\D\new.png"), Icon(@"C:\D\old.png"), Icon(@"C:\D\game.lnk"), Icon(@"C:\D\doc.txt")], IconGridMetrics.Default, _ => 1);
        Assert.Equal([@"C:\D\new.png"], result[0].Icons.Select(i => i.StableId));
        Assert.Equal([@"C:\D\old.png", @"C:\D\game.lnk"], result[1].Icons.Select(i => i.StableId));
    }

    [Fact]
    public void RulesSurviveSaveAndLoadAndOldFilesHaveNone()
    {
        using var directory = new TestDirectory();
        var store = new JsonFenceStore(directory.DirectoryPath, NullLogger<JsonFenceStore>.Instance);
        var fence = new Fence(Guid.NewGuid(), "Pictures", 0, 0, 400, 300).WithAutoSort(["*.png", "*.jpg"]);
        store.Save([fence, new Fence(Guid.NewGuid(), "Plain", 500, 0, 400, 300)]);
        var loaded = new JsonFenceStore(directory.DirectoryPath, NullLogger<JsonFenceStore>.Instance).Load().Fences;
        Assert.Equal(["*.png", "*.jpg"], loaded[0].AutoSort);
        Assert.Empty(loaded[1].AutoSort);
        Assert.Equal(["*.png", "*.jpg"], loaded[0].WithPresentation("Renamed", loaded[0].Appearance).AutoSort);
    }
}
