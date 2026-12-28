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
    private Mutex? _instanceMutex, _desktopLease;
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
            var noDesktop = bool.TryParse(builder.Configuration["NoDesktop"], out var isolated) && isolated;
            var dataDirectory = ResolveStorage(builder.Configuration["StorageDirectory"], noDesktop);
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
            if (noDesktop && restoreHidden) { Shutdown(2); return; }
            if (!noDesktop && (_desktopLease = DesktopSession.TryAcquire()) is null)
            {
                if (!quiet) MessageBox.Show(Texts.T("Рабочий стол уже занят другим экземпляром DesktopOrganizer."), "DesktopOrganizer");
                Shutdown(2);
                return;
            }
            if (!noDesktop && !restoreHidden) _dataDirectory = dataDirectory;
            if (restoreHidden)
            {
                bool Confirm(string path) => MessageBox.Show(
                    Texts.F("Нет подтверждения, что этот объект скрыл DesktopOrganizer. Сделать его видимым?\n{0}", path),
                    "DesktopOrganizer", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
                HiddenItemsRecoveryResult result;
                try { result = HiddenItemsRecovery.RestoreAll(dataDirectory, quiet ? null : Confirm); }
                catch (Exception)
                {
                    if (!quiet) MessageBox.Show(Texts.T("Не удалось проверить или записать журнал скрытых значков."), "DesktopOrganizer");
                    Shutdown(1);
                    return;
                }
                if (!quiet) MessageBox.Show(result.Failed.Count == 0
                    ? Texts.F("Скрытые ярлыки возвращены: {0}. Отсутствуют на диске: {1}.", result.Restored, result.Missing)
                    : Texts.F("Возвращено: {0}. Не удалось вернуть {1}:\n{2}", result.Restored, result.Failed.Count, string.Join("\n", result.Failed.Take(10))),
                    "DesktopOrganizer");
                Shutdown(result.Failed.Count == 0 ? 0 : 1);
                return;
            }
            RegisterServices(builder.Services, dataDirectory, noDesktop);

            _host = builder.Build();
            _logger = _host.Services.GetRequiredService<ILogger<App>>();
            await _host.StartAsync();

            if (noDesktop)
            {
                ShutdownMode = ShutdownMode.OnMainWindowClose;
                MainWindow = _host.Services.GetRequiredService<MainWindow>();
                MainWindow.Show();
                return;
            }

            var tray = _host.Services.GetRequiredService<TrayApplicationService>();
            tray.Start();
            var startInTray = bool.TryParse(builder.Configuration["StartInTray"], out var trayOnly) && trayOnly;
            if (!startInTray) tray.ShowWindow();
            var desktop = _host.Services.GetRequiredService<DesktopIntegrationService>();
            var vm = _host.Services.GetRequiredService<MainWindowViewModel>();
            var programSearch = _host.Services.GetRequiredService<ProgramShortcutSearch>();
            desktop.SearchRequested += anchor => Dispatcher.BeginInvoke(new Action(() => ShowProgramSearch(programSearch, anchor)));
            desktop.ConfigureFenceRequested += id => Dispatcher.BeginInvoke(new Action(() => { vm.SelectFenceForConfiguration(id); tray.ShowWindow(); }));
            desktop.CreateFenceRequested += () => Dispatcher.BeginInvoke(new Action(() => vm.CreateFenceFromDesktop()));
            desktop.DeleteFenceRequested += id => Dispatcher.BeginInvoke(new Action(() => vm.DeleteFenceById(id)));
            desktop.Start();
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

    internal static string ResolveStorage(string? directory, bool noDesktop)
    {
        var production = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopOrganizer");
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory ??
            (noDesktop ? Path.Combine(Path.GetTempPath(), "DesktopOrganizer.UI", Guid.NewGuid().ToString("N")) : production)));
        if (noDesktop && path.Equals(production, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("--NoDesktop requires separate --StorageDirectory.");
        return path;
    }

    internal static void RegisterServices(IServiceCollection services, string directory, bool noDesktop)
    {
        services.AddInfrastructure(directory, enableDesktop: !noDesktop);
        services.AddSingleton(provider => new SettingsViewModel(provider.GetService<IStartupRegistration>(),
            provider.GetRequiredService<ILogger<SettingsViewModel>>(), provider.GetRequiredService<IAppPreferencesStore>()));
        services.AddSingleton<MainWindowViewModel>();
        services.AddTransient<MainWindow>();
        if (noDesktop) return;

        services.AddSingleton<IStartupRegistration>(provider => new WindowsStartupRegistration(
            Path.Combine(AppContext.BaseDirectory, "DesktopOrganizer.App.exe"), provider.GetRequiredService<ILogger<WindowsStartupRegistration>>()));
        services.AddSingleton<Func<MainWindow>>(provider => provider.GetRequiredService<MainWindow>);
        services.AddSingleton<FenceBitmapRenderer>();
        services.AddSingleton<DesktopIntegrationService>();
        services.AddSingleton(provider => new WindowsTrayIcon(provider.GetRequiredService<ILogger<WindowsTrayIcon>>(),
            Path.Combine(AppContext.BaseDirectory, "Assets", "Branding", "tray.ico")));
        services.AddSingleton<TrayApplicationService>();
        services.AddSingleton<IDesktopIntegration>(provider => provider.GetRequiredService<DesktopIntegrationService>());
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
                _desktopLease?.Dispose();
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
            if (_dataDirectory is not null && _host?.Services.GetService<IDesktopIconService>() is DesktopIconService icons)
            {
                var recovery = icons.RestoreForLogoffAsync();
                if (!recovery.Wait(TimeSpan.FromMilliseconds(1200)))
                {
                    _logger?.LogWarning("Hidden recovery still pending at logoff");
                }
                else if (recovery.Result is { } result && (result.Restored != 0 || result.Failed.Count != 0))
                    _logger?.LogInformation("Session ending restored hidden items: Restored={Restored}; Missing={Missing}; Failed={Failed}",
                        result.Restored, result.Missing, result.Failed.Count);
            }
        }
        catch (Exception exception) { _logger?.LogError(exception, "Session ending cleanup failed"); }
        base.OnSessionEnding(e);
    }
}
