using DesktopOrganizer.Core.Localization;
using System.Windows;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using DesktopOrganizer.App.Themes;
using DesktopOrganizer.App.ViewModels;
using DesktopOrganizer.App.Views;
using DesktopOrganizer.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Configuration;
using DesktopOrganizer.App.Desktop;
using DesktopOrganizer.Core.Desktop;
using DesktopOrganizer.Infrastructure.Interop;
using DesktopOrganizer.Infrastructure.Settings;

namespace DesktopOrganizer.App;

public partial class App : Application
{
    private IHost? _host;
    private ILogger<App>? _logger;
    private string? _dataDirectory;
    private Mutex? _instanceMutex;
    private bool _ownsMutex;
    private ProgramSearchWindow? _searchWindow;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        try
        {
            var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
            {
                Args = e.Args,
                ContentRootPath = AppContext.BaseDirectory
            });

            builder.Logging.ClearProviders();
            var dataDirectory = Path.GetFullPath(builder.Configuration["StorageDirectory"] ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopOrganizer"));
            _dataDirectory = dataDirectory;
            // Interface language first, so even the earliest message boxes use it.
            try
            {
                var preferences = new JsonAppPreferences(dataDirectory, Microsoft.Extensions.Logging.Abstractions.NullLogger<JsonAppPreferences>.Instance).Load();
                Texts.SetLanguage(preferences.Language);
                ThemeManager.Apply(preferences.Theme);
            }
            catch (Exception) { Texts.SetLanguage(null); ThemeManager.Apply(null); } // unreadable settings: follow Windows; Settings reports the error
            var storageKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(dataDirectory.ToUpperInvariant())));
            _instanceMutex = new Mutex(true, $"Local\\DesktopOrganizer-{storageKey}", out _ownsMutex);
            var restoreHidden = bool.TryParse(builder.Configuration["RestoreHidden"], out var restore) && restore;
            var quiet = bool.TryParse(builder.Configuration["Quiet"], out var silent) && silent;
            if (!_ownsMutex)
            {
                if (!quiet) MessageBox.Show(restoreHidden
                    ? Texts.T("Сначала закройте DesktopOrganizer через трей → «Выход»: он сам вернёт скрытые ярлыки.")
                    : Texts.T("DesktopOrganizer уже запущен для этой папки данных."), "DesktopOrganizer");
                Shutdown(restoreHidden ? 2 : 0);
                return;
            }
            if (restoreHidden)
            {
                // Recovery without Explorer automation: un-hide every journaled item and exit (used by the uninstaller).
                var result = HiddenItemsRecovery.RestoreAll(dataDirectory);
                if (!quiet) MessageBox.Show(result.Failed.Count == 0
                    ? Texts.F("Скрытые ярлыки возвращены: {0}. Отсутствуют на диске: {1}.", result.Restored, result.Missing)
                    : Texts.F("Возвращено: {0}. Не удалось вернуть {1}:\n{2}", result.Restored, result.Failed.Count, string.Join("\n", result.Failed.Take(10))),
                    "DesktopOrganizer");
                Shutdown(result.Failed.Count == 0 ? 0 : 1);
                return;
            }
            builder.Services.AddInfrastructure(dataDirectory);
            builder.Services.AddSingleton<IStartupRegistration>(provider => new WindowsStartupRegistration(
                Path.Combine(AppContext.BaseDirectory, "DesktopOrganizer.App.exe"), provider.GetRequiredService<ILogger<WindowsStartupRegistration>>()));
            builder.Services.AddSingleton<SettingsViewModel>();
            builder.Services.AddSingleton<MainWindowViewModel>();
            builder.Services.AddTransient<MainWindow>(); // created on open, released on close-to-tray
            builder.Services.AddSingleton<Func<MainWindow>>(provider => provider.GetRequiredService<MainWindow>);
            builder.Services.AddSingleton<FenceBitmapRenderer>();
            builder.Services.AddSingleton<DesktopIntegrationService>();
            builder.Services.AddSingleton(provider => new WindowsTrayIcon(provider.GetRequiredService<ILogger<WindowsTrayIcon>>(),
                Path.Combine(AppContext.BaseDirectory, "Assets", "Branding", "tray.ico")));
            builder.Services.AddSingleton<TrayApplicationService>();
            builder.Services.AddSingleton<IDesktopIntegration>(provider => provider.GetRequiredService<DesktopIntegrationService>());

            _host = builder.Build();
            _logger = _host.Services.GetRequiredService<ILogger<App>>();
            await _host.StartAsync();

            var tray = _host.Services.GetRequiredService<TrayApplicationService>();
            tray.Start();
            var startInTray = bool.TryParse(builder.Configuration["StartInTray"], out var trayOnly) && trayOnly;
            if (!startInTray) tray.ShowWindow();
            // --NoDesktop=true opens only the window (GUI checks next to a running instance never touch Explorer).
            if (!bool.TryParse(builder.Configuration["NoDesktop"], out var noDesktop) || !noDesktop)
            {
                var desktop = _host.Services.GetRequiredService<DesktopIntegrationService>();
                var vm = _host.Services.GetRequiredService<MainWindowViewModel>();
                var programSearch = _host.Services.GetRequiredService<ProgramShortcutSearch>();
                desktop.SearchRequested += anchor => Dispatcher.BeginInvoke(new Action(() => ShowProgramSearch(programSearch, anchor)));
                desktop.ConfigureFenceRequested += id => Dispatcher.BeginInvoke(new Action(() => { vm.SelectFenceForConfiguration(id); tray.ShowWindow(); }));
                desktop.CreateFenceRequested += () => Dispatcher.BeginInvoke(new Action(() => vm.CreateFenceFromDesktop()));
                desktop.DeleteFenceRequested += id => Dispatcher.BeginInvoke(new Action(() => vm.DeleteFenceById(id)));
                desktop.Start();
            }
            if (startInTray)
            {
                _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle, new Action(() =>
                {
                    GC.Collect(2, GCCollectionMode.Optimized, blocking: false);
                    DesktopShell.TrimWorkingSet();
                }));
            }
            _logger.LogInformation("DesktopOrganizer started");
        }
        catch (Exception exception)
        {
            _logger?.LogCritical(exception, "DesktopOrganizer failed to start");
            MessageBox.Show(
                Texts.F("Не удалось запустить DesktopOrganizer.\n{0}", exception.Message),
                "DesktopOrganizer",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private void ShowProgramSearch(ProgramShortcutSearch search, DesktopPoint anchor)
    {
        if (_searchWindow is not null) { _searchWindow.Activate(); return; }
        _searchWindow = new ProgramSearchWindow(new ProgramSearchViewModel(search), anchor);
        _searchWindow.Closed += (_, _) => _searchWindow = null;
        _searchWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _logger?.LogInformation("DesktopOrganizer shutting down");
            _host?.Services.GetService<MainWindowViewModel>()?.FlushAppearanceChanges();
            _host?.Services.GetService<TrayApplicationService>()?.Dispose();
            _host?.Services.GetService<DesktopIntegrationService>()?.Dispose();
            _host?.StopAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        }
        catch (Exception exception)
        {
            _logger?.LogError(exception, "Error while stopping the application host");
        }
        finally
        {
            try { _host?.Dispose(); }
            catch (Exception exception) { _logger?.LogError(exception, "Resource cleanup failed"); }
            finally
            {
                if (_ownsMutex) _instanceMutex?.ReleaseMutex();
                _instanceMutex?.Dispose();
                base.OnExit(e);
            }
        }
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        try
        {
            _host?.Services.GetService<TrayApplicationService>()?.AllowSessionExit();
            _host?.Services.GetService<DesktopIntegrationService>()?.RestoreForSessionEnding();
            if (_dataDirectory is not null)
            {
                var result = HiddenItemsRecovery.RestoreAll(_dataDirectory);
                if (result.Restored != 0 || result.Failed.Count != 0)
                    _logger?.LogInformation("Session ending restored hidden items: Restored={Restored}; Missing={Missing}; Failed={Failed}",
                        result.Restored, result.Missing, result.Failed.Count);
            }
        }
        catch (Exception exception) { _logger?.LogError(exception, "Session ending cleanup failed"); }
        base.OnSessionEnding(e);
    }
}
