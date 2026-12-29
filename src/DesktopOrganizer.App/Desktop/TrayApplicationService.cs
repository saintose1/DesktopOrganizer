using DesktopOrganizer.Core.Localization;
using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using DesktopOrganizer.App.ViewModels;
using DesktopOrganizer.App.Views;
using DesktopOrganizer.Infrastructure.Interop;
using Microsoft.Extensions.Logging;

namespace DesktopOrganizer.App.Desktop;

/// <summary>
/// Presentation adapter. The settings window exists only while it is shown: closing it to the tray releases
/// the WPF visual tree (most of the process memory); the DI-owned view models keep all state.
/// </summary>
public sealed class TrayApplicationService : IDisposable
{
    private readonly Func<MainWindow> _createWindow;
    private readonly MainWindowViewModel _viewModel;
    private readonly WindowsTrayIcon _tray;
    private readonly TrayLifetimeViewModel _lifetime;
    private readonly ILogger<TrayApplicationService> _logger;
    private MainWindow? _window;
    private bool _releasing, _started;
    private readonly DispatcherTimer _retry = new();
    private readonly DesktopIntegrationService _desktop;
    private int _failures;
    internal static int RetrySeconds(int failures) => 1 << Math.Clamp(failures - 1, 0, 5);
    public TrayApplicationService(Func<MainWindow> createWindow, MainWindowViewModel viewModel, WindowsTrayIcon tray,
        DesktopIntegrationService desktop, ILogger<TrayApplicationService> logger)
    {
        _desktop = desktop;
        _createWindow = createWindow; _viewModel = viewModel; _tray = tray; _logger = logger;
        _lifetime = new(Show, Release, async () =>
        {
            if (!_viewModel.FlushAppearanceChanges())
                throw new ExitBlockedException(ExitBlock.Appearance);
            if (_window is not null) _window.IsEnabled = false;
            try
            {
                await desktop.PrepareExitAsync();
                if (desktop.RecoveryPending)
                    MessageBox.Show(Texts.T("Не все значки удалось вернуть. Журналы сохранены. После выхода запустите DesktopOrganizer.App.exe --RestoreHidden=true для проверки скрытых файлов и откройте приложение для повтора размещения."),
                        "DesktopOrganizer", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally { if (_window is not null) _window.IsEnabled = true; }
        }, () => Application.Current.Shutdown(desktop.RecoveryPending ? 1 : 0), error =>
        {
            logger.LogError(error, "Graceful tray exit failed; application remains running");
            if (_window is { IsVisible: true } owner)
                MessageBox.Show(owner, Texts.T("Не удалось завершить работу безопасно. Приложение продолжает работать.\n") + UiFailure.Describe(error),
                    "DesktopOrganizer", MessageBoxButton.OK, MessageBoxImage.Error);
            else MessageBox.Show(Texts.T("Не удалось завершить работу безопасно. Приложение продолжает работать.\n") + UiFailure.Describe(error),
                "DesktopOrganizer", MessageBoxButton.OK, MessageBoxImage.Error);
        });
    }
    public void Start()
    {
        if (_started) return;
        _started = true;
        _retry.Tick += RetryRegistration;
        _tray.RegistrationChanged += OnRegistrationChanged;
        _tray.RestoreRequested += OnRestore;
        _tray.RecoverGroupsRequested += OnRecoverGroups;
        _tray.OpenRequested += OnOpen;
        _tray.BalloonClicked += OnBalloonClicked;
        _tray.ExitRequested += OnExit;
        _tray.Start();
        if (_window is null) _viewModel.SetViewOpen(false);
    }

    public void ShowUpdateNotification(string version)
    {
        if (!_started || !_lifetime.CanOpen) return;
        _tray.ShowNotification(
            Texts.F("Доступно обновление {0}", version),
            Texts.T("Вышла новая версия DesktopOrganizer. Нажмите, чтобы открыть настройки и установить обновление."));
    }

    public Task<bool> ExitForUpdateAsync(Action armPendingUpdate) =>
        _lifetime.ExitForUpdateAsync(async () =>
        {
            if (!_viewModel.FlushAppearanceChanges())
                throw new ExitBlockedException(ExitBlock.Appearance);
            if (_window is not null) _window.IsEnabled = false;
            try
            {
                await _desktop.PrepareExitAsync();
                if (_desktop.RecoveryPending)
                {
                    MessageBox.Show(
                        Texts.T("Не все значки удалось вернуть, поэтому обновление не запущено. Журналы сохранены. После выхода запустите DesktopOrganizer.App.exe --RestoreHidden=true для проверки скрытых файлов."),
                        "DesktopOrganizer", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return false;
                }
                armPendingUpdate();
                return true;
            }
            finally { if (_window is not null) _window.IsEnabled = true; }
        });

    private void OnBalloonClicked()
    {
        if (!_lifetime.CanOpen) return;
        _viewModel.OpenSettingsCommand.Execute(null);
        _lifetime.Open();
    }
    private void OnRecoverGroups()
    {
        if (!_lifetime.CanOpen) return;
        _desktop.RestoreVisibility();
        _desktop.RecoverGroups();
    }
    private void OnRestore()
    {
        if (_lifetime.CanOpen) _desktop.RestoreVisibility();
    }
    private void RetryRegistration(object? sender, EventArgs e)
    {
        _retry.Stop();
        if (_started) _tray.RefreshRegistration();
    }
    private void OnRegistrationChanged()
    {
        _retry.Stop();
        if (_tray.Registered) { _failures = 0; return; }
        _releasing = false;
        _retry.Interval = TimeSpan.FromSeconds(RetrySeconds(++_failures));
        _retry.Start();
        if (_failures == 3) _lifetime.Open();
    }
    public void ShowWindow() => _lifetime.Open();
    internal bool TryActivate()
    {
        if (!_started || !_lifetime.CanOpen) return false;
        _releasing = false;
        ShowWindow();
        return _window?.IsVisible == true;
    }
    private void Show()
    {
        _viewModel.SetViewOpen(true);
        if (_window is null)
        {
            _window = _createWindow();
            _window.Closing += OnClosing;
            _window.Closed += OnClosed;
            Application.Current.MainWindow = _window;
        }
        if (!_window.IsVisible) _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate(); _window.Focus();
    }
    // Close-to-tray: the window is destroyed (not hidden) once the Closing event has returned.
    private void Release()
    {
        if (_window is null) return;
        _viewModel.FlushAppearanceChanges();
        _releasing = true;
        var window = _window;
        window.Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() => { if (_releasing && _window == window) window.Close(); }));
    }
    private void OnClosing(object? sender, CancelEventArgs args)
    {
        if (!_tray.Registered && !_lifetime.IsExiting)
        {
            args.Cancel = true;
            if (_lifetime.CanOpen) OnExit();
            return;
        }
        if (_releasing) return;
        args.Cancel = !_lifetime.RequestWindowClose();
    }
    private void OnClosed(object? sender, EventArgs args)
    {
        if (sender is MainWindow window) { window.Closing -= OnClosing; window.Closed -= OnClosed; window.DataContext = null; }
        _window = null; _releasing = false;
        _viewModel.SetViewOpen(false);
        if (Application.Current is { } app && ReferenceEquals(app.MainWindow, sender)) app.MainWindow = null;
        _logger.LogInformation("Settings window released to tray; managed heap {Megabytes:N0} MB", GC.GetTotalMemory(false) / 1048576.0);
    }
    private void OnOpen() => _lifetime.Open();
    private void OnExit() => Application.Current.Dispatcher.BeginInvoke(DispatcherPriority.Normal,
        new Action(async () => await _lifetime.ExitAsync())); // Finish native menu callback before destroying its owner.
    internal bool CanOpen => _lifetime.CanOpen;
    public void AllowSessionExit() => _lifetime.AllowSessionExit();
    public void Dispose()
    {
        if (_window is not null) { _window.Closing -= OnClosing; _window.Closed -= OnClosed; }
        _started = false;
        _retry.Stop();
        _retry.Tick -= RetryRegistration;
        _tray.RegistrationChanged -= OnRegistrationChanged;
        _tray.RestoreRequested -= OnRestore;
        _tray.RecoverGroupsRequested -= OnRecoverGroups;
        _tray.OpenRequested -= OnOpen; _tray.BalloonClicked -= OnBalloonClicked; _tray.ExitRequested -= OnExit;
        _tray.Dispose();
    }
}
