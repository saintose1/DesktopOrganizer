using DesktopOrganizer.App.ViewModels;
using DesktopOrganizer.App.Views;
using DesktopOrganizer.App.Desktop;
using DesktopOrganizer.Core.Desktop;
using DesktopOrganizer.Infrastructure;
using DesktopOrganizer.Core.Localization;
using DesktopOrganizer.Core.Models;
using DesktopOrganizer.Infrastructure.Settings;
using DesktopOrganizer.Infrastructure.Storage;
using Microsoft.Extensions.Logging.Abstractions;

namespace DesktopOrganizer.Tests;

/// <remarks>Asserts Russian text, so it never runs in parallel with LocalizationTests, which switches the language.</remarks>
[Collection("Interface language")]
public sealed class NeutralUiTests
{
    private sealed class RejectOnce : IAppPreferencesStore
    {
        private AppPreferences _current = new(language: Texts.Russian);
        private bool _reject = true;
        public AppPreferences Load() => _current;
        public void Save(AppPreferences preferences)
        {
            if (_reject) { _reject = false; throw new IOException(); }
            _current = preferences;
        }
    }

    [Fact]
    public void RejectedLanguageChangeDoesNotLeakIntoNextSave()
    {
        var original = Texts.Language;
        try
        {
            Texts.SetLanguage(Texts.Russian);
            var store = new RejectOnce();
            var vm = new SettingsViewModel(null, NullLogger<SettingsViewModel>.Instance, store) { IsEnglish = true };
            Assert.True(vm.HasError);
            Assert.True(vm.IsRussian);
            vm.IsThemeLight = true;
            Assert.Equal(Texts.Russian, store.Load().Language);
            Assert.Equal(AppPreferences.LightTheme, store.Load().Theme);
            vm.IsEnglish = true;
            Assert.True(vm.IsEnglish);
        }
        finally { Texts.SetLanguage(original); }
    }

    [Fact]
    public void DesktopStatusSeparatesInventoryPositioningAndFallback()
    {
        var snapshot = new DesktopIconSnapshot(true, false, [], default);
        Assert.Equal(DesktopReadiness.Unavailable, DesktopIconCoordinator.Assess(snapshot));
        Assert.Equal(DesktopReadiness.AutoArrange, DesktopIconCoordinator.Assess(snapshot with { AutoArrange = true }));
        Assert.Equal(DesktopReadiness.Ready, DesktopIconCoordinator.Assess(snapshot with { CanPosition = true }));
        var states = Enum.GetValues<DesktopReadiness>();
        Assert.Equal(states.Length, states.Select(MainWindowViewModel.Describe).Distinct().Count());
    }

    [Theory]
    [InlineData(1366, 728, 1.25)]
    [InlineData(1366, 728, 1.5)]
    [InlineData(1920, 1000, 2)]
    public void WorkAreaRoundsDownToWholeDips(int width, int height, double scale)
    {
        var area = MainWindow.Available(width, height, new System.Windows.DpiScale(scale, scale));
        Assert.InRange(width - area.Width * scale, 0, scale);
        Assert.InRange(height - area.Height * scale, 0, scale);
    }

