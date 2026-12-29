using System.IO;
using System.Windows;
using System.Windows.Controls;
using DesktopOrganizer.App.ViewModels;
using DesktopOrganizer.Core.Localization;
namespace DesktopOrganizer.App.Views;
public sealed class GroupDetailsConverter : System.Windows.Data.IMultiValueConverter
{
    public object Convert(object[] values, Type type, object parameter, System.Globalization.CultureInfo culture) =>
        values[0] is Core.Models.Fence f ? $"{MainWindowViewModel.IconsText(f.Icons.Length)} · {f.Width:0} × {f.Height:0}" : "";
    public object[] ConvertBack(object value, Type[] types, object parameter, System.Globalization.CultureInfo culture) =>
        throw new NotSupportedException();
}

public partial class FencesView : UserControl
{
    public FencesView() => InitializeComponent();

    private void OnMoveSharedShortcuts(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel model || !model.HasSharedShortcuts) return;
        var paths = model.PrepareSharedShortcuts();
        var prompt = Texts.F("Перенести эти ярлыки или завершить прерванный перенос на личный рабочий стол? Они исчезнут с рабочих столов других учётных записей. Привязки к группам сохранятся.\n\n{0}", string.Join("\n", paths.Select(Path.GetFileName)));
        if (MessageBox.Show(Window.GetWindow(this), prompt, Texts.T("Исправить общие ярлыки"),
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
            model.MoveSharedShortcuts(paths);
    }
}
