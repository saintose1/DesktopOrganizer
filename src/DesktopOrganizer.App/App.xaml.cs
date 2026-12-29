using DesktopOrganizer.Core.Localization;
using DesktopOrganizer.Core.Updates;
using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using DesktopOrganizer.App.Themes;
using DesktopOrganizer.App.ViewModels;
using DesktopOrganizer.App.Views;
using DesktopOrganizer.Infrastructure;
using DesktopOrganizer.Infrastructure.Updates;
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
    private bool _ownsMutex, _sessionEnding;
    private ProgramSearchWindow? _searchWindow;
    private CancellationTokenSource? _activation;
    private DispatcherTimer? _updateTimer;
    private ProcessStartInfo? _pendingUpdateLaunch;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var maintenance = e.Args.Contains("--PrepareForMaintenance=true", StringComparer.OrdinalIgnoreCase);
        var applyPortableUpdate = e.Args.Contains("--ApplyPortableUpdate=true", StringComparer.OrdinalIgnoreCase);
        var quiet = maintenance || e.Args.Contains("--Quiet=true", StringComparer.OrdinalIgnoreCase);

        try
        {
            var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
            {
                Args = e.Args,
                ContentRootPath = AppContext.BaseDirectory
            });

            builder.Logging.ClearProviders();
            var noDesktop = bool.TryParse(builder.Configuration["NoDesktop"], out var isolated) && isolated;
            if (applyPortableUpdate)
            {
                await RunPortableUpdateAsync(builder.Configuration, quiet);
                return;
            }
            if (maintenance && (noDesktop || builder.Configuration["StorageDirectory"] is not null))
            {
                Shutdown((int)MaintenanceResult.Busy);
                return;
            }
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
            quiet |= bool.TryParse(builder.Configuration["Quiet"], out var silent) && silent;
            var startInTray = bool.TryParse(builder.Configuration["StartInTray"], out var trayOnly) && trayOnly;
            var endpoint = ProfileActivation.Name(storageKey, noDesktop);
            if (!_ownsMutex)
            {
                var activate = ShouldActivate(restoreHidden, maintenance, quiet, startInTray);
                if ((!quiet && restoreHidden) || (activate && !await ProfileActivation.RequestAsync(endpoint)))
                    MessageBox.Show(restoreHidden
                        ? Texts.T("Сначала закройте DesktopOrganizer через трей → «Выход»: он сам вернёт скрытые ярлыки.")
                        : Texts.T("DesktopOrganizer уже запущен для этой папки данных."), "DesktopOrganizer");
                Shutdown(restoreHidden || maintenance ? 2 : 0);
                return;
            }
            if (noDesktop && restoreHidden) { Shutdown(2); return; }
            if (!noDesktop && (_desktopLease = DesktopSession.TryAcquire(maintenance)) is null)
            {
                if (!quiet) MessageBox.Show(Texts.T("Рабочий стол уже занят другим экземпляром DesktopOrganizer."), "DesktopOrganizer");
                Shutdown(2);
                return;
            }
            if (maintenance)
            {
                Shutdown((int)await DesktopMaintenance.PrepareAsync(dataDirectory));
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
            RegisterServices(builder.Services, dataDirectory, noDesktop,
                armPendingUpdate: startInfo => _pendingUpdateLaunch = startInfo);

            _host = builder.Build();
            _logger = _host.Services.GetRequiredService<ILogger<App>>();
            await _host.StartAsync();

            if (noDesktop)
            {
                ShutdownMode = ShutdownMode.OnMainWindowClose;
                MainWindow = _host.Services.GetRequiredService<MainWindow>();
                MainWindow.Show();
                _ = ListenForActivationAsync(endpoint, () =>
                {
                    if (MainWindow is not { IsVisible: true } window) return false;
                    if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
                    window.Activate();
                    return true;
                });
                return;
            }

            PortableUpdateApplier.CleanupRetiredHooks(AppContext.BaseDirectory);
            if (builder.Configuration["CleanupUpdateDir"] is { Length: > 0 } cleanupDir)
                _ = PortableUpdateApplier.CleanupStagedDirectoryAsync(dataDirectory, cleanupDir);

            var tray = _host.Services.GetRequiredService<TrayApplicationService>();
            tray.Start();
            _ = ListenForActivationAsync(endpoint, tray.TryActivate);
            if (!startInTray) tray.ShowWindow();
            var desktop = _host.Services.GetRequiredService<DesktopIntegrationService>();
            var vm = _host.Services.GetRequiredService<MainWindowViewModel>();
            var settings = _host.Services.GetRequiredService<SettingsViewModel>();
            settings.UpdateAvailableDetected += release => Dispatcher.BeginInvoke(new Action(() =>
                tray.ShowUpdateNotification(release.Version.ToString())));
            StartUpdateScheduler(settings);
            var programSearch = _host.Services.GetRequiredService<ProgramShortcutSearch>();
            desktop.SearchRequested += anchor => Dispatcher.BeginInvoke(new Action(() => { if (tray.CanOpen) ShowProgramSearch(programSearch, anchor); }));
            desktop.ConfigureFenceRequested += id => Dispatcher.BeginInvoke(new Action(() => { if (!tray.CanOpen) return; vm.SelectFenceForConfiguration(id); tray.ShowWindow(); }));
            desktop.CreateFenceRequested += () => Dispatcher.BeginInvoke(new Action(() => { if (tray.CanOpen) vm.CreateFenceFromDesktop(); }));
            desktop.DeleteFenceRequested += id => Dispatcher.BeginInvoke(new Action(() => { if (tray.CanOpen) vm.DeleteFenceById(id); }));
            desktop.Start();
            _logger.LogInformation("DesktopOrganizer started");
        }
        catch (Exception exception)
        {
            _logger?.LogCritical(exception, "DesktopOrganizer failed to start");
            if (!quiet) MessageBox.Show(
                Texts.F("Не удалось запустить DesktopOrganizer.\n{0}", UiFailure.Describe(exception)),
                "DesktopOrganizer",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    internal static bool ShouldActivate(bool restore, bool maintenance, bool quiet, bool startInTray) =>
        !restore && !maintenance && !quiet && !startInTray;

    private async Task ListenForActivationAsync(string endpoint, Func<bool> show)
    {
        _activation = new();
        var token = _activation.Token;
        try
        {
            await ProfileActivation.ListenAsync(endpoint, cancellation => Dispatcher.InvokeAsync(() =>
            {
                if (_sessionEnding || Dispatcher.HasShutdownStarted || cancellation.IsCancellationRequested) return false;
                try { return show(); }
                catch (Exception error) { _logger?.LogWarning(error, "Window activation failed"); return false; }
            }, System.Windows.Threading.DispatcherPriority.Normal, cancellation).Task, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) { _logger?.LogWarning(error, "Window activation listener unavailable"); }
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

    internal static void RegisterServices(IServiceCollection services, string directory, bool noDesktop, Action<ProcessStartInfo>? armPendingUpdate = null)
    {
        services.AddInfrastructure(directory, enableDesktop: !noDesktop);
        services.AddSingleton(provider => new SettingsViewModel(
            provider.GetService<IStartupRegistration>(),
            provider.GetRequiredService<ILogger<SettingsViewModel>>(),
            provider.GetRequiredService<IAppPreferencesStore>(),
            provider.GetService<IAppUpdater>(),
            confirmInstall: release => MessageBox.Show(
                Texts.F("Установить обновление DesktopOrganizer {0}?\n\nПриложение закроется, восстановит значки и запустит установку новой версии.", release.Version),
                "DesktopOrganizer",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question,
                MessageBoxResult.Yes) == MessageBoxResult.Yes,
            handoffInstall: noDesktop || armPendingUpdate is null
                ? null
                : prepared =>
                {
                    var tray = provider.GetRequiredService<TrayApplicationService>();
                    var startInfo = GitHubAppUpdater.BuildLaunchStartInfo(
                        prepared,
                        InstallKindDetector.NormalizeDirectory(AppContext.BaseDirectory),
                        Environment.ProcessId,
                        Texts.Language);
                    return tray.ExitForUpdateAsync(() => armPendingUpdate(startInfo));
                }));
        services.AddSingleton<MainWindowViewModel>();
        services.AddTransient<MainWindow>();
        if (noDesktop) return;

        services.AddSingleton<IStartupRegistration>(provider => new WindowsStartupRegistration(
            Path.Combine(AppContext.BaseDirectory, "DesktopOrganizer.App.exe"), provider.GetRequiredService<ILogger<WindowsStartupRegistration>>())
        {
            ConfirmRebind = stale => MessageBox.Show(stale
                ? Texts.T("Предыдущая копия DesktopOrganizer недоступна. Запускать эту копию вместе с Windows?")
                : Texts.T("Автозапуск занят другой командой. Заменить её запуском этой копии DesktopOrganizer?"),
                "DesktopOrganizer", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes
        });
        services.AddSingleton<Func<MainWindow>>(provider => provider.GetRequiredService<MainWindow>);
        services.AddSingleton<FenceBitmapRenderer>();
        services.AddSingleton<DesktopIntegrationService>();
        services.AddSingleton(provider => new WindowsTrayIcon(provider.GetRequiredService<ILogger<WindowsTrayIcon>>(),
            Path.Combine(AppContext.BaseDirectory, "Assets", "Branding", "tray.ico")));
        services.AddSingleton<TrayApplicationService>();
        services.AddSingleton<IDesktopIntegration>(provider => provider.GetRequiredService<DesktopIntegrationService>());
    }

    private void StartUpdateScheduler(SettingsViewModel settings)
    {
        _updateTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(5) };
        _updateTimer.Tick += (_, _) =>
        {
            if (_updateTimer is null) return;
            _updateTimer.Interval = TimeSpan.FromHours(6);
            if (_sessionEnding || !settings.CheckForUpdates) return;
            _ = settings.CheckForUpdatesAsync(automatic: true);
        };
        _updateTimer.Start();
    }

    private async Task RunPortableUpdateAsync(IConfiguration configuration, bool quiet)
    {
        try
        {
            var dataDirectory = ResolveStorage(configuration["StorageDirectory"], noDesktop: false);
            var preferences = new JsonAppPreferences(dataDirectory, Microsoft.Extensions.Logging.Abstractions.NullLogger<JsonAppPreferences>.Instance).Load();
            Texts.SetLanguage(preferences.Language);
        }
        catch (Exception) { Texts.SetLanguage(null); }

        var source = configuration["UpdateSource"];
        var target = configuration["UpdateTarget"];
        _ = int.TryParse(configuration["WaitPid"], out var waitPid);
        try
        {
            if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(target))
                throw new ArgumentException("Missing update source or target.");
            var targetExe = await PortableUpdateApplier.ApplyAsync(
                source,
                target,
                waitPid,
                expectedSourceDirectory: AppContext.BaseDirectory);
            var relaunch = new ProcessStartInfo(targetExe)
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(targetExe)!
            };
            relaunch.ArgumentList.Add($"--CleanupUpdateDir={source}");
            using var started = Process.Start(relaunch);
            Shutdown(0);
        }
        catch (Exception error)
        {
            if (!quiet)
                MessageBox.Show(
                    Texts.F("Не удалось применить обновление. Предыдущая версия сохранена.\n{0}", UiFailure.Describe(error)),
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
        var pendingUpdate = _pendingUpdateLaunch;
        _pendingUpdateLaunch = null;
        try
        {
            _updateTimer?.Stop();
            _updateTimer = null;
            _activation?.Cancel();
            _activation?.Dispose();
            _logger?.LogInformation("DesktopOrganizer shutting down");
            if (!_sessionEnding) _host?.Services.GetService<MainWindowViewModel>()?.FlushAppearanceChanges();
            _host?.Services.GetService<TrayApplicationService>()?.Dispose();
            _host?.Services.GetService<DesktopIntegrationService>()?.Dispose();
            if (!_sessionEnding) _host?.StopAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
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
                if (pendingUpdate is not null && !_sessionEnding)
                {
                    try { using var started = Process.Start(pendingUpdate); }
                    catch (Exception error)
                    {
                        MessageBox.Show(
                            Texts.F("Не удалось запустить установщик обновления.\n{0}", UiFailure.Describe(error)),
                            "DesktopOrganizer",
                            MessageBoxButton.OK,
                            MessageBoxImage.Error);
                    }
                }
                base.OnExit(e);
            }
        }
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        base.OnSessionEnding(e);
        if (e.Cancel || _sessionEnding || _dataDirectory is null) return;
        _sessionEnding = true;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            _host?.Services.GetService<TrayApplicationService>()?.AllowSessionExit();
            _host?.Services.GetService<DesktopIntegrationService>()?.RestoreForSessionEnding(deadline.Token);
        }
        catch (Exception exception) { _logger?.LogError(exception, "Session cleanup incomplete. Recovery retained"); }
    }
}