    [Fact]
    public async Task ClosingAndReopeningSearchNeverOverlapsWalksOrPublishesStaleResults()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        int calls = 0;
        var service = new ProgramShortcutSearch(token =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                entered.SetResult();
                release.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                throw new IOException();
            }
            return [new("Latest", "missing.lnk")];
        });
        var old = new ProgramSearchViewModel(service);
        var tasks = new List<Task> { old.LoadAsync() };
        await entered.Task.WaitAsync(TestContext.Current.CancellationToken);
        var loading = old.Notice;
        old.Dispose();
        for (var i = 0; i < 20; i++)
        {
            using var closed = new ProgramSearchViewModel(service);
            tasks.Add(closed.LoadAsync());
        }
        using var current = new ProgramSearchViewModel(service);
        tasks.Add(current.LoadAsync());
        Assert.Equal(1, calls);
        release.Set();
        await Task.WhenAll(tasks);
        Assert.Equal(2, calls);
        Assert.Empty(old.Results);
        Assert.Equal(loading, old.Notice);
        Assert.Equal("Latest", Assert.Single(current.Results).Name);
    }

    [Fact]
    public async Task DuplicateShortcutRequiresExplicitChoiceAndMissingTargetIsReported()
    {
        using var dir = new TestDirectory();
        var a = new ProgramShortcut("Editor", Path.Combine(dir.DirectoryPath, "a.lnk")) { Root = Environment.SpecialFolder.Programs };
        var b = new ProgramShortcut("Editor", Path.Combine(dir.DirectoryPath, "b.lnk")) { Root = Environment.SpecialFolder.CommonPrograms };
        using var model = new ProgramSearchViewModel(new ProgramShortcutSearch(_ => [b, a]));
        await model.LoadAsync();
        Assert.Equal(a, model.Results[0]);
        Assert.NotEqual(a.AccessibleName, b.AccessibleName);
        Assert.False(model.OpenCommand.CanExecute(null));
        model.Selected = b;
        Assert.True(model.OpenCommand.CanExecute(null));
        model.OpenCommand.Execute(null);
        Assert.Equal(Texts.T("Не удалось открыть ярлык."), model.Notice);
    }

    private static MainWindowViewModel ViewModel(TestDirectory directory)
        => new(new JsonFenceStore(directory.DirectoryPath, NullLogger<JsonFenceStore>.Instance), NullLogger<MainWindowViewModel>.Instance);

    [Fact]
    public void PagesAreExclusiveAndStartOnOverview()
    {
        using var directory = new TestDirectory();
        using var vm = ViewModel(directory);
        Assert.True(vm.IsOverviewPage);
        foreach (var (command, check) in new (System.Windows.Input.ICommand, Func<bool>)[]
        {
            (vm.OpenFencesCommand, () => vm.IsFencesPage), (vm.OpenRulesCommand, () => vm.IsRulesPage),
            (vm.OpenSettingsCommand, () => vm.IsSettingsPage), (vm.OpenOverviewCommand, () => vm.IsOverviewPage),
        })
        {
            command.Execute(null);
            Assert.True(check());
            Assert.Equal(1, new[] { vm.IsOverviewPage, vm.IsFencesPage, vm.IsRulesPage, vm.IsSettingsPage }.Count(page => page));
        }
    }

    [Fact]
    public void OverviewCountsGroupsItemsAndRulesWithRussianPlurals()
    {
        using var directory = new TestDirectory();
        var store = new JsonFenceStore(directory.DirectoryPath, NullLogger<JsonFenceStore>.Instance);
        var first = new Fence(Guid.NewGuid(), "Игры", 0, 0, 300, 200)
            .WithIcons([new DesktopIconAssignment(@"C:\Desktop\Steam.lnk", "Steam", 0, 0), new DesktopIconAssignment(@"C:\Desktop\notes.txt", "notes", 0, 0)])
            .WithAutoSort(["*.lnk"]);
        store.Save([first, new Fence(Guid.NewGuid(), "Пусто", 400, 0, 300, 200)]);
        using var vm = new MainWindowViewModel(store, NullLogger<MainWindowViewModel>.Instance);
        Assert.Equal("2 группы   |   2 элемента   |   1 правило", vm.StatsText);
        Assert.Equal(2, vm.OverviewGroups.Count);
        Assert.Equal(2, vm.OverviewGroups[0].Items.Count);
        Assert.True(vm.OverviewGroups[1].IsEmpty);
        Assert.False(vm.OverviewGroups[0].HasMore);
        vm.SearchText = "steam";
        Assert.Equal("Игры", Assert.Single(vm.OverviewGroups).Name);
        vm.SearchText = "нет такого";
        Assert.Empty(vm.OverviewGroups);
        Assert.True(vm.NothingFound);
    }

    [Theory]
    [InlineData(1, "1 группа")]
    [InlineData(2, "2 группы")]
    [InlineData(5, "5 групп")]
    [InlineData(11, "11 групп")]
    [InlineData(21, "21 группа")]
    public void StatisticsUseTheCorrectRussianForm(int count, string expected)
    {
        using var directory = new TestDirectory();
        var store = new JsonFenceStore(directory.DirectoryPath, NullLogger<JsonFenceStore>.Instance);
        store.Save(Enumerable.Range(0, count).Select(i => new Fence(Guid.NewGuid(), "G" + i, i * 10, 0, 300, 200)).ToArray());
        using var vm = new MainWindowViewModel(store, NullLogger<MainWindowViewModel>.Instance);
        Assert.StartsWith(expected + "   |", vm.StatsText);
    }

    [Theory]
    [InlineData(@"C:\Desktop\Steam.lnk", "IconCategoryShortcut")]
    [InlineData(@"C:\Desktop\Отчёт.PDF", "IconCategoryPdf")]
    [InlineData(@"C:\Desktop\song.mp3", "IconCategoryMusic")]
    [InlineData(@"C:\Desktop\Projects", "IconCategoryFolder")]
    [InlineData("::{645FF040-5081-101B-9F08-00AA002F954E}", "IconCategoryBin")]
    [InlineData("::{20D04FE0-3AEA-1069-A2D8-08002B30309D}", "IconCategoryDesktop")]
    [InlineData(@"C:\Desktop\data.unknownext", "IconCategoryDocument")]
    public void ItemsGetADecorativeCategoryIcon(string identity, string file) => Assert.EndsWith(file, CategoryIcons.For(identity));

    [Fact]
    public void EveryCategoryIconReferencedByTheMapExistsInTheAssets()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "DesktopOrganizer.sln"))) root = root.Parent;
        Assert.NotNull(root);
        var icons = File.ReadAllText(Path.Combine(root.FullName, "src", "DesktopOrganizer.App", "Themes", "NeutralIcons.xaml"));
        foreach (var identity in new[] { "a.exe", "a.bat", "a.lnk", "a.url", "a.pdf", "a.docx", "a.txt", "a.xlsx", "a.pptx", "a.png", "a.mp4", "a.mp3", "a.zip",
                     "a.iso", "a.eml", "a.ics", "a.psd", "a.json", "folder", "::{645FF040}", "::{x}", "a.unknownext" })
            Assert.Contains($"x:Key=\"{CategoryIcons.For(identity)}\"", icons);
    }

    [Fact]
    public void RulesPageAddsAndRemovesMasksThroughTheGroupAndPersistsThem()
    {
        using var directory = new TestDirectory();
        var store = new JsonFenceStore(directory.DirectoryPath, NullLogger<JsonFenceStore>.Instance);
        using var vm = new MainWindowViewModel(store, NullLogger<MainWindowViewModel>.Instance);
        vm.CreateCommand.Execute(null);
        vm.OpenRulesCommand.Execute(null);
        Assert.True(vm.HasNoRules);
        Assert.Equal(vm.SelectedFence!.Id, vm.NewRuleFenceId);

        vm.NewRuleMask = "pdf; *.lnk";
        vm.AddRuleCommand.Execute(null);
        Assert.Equal(["*.pdf", "*.lnk"], vm.Rules.Select(r => r.Mask));
        Assert.Equal(["*.pdf", "*.lnk"], store.Load().Fences.Single().AutoSort);
        Assert.Equal("", vm.NewRuleMask);

        vm.NewRuleMask = "*.PDF"; // already present, any case
        vm.AddRuleCommand.Execute(null);
        Assert.Equal(2, vm.Rules.Count);

        vm.RemoveRuleCommand.Execute(vm.Rules[0]);
        Assert.Equal("*.lnk", Assert.Single(vm.Rules).Mask);
        Assert.Equal(["*.lnk"], store.Load().Fences.Single().AutoSort);
    }

    [Fact]
    public void RulesPageRejectsBadMasksWithoutChangingAnything()
    {
        using var directory = new TestDirectory();
        var store = new JsonFenceStore(directory.DirectoryPath, NullLogger<JsonFenceStore>.Instance);
        using var vm = new MainWindowViewModel(store, NullLogger<MainWindowViewModel>.Instance);
        vm.CreateCommand.Execute(null);
        vm.OpenRulesCommand.Execute(null);
        vm.NewRuleMask = "bad/mask";
        vm.AddRuleCommand.Execute(null);
        Assert.True(vm.HasError);
        Assert.Empty(vm.Rules);
        Assert.True(store.Load().Fences.Single().AutoSort.IsEmpty);
        vm.NewRuleMask = "";
        vm.AddRuleCommand.Execute(null);
        Assert.True(vm.HasError);
    }

    [Fact]
    public void ReadyMadeMaskFillsTheFieldAndIsAValidRule()
    {
        using var directory = new TestDirectory();
        var store = new JsonFenceStore(directory.DirectoryPath, NullLogger<JsonFenceStore>.Instance);
        using var vm = new MainWindowViewModel(store, NullLogger<MainWindowViewModel>.Instance);
        vm.CreateCommand.Execute(null);
        vm.OpenRulesCommand.Execute(null);
        vm.UseMaskCommand.Execute("*.exe; *.msi");
        Assert.Equal("*.exe; *.msi", vm.NewRuleMask);
        vm.AddRuleCommand.Execute(null);
        Assert.Equal(["*.exe", "*.msi"], store.Load().Fences.Single().AutoSort);
    }

    [Fact]
    public void RulePreviewIgnoresInvalidMasks()
    {
        using var directory = new TestDirectory();
        using var vm = ViewModel(directory);
        vm.OpenRulesCommand.Execute(null);
        vm.NewRuleMask = "a/b";
        Assert.Empty(vm.RulePreview);
        Assert.False(string.IsNullOrEmpty(vm.RulePreviewSummary));
    }

    [Fact]
    public void ResetAppliesTheNewGroupAppearanceInOneUpdate()
    {
        var updates = new List<FenceAppearance>();
        var editor = new FenceAppearanceViewModel((_, appearance) => updates.Add(appearance));
        editor.ResetAppearanceCommand.Execute(null);
        var applied = Assert.Single(updates);
        Assert.Equal(new Fence(Guid.NewGuid(), "New", 0, 0, 300, 240).Appearance, applied);
        Assert.Equal(new FenceAppearance("Segoe UI", 14, textColor: "#EDEDED", headerColor: "#18181B", headerOpacity: 88,
            bodyColor: "#141417", bodyOpacity: 68, borderColor: "#EDEDED", borderOpacity: 18), applied);
        Assert.False(editor.HasError);
    }

    [Fact]
    public void ThemePreferenceIsStoredAndOldFilesUseGraphite()
    {
        using var directory = new TestDirectory();
        var store = new JsonAppPreferences(directory.DirectoryPath, NullLogger<JsonAppPreferences>.Instance);
        Assert.Equal("dark", store.Load().Theme);
        store.Save(new AppPreferences(true, 0.2, 0.1, "en", AppPreferences.LightTheme));
        var loaded = store.Load();
        Assert.Equal(AppPreferences.LightTheme, loaded.Theme);
        Assert.Equal("en", loaded.Language);
        Assert.True(loaded.AutoExpandOnHover);
        File.WriteAllText(Path.Combine(directory.DirectoryPath, "settings.json"), """{"AutoExpandOnHover":true,"ExpandAnimationSeconds":0.2,"CollapseAnimationSeconds":0.1}""");
        Assert.Equal("dark", store.Load().Theme);
        Assert.Equal("dark", new AppPreferences(theme: "purple").Theme);
        foreach (var mode in new[] { "dark", "light", "system" })
        {
            store.Save(new AppPreferences(theme: mode));
            Assert.Equal(mode, store.Load().Theme);
        }
    }
}
