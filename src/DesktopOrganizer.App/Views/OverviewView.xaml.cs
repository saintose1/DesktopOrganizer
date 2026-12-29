using System.Windows;
using System.Windows.Controls;
using DesktopOrganizer.App.ViewModels;

namespace DesktopOrganizer.App.Views;

public partial class OverviewView : UserControl
{
    public OverviewView() => InitializeComponent();

    /// <summary>The new group is shown where it can be edited.</summary>
    private void OnCreate(object sender, RoutedEventArgs args)
    {
        if (DataContext is MainWindowViewModel viewModel && viewModel.CreateCommand.CanExecute(null)) viewModel.OpenFencesCommand.Execute(null);
    }
}
