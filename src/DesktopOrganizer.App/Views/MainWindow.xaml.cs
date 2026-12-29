using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using DesktopOrganizer.Infrastructure.Interop;
using DesktopOrganizer.App.ViewModels;

namespace DesktopOrganizer.App.Views;

public partial class MainWindow : Window
{
    public MainWindow(MainWindowViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        SourceInitialized += (_, _) => { Themes.ThemeManager.UpdateChrome(this); FitWindow(); };
        DpiChanged += (_, _) => Dispatcher.InvokeAsync(FitWindow);
        LocationChanged += (_, _) => FitWindow();
        SizeChanged += (_, _) => Sidebar.Width = new GridLength(ActualWidth < 980 ? 160 : 236);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.K || Keyboard.Modifiers != ModifierKeys.Control) return;
            e.Handled = true;
            viewModel.OpenOverviewCommand.Execute(null);
            Dispatcher.InvokeAsync(() => { Overview.SearchBox.Focus(); Overview.SearchBox.SelectAll(); });
        };
    }

    internal static Size Available(int width, int height, DpiScale dpi) =>
        new(Math.Floor(width / dpi.DpiScaleX), Math.Floor(height / dpi.DpiScaleY));

    private void FitWindow()
    {
        if (WindowState != WindowState.Normal ||
            DesktopShell.WindowWorkArea(new WindowInteropHelper(this).Handle) is not { } work) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        var size = Available(work.Width, work.Height, dpi);
        MinWidth = Math.Min(840, size.Width);
        MinHeight = Math.Min(560, size.Height);
        if (Width > size.Width) Width = size.Width;
        if (Height > size.Height) Height = size.Height;
        if (!IsLoaded)
        {
            Left = work.X / dpi.DpiScaleX + (size.Width - Width) / 2;
            Top = work.Y / dpi.DpiScaleY + (size.Height - Height) / 2;
        }
    }
    private void CloseWindow(object sender, RoutedEventArgs args) => Close();
    private void MinimizeWindow(object sender, RoutedEventArgs args) => SystemCommands.MinimizeWindow(this);
    private void ToggleMaximizeWindow(object sender, RoutedEventArgs args)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }
}
