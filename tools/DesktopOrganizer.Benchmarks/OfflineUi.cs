using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using DesktopOrganizer.App.ViewModels;
using DesktopOrganizer.App.Views;
using DesktopOrganizer.Core.Localization;
using DesktopOrganizer.Core.Models;
using DesktopOrganizer.Core.Storage;
using Microsoft.Extensions.Logging.Abstractions;

/// <summary>STA layout only. No window activation, Shell, disk profile or desktop session.</summary>
internal sealed class OfflineUi : IFenceStore
{
    private readonly Fence _fixture = new(Guid.NewGuid(), "Fixture", -200, 30, 320, 220);
    public FenceLoadResult Load() => new([_fixture]);
    public void Save(IReadOnlyCollection<Fence> fences) { }

    internal static int Run()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        Program.LoadResources(app);
        var original = Texts.Language;
        using var vm = new MainWindowViewModel(new OfflineUi(), NullLogger<MainWindowViewModel>.Instance,
            settings: new SettingsViewModel(null, NullLogger<SettingsViewModel>.Instance));
        var window = new MainWindow(vm);
        var root = (FrameworkElement)window.Content;
        try
        {
            foreach (var (language, palette) in new[] { (Texts.Russian, "GraphiteDark"), (Texts.English, "NeutralLight") })
            {
                app.Resources.MergedDictionaries[0] = new ResourceDictionary
                    { Source = new Uri($"/DesktopOrganizer.App;component/Themes/{palette}.xaml", UriKind.Relative) };
                Texts.SetLanguage(language);
                foreach (var size in new[] { new Size(1180, 800), new Size(910, 480), new Size(683, 356) })
                {
                    void Layout()
                    {
                        app.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                        root.Measure(size);
                        root.Arrange(new Rect(size));
                        root.UpdateLayout();
                    }
                    vm.OpenOverviewCommand.Execute(null);
                    Layout();
                    var button = Descendants<Button>(root).Single(b => b.CommandParameter is Guid);
                    if (AutomationProperties.GetName(button) != "Fixture" || !button.Focusable || button.Command != vm.OpenFenceCommand)
                        throw new InvalidOperationException("Inaccessible group card.");
                    button.Command.Execute(button.CommandParameter);
                    Layout();
                    var title = Descendants<TextBlock>(root).Single(t => t.Name == "PreviewTitle");
                    foreach (var alignment in Enum.GetValues<FenceTitleAlignment>())
                    {
                        vm.AppearanceEditor.Alignment = alignment;
                        Layout();
                        if (title.HorizontalAlignment.ToString() != alignment.ToString()) throw new InvalidOperationException("Preview alignment.");
                    }
                    var label = Descendants<TextBlock>(root).Single(t => t.Name == "SelectionLabel");
                    vm.SelectedFence = null;
                    Layout();
                    if (label.Text != Texts.T("Выберите группу")) throw new InvalidOperationException("Missing empty selection.");
                    Texts.SetLanguage(language == Texts.Russian ? Texts.English : Texts.Russian);
                    Layout();
                    if (label.Text != Texts.T("Выберите группу")) throw new InvalidOperationException("Stale selection language.");
                    Texts.SetLanguage(language);
                    vm.SelectedFence = vm.Fences.Single();
                    Layout();
                    if (label.Text != "Fixture") throw new InvalidOperationException("Stale group name.");
                    vm.OpenRulesCommand.Execute(null);
                    Layout();
                    vm.OpenSettingsCommand.Execute(null);
                    Layout();
                }
            }
            Console.WriteLine("PASS: offline WPF pages, themes, card command and title alignment.");
            return 0;
        }
        finally { window.Close(); Texts.SetLanguage(original); }
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root)
    {
        if (root is T value) yield return value;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var item in Descendants<T>(VisualTreeHelper.GetChild(root, i))) yield return item;
    }
}
