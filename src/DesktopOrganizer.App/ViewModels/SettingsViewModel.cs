using System.ComponentModel;
using System.Diagnostics;
using DesktopOrganizer.App.Commands;
using DesktopOrganizer.App.Themes;
using DesktopOrganizer.Core.Localization;
using DesktopOrganizer.Core.Updates;
using DesktopOrganizer.Infrastructure.Settings;
using Microsoft.Extensions.Logging;

namespace DesktopOrganizer.App.ViewModels;

public sealed class SettingsViewModel : ObservableObject, IDisposable
{
    private readonly IStartupRegistration? _startup;
    private readonly ILogger<SettingsViewModel> _logger;
    private readonly IAppPreferencesStore? _preferences;
    private readonly IAppUpdater? _updater;
    private readonly Func<UpdateRelease, bool>? _confirmInstall;
    private readonly Func<PreparedUpdate, Task<bool>>? _handoffInstall;

    private bool _isEnabled;
    private AppPreferences _currentPreferences = new();
    private string _error = "";
    private bool _startupUnavailable;
    private string? _feedbackError;

    private UpdateCheckStatus _updateStatus = UpdateCheckStatus.Idle;
    private UpdateRelease? _availableUpdate;
    private AppVersion? _notifiedVersion;
    private bool _bannerDismissed;
    private string _updateError = "";
    private double _downloadProgressPercent;
    private bool _isDownloadIndeterminate;
    private string _downloadProgressText = "";
    private CancellationTokenSource? _updateCts;
    private bool _disposed;

    public event Action<UpdateRelease>? UpdateAvailableDetected;

    public bool AutoExpandOnHover
    {
        get => _currentPreferences.AutoExpandOnHover;
        set
        {
            if (value == AutoExpandOnHover) return;
            try { SavePreferences(WithPreferences(autoExpandOnHover: value)); }
            catch (Exception error) { ReportPreferences(error); }
            OnPropertyChanged();
        }
    }

    public double ExpandAnimationSeconds
    {
        get => _currentPreferences.ExpandAnimationSeconds;
        set
        {
            if (value == ExpandAnimationSeconds) return;
            try { SavePreferences(WithPreferences(expandAnimationSeconds: value)); }
            catch (Exception error) { ReportPreferences(error); }
            OnPropertyChanged();
        }
    }

    public double CollapseAnimationSeconds
    {
        get => _currentPreferences.CollapseAnimationSeconds;
        set
        {
            if (value == CollapseAnimationSeconds) return;
            try { SavePreferences(WithPreferences(collapseAnimationSeconds: value)); }
            catch (Exception error) { ReportPreferences(error); }
            OnPropertyChanged();
        }
    }

    public bool IsRussian { get => Texts.Language == Texts.Russian; set { if (value) SetLanguage(Texts.Russian); } }
    public bool IsEnglish { get => Texts.Language == Texts.English; set { if (value) SetLanguage(Texts.English); } }

    /// <summary>Hide icons even while the pointer remains over a just-collapsed group.</summary>
    public bool ConcealCollapsedItems
    {
        get => _currentPreferences.ConcealCollapsedItems;
        set
        {
            if (value == ConcealCollapsedItems) return;
            try { SavePreferences(WithPreferences(concealCollapsedItems: value)); }
            catch (Exception error) { ReportPreferences(error); }
            OnPropertyChanged();
        }
    }

    /// <summary>Check GitHub Releases automatically in the background.</summary>
    public bool CheckForUpdates
    {
        get => _currentPreferences.CheckForUpdates;
        set
        {
            if (value == CheckForUpdates) return;
            try { SavePreferences(WithPreferences(checkForUpdates: value)); }
            catch (Exception error) { ReportPreferences(error); }
            OnPropertyChanged();
        }
    }

    public bool IsThemeSystem { get => _currentPreferences.Theme == AppPreferences.SystemTheme; set { if (value) SetTheme(AppPreferences.SystemTheme); } }
    public bool IsThemeLight { get => _currentPreferences.Theme == AppPreferences.LightTheme; set { if (value) SetTheme(AppPreferences.LightTheme); } }
    public bool IsThemeDark { get => _currentPreferences.Theme == AppPreferences.DarkTheme; set { if (value) SetTheme(AppPreferences.DarkTheme); } }

    public string Error { get => _error; private set { if (SetProperty(ref _error, value)) OnPropertyChanged(nameof(HasError)); } }
    public bool HasError => Error.Length != 0;
    public bool CanChangeStartup => _startup is not null && !_startupUnavailable;

    public bool IsStartupEnabled
    {
        get => _isEnabled;
        set
        {
            if (_startup is null || _startupUnavailable || value == _isEnabled) return;
            try { _startup.SetEnabled(value); _isEnabled = _startup.IsEnabled(); Error = ""; }
            catch (Exception error) { Report(error); }
            // Revert the toggle on failed writes, even when the backing field did not change.
            OnPropertyChanged();
        }
    }

    public string? FeedbackError { get => _feedbackError; private set => SetProperty(ref _feedbackError, value); }

    public string CurrentVersionText =>
        (_updater?.CurrentVersion ?? AppVersion.FromSystemVersion(typeof(SettingsViewModel).Assembly.GetName().Version)).ToString();

    public string InstallKindText => (_updater?.InstallKind ?? InstallKind.Portable) == InstallKind.Installed
        ? Texts.T("Установленная версия")
        : Texts.T("Переносимая версия (ZIP)");

    public string VersionSummaryText => $"{CurrentVersionText} · {InstallKindText}";

    public UpdateCheckStatus UpdateStatus
    {
        get => _updateStatus;
        private set
        {
            if (!SetProperty(ref _updateStatus, value)) return;
            NotifyUpdateStateChanged();
        }
    }

    public UpdateRelease? AvailableUpdate
    {
        get => _availableUpdate;
        private set
        {
            if (!SetProperty(ref _availableUpdate, value)) return;
            NotifyAvailableUpdateChanged();
        }
    }

    public bool HasAvailableUpdate => AvailableUpdate is not null;
    public bool ShowUpdateBanner => HasAvailableUpdate && !_bannerDismissed;
    public string AvailableVersionText => AvailableUpdate?.Version.ToString() ?? "";
    public string AvailableVersionHeader => AvailableUpdate is { } release ? Texts.F("Доступна версия {0}", release.Version) : "";
    public string AvailableReleaseSummary => AvailableUpdate is { } release ? GitHubReleaseParser.SummarizeReleaseNotes(release.ReleaseNotes) : "";
    public bool HasAvailableReleaseSummary => AvailableReleaseSummary.Length > 0;
    public string UpdateBannerText => AvailableUpdate is { } release ? Texts.F("Доступно обновление DesktopOrganizer {0}", release.Version) : "";

    public bool IsCheckingForUpdates => UpdateStatus == UpdateCheckStatus.Checking;
    public bool IsDownloadingUpdate => UpdateStatus is UpdateCheckStatus.Downloading or UpdateCheckStatus.Verifying;
    public bool IsInstallingUpdate => UpdateStatus == UpdateCheckStatus.Installing;
    public bool IsUpdateBusy => UpdateStatus is UpdateCheckStatus.Checking or UpdateCheckStatus.Downloading or UpdateCheckStatus.Verifying or UpdateCheckStatus.Installing;
    public bool CanInstallUpdate => _updater is { CanSelfUpdate: true } && AvailableUpdate is not null && !IsUpdateBusy;
    public bool ShowInstallButton => HasAvailableUpdate && !IsDownloadingUpdate && !IsInstallingUpdate && _updater?.CanSelfUpdate == true;
    public bool HasReleaseLink => AvailableUpdate is not null;
    public string InstallActionLabel => (_updater?.InstallKind ?? InstallKind.Portable) == InstallKind.Installed
        ? Texts.T("Установить обновление")
        : Texts.T("Скачать и обновить");

    public double DownloadProgressPercent
    {
        get => _downloadProgressPercent;
        private set => SetProperty(ref _downloadProgressPercent, value);
    }

    public bool IsDownloadIndeterminate
    {
        get => _isDownloadIndeterminate;
        private set => SetProperty(ref _isDownloadIndeterminate, value);
    }

    public string DownloadProgressText
    {
        get => _downloadProgressText;
        private set => SetProperty(ref _downloadProgressText, value);
    }

    public string UpdateError
    {
        get => _updateError;
        private set { if (SetProperty(ref _updateError, value)) OnPropertyChanged(nameof(HasUpdateError)); }
    }

    public bool HasUpdateError => UpdateError.Length != 0;

    public string UpdateStatusText => UpdateStatus switch
    {
        UpdateCheckStatus.Checking => Texts.T("Проверка обновлений…"),
        UpdateCheckStatus.UpToDate => Texts.F("Установлена последняя версия ({0}).", CurrentVersionText),
        UpdateCheckStatus.UpdateAvailable => Texts.F("Доступна новая версия: {0}.", AvailableVersionText),
        UpdateCheckStatus.Downloading => Texts.F("Загрузка обновления {0}…", AvailableVersionText),
        UpdateCheckStatus.Verifying => Texts.T("Проверка целостности файла…"),
        UpdateCheckStatus.ReadyToInstall => Texts.T("Обновление загружено и проверено."),
        UpdateCheckStatus.Installing => Texts.T("Завершение работы и запуск установки…"),
        UpdateCheckStatus.Failed => Texts.T("Не удалось выполнить обновление."),
        _ => Texts.T("Проверка обновлений ещё не выполнялась.")
    };

    public RelayCommand ReportBugCommand { get; }
    public RelayCommand RefreshCommand { get; }
    public RelayCommand CheckForUpdatesCommand { get; }
    public RelayCommand InstallUpdateCommand { get; }
    public RelayCommand CancelUpdateCommand { get; }
    public RelayCommand OpenReleasePageCommand { get; }
    public RelayCommand DismissUpdateBannerCommand { get; }

    public SettingsViewModel(
        IStartupRegistration? startup,
        ILogger<SettingsViewModel> logger,
        IAppPreferencesStore? preferences = null,
        IAppUpdater? updater = null,
        Func<UpdateRelease, bool>? confirmInstall = null,
        Func<PreparedUpdate, Task<bool>>? handoffInstall = null)
    {
        _startup = startup;
        _logger = logger;
        _preferences = preferences;
        _updater = updater;
        _confirmInstall = confirmInstall;
        _handoffInstall = handoffInstall;

        ReportBugCommand = new(OpenBugReport);
        RefreshCommand = new(Refresh);
        CheckForUpdatesCommand = new(() => _ = CheckForUpdatesAsync(automatic: false), () => _updater is not null && !IsUpdateBusy);
        InstallUpdateCommand = new(() => _ = InstallAvailableUpdateAsync(), () => CanInstallUpdate);
        CancelUpdateCommand = new(CancelUpdate, () => IsDownloadingUpdate);
        OpenReleasePageCommand = new(OpenReleasePage, () => HasReleaseLink);
        DismissUpdateBannerCommand = new(() =>
        {
            _bannerDismissed = true;
            OnPropertyChanged(nameof(ShowUpdateBanner));
        });

        Texts.LanguageChanged += OnLanguageChanged;
        Refresh();
    }

    public void Refresh()
    {
        try { _isEnabled = _startup?.IsEnabled() == true; _startupUnavailable = false; Error = ""; }
        catch (Exception error) { _startupUnavailable = true; Report(error); }
        OnPropertyChanged(nameof(IsStartupEnabled));
        OnPropertyChanged(nameof(CanChangeStartup));
        try
        {
            if (_preferences is not null) _currentPreferences = _preferences.Load();
            OnPropertyChanged(nameof(AutoExpandOnHover));
            OnPropertyChanged(nameof(ExpandAnimationSeconds));
            OnPropertyChanged(nameof(CollapseAnimationSeconds));
            OnPropertyChanged(nameof(IsThemeSystem)); OnPropertyChanged(nameof(IsThemeLight)); OnPropertyChanged(nameof(IsThemeDark));
            OnPropertyChanged(nameof(ConcealCollapsedItems));
            OnPropertyChanged(nameof(CheckForUpdates));
        }
        catch (Exception error) { ReportPreferences(error); }
    }

    public async Task CheckForUpdatesAsync(bool automatic = false, CancellationToken cancellationToken = default)
    {
        if (_disposed || _updater is null || IsUpdateBusy) return;
        var previousStatus = UpdateStatus;
        if (!automatic)
        {
            UpdateError = "";
            UpdateStatus = UpdateCheckStatus.Checking;
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _updateCts = linked;
        try
        {
            var result = await _updater.CheckForUpdateAsync(linked.Token);
            if (_disposed) return;

            if (result.IsUpdateAvailable && result.AvailableUpdate is { } release)
            {
                var isNewRelease = AvailableUpdate?.Version != release.Version;
                if (isNewRelease) _bannerDismissed = false;
                AvailableUpdate = release;
                UpdateError = "";
                UpdateStatus = UpdateCheckStatus.UpdateAvailable;
                OnPropertyChanged(nameof(ShowUpdateBanner));

                if (_notifiedVersion != release.Version)
                {
                    _notifiedVersion = release.Version;
                    UpdateAvailableDetected?.Invoke(release);
                }
            }
            else
            {
                AvailableUpdate = null;
                UpdateError = "";
                UpdateStatus = UpdateCheckStatus.UpToDate;
            }
        }
        catch (OperationCanceledException)
        {
            if (!_disposed && !automatic)
                UpdateStatus = AvailableUpdate is not null ? UpdateCheckStatus.UpdateAvailable : previousStatus;
        }
        catch (UpdateException error)
        {
            _logger.LogWarning(error, "Update check failed");
            if (_disposed || automatic) return;
            UpdateError = DescribeUpdateFailure(error);
            UpdateStatus = UpdateCheckStatus.Failed;
        }
        catch (Exception error)
        {
            _logger.LogError(error, "Unexpected update check failure");
            if (_disposed || automatic) return;
            UpdateError = UiFailure.Describe(error);
            UpdateStatus = UpdateCheckStatus.Failed;
        }
        finally
        {
            if (ReferenceEquals(_updateCts, linked)) _updateCts = null;
        }
    }

    public async Task InstallAvailableUpdateAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed || _updater is null || !_updater.CanSelfUpdate || AvailableUpdate is not { } release || IsUpdateBusy)
            return;

        if (_confirmInstall is not null && !_confirmInstall(release))
            return;

        UpdateError = "";
        DownloadProgressPercent = 0;
        IsDownloadIndeterminate = true;
        DownloadProgressText = "";
        UpdateStatus = UpdateCheckStatus.Downloading;

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _updateCts = linked;
        var progress = new Progress<UpdateDownloadProgress>(ReportDownloadProgress);

        try
        {
            var prepared = await _updater.DownloadAndPrepareAsync(release, progress, linked.Token);
            if (_disposed) return;

            DownloadProgressPercent = 100;
            IsDownloadIndeterminate = false;
            UpdateStatus = UpdateCheckStatus.Installing;

            if (_handoffInstall is not null)
            {
                var handedOff = await _handoffInstall(prepared);
                if (!handedOff && !_disposed)
                    UpdateStatus = UpdateCheckStatus.UpdateAvailable;
            }
            else
            {
                _updater.LaunchPreparedUpdate(prepared);
                UpdateStatus = UpdateCheckStatus.ReadyToInstall;
            }
        }
        catch (OperationCanceledException)
        {
            if (!_disposed)
            {
                DownloadProgressPercent = 0;
                IsDownloadIndeterminate = false;
                DownloadProgressText = "";
                UpdateError = "";
                UpdateStatus = UpdateCheckStatus.UpdateAvailable;
            }
        }
        catch (UpdateException error)
        {
            _logger.LogWarning(error, "Update download or preparation failed");
            if (_disposed) return;
            DownloadProgressPercent = 0;
            IsDownloadIndeterminate = false;
            DownloadProgressText = "";
            UpdateError = DescribeUpdateFailure(error);
            UpdateStatus = UpdateCheckStatus.Failed;
        }
        catch (Exception error)
        {
            _logger.LogError(error, "Unexpected update install failure");
            if (_disposed) return;
            DownloadProgressPercent = 0;
            IsDownloadIndeterminate = false;
            DownloadProgressText = "";
            UpdateError = UiFailure.Describe(error);
            UpdateStatus = UpdateCheckStatus.Failed;
        }
        finally
        {
            if (ReferenceEquals(_updateCts, linked)) _updateCts = null;
        }
    }

    public void CancelUpdate()
    {
        try { _updateCts?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private void ReportDownloadProgress(UpdateDownloadProgress progress)
    {
        if (_disposed || !IsDownloadingUpdate) return;
        const double megabyte = 1024.0 * 1024.0;
        if (progress.TotalBytes is > 0 and var total)
        {
            var percent = progress.Percent ?? 0;
            DownloadProgressPercent = percent;
            IsDownloadIndeterminate = false;
            if (progress.BytesReceived >= total)
            {
                UpdateStatus = UpdateCheckStatus.Verifying;
                DownloadProgressText = Texts.T("Проверка целостности файла…");
            }
            else
            {
                DownloadProgressText = Texts.F("{0:0}% · {1:0.#} / {2:0.#} МБ",
                    percent, progress.BytesReceived / megabyte, total / megabyte);
            }
        }
        else
        {
            IsDownloadIndeterminate = true;
            DownloadProgressText = Texts.F("{0:0.#} МБ", progress.BytesReceived / megabyte);
        }
    }

    private void SetTheme(string? theme)
    {
        if (_currentPreferences.Theme == theme) return;
        try { SavePreferences(WithPreferences(theme: theme)); }
        catch (Exception error) { ReportPreferences(error); }
        ThemeManager.Apply(_currentPreferences.Theme);
        OnPropertyChanged(nameof(IsThemeSystem)); OnPropertyChanged(nameof(IsThemeLight)); OnPropertyChanged(nameof(IsThemeDark));
    }

    private void SetLanguage(string language)
    {
        if (Texts.Language == language && _currentPreferences.Language == language) return;
        try
        {
            SavePreferences(WithPreferences(language: language));
            Texts.SetLanguage(language);
            FeedbackError = null;
        }
        catch (Exception error) { ReportPreferences(error); }
        OnPropertyChanged(nameof(IsRussian)); OnPropertyChanged(nameof(IsEnglish));
    }

    private AppPreferences WithPreferences(
        bool? autoExpandOnHover = null,
        double? expandAnimationSeconds = null,
        double? collapseAnimationSeconds = null,
        string? language = null,
        string? theme = null,
        bool? concealCollapsedItems = null,
        bool? checkForUpdates = null) =>
        new(
            autoExpandOnHover ?? _currentPreferences.AutoExpandOnHover,
            expandAnimationSeconds ?? _currentPreferences.ExpandAnimationSeconds,
            collapseAnimationSeconds ?? _currentPreferences.CollapseAnimationSeconds,
            language ?? _currentPreferences.Language,
            theme ?? _currentPreferences.Theme,
            concealCollapsedItems ?? _currentPreferences.ConcealCollapsedItems,
            checkForUpdates ?? _currentPreferences.CheckForUpdates);

    private void SavePreferences(AppPreferences preferences)
    {
        _preferences?.Save(preferences);
        _currentPreferences = preferences;
        Error = "";
    }

    private void ReportPreferences(Exception error)
    {
        _logger.LogError(error, "Could not read or update application preferences");
        Error = Texts.T("Не удалось прочитать или сохранить настройки. ") + UiFailure.Describe(error);
    }

    private void Report(Exception error)
    {
        _logger.LogError(error, "Could not read or update current-user autostart");
        Error = Texts.T("Не удалось изменить или прочитать автозапуск. ") + UiFailure.Describe(error);
    }

    private void OpenBugReport()
    {
        try
        {
            using var browser = Process.Start(new ProcessStartInfo(
                "https://github.com/saintose1/DesktopOrganizer/issues/new?template=bug_report.yml")
            {
                UseShellExecute = true
            });
            FeedbackError = null;
        }
        catch (Win32Exception error)
        {
            _logger.LogWarning(error, "Could not open the GitHub bug report form");
            FeedbackError = Texts.T("Не удалось открыть браузер. Форму можно найти на GitHub во вкладке Issues.");
        }
    }

    private void OpenReleasePage()
    {
        var url = AvailableUpdate?.HtmlUrl;
        if (url is null || !GitHubReleaseParser.IsTrustedRepositoryPageUri(url)) return;
        try
        {
            using var browser = Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Win32Exception error)
        {
            _logger.LogWarning(error, "Could not open GitHub release page");
            UpdateError = Texts.T("Не удалось открыть браузер. Обновления можно скачать на GitHub в разделе Releases.");
        }
    }

    internal static string DescribeUpdateFailure(UpdateException error) => error.Kind switch
    {
        UpdateFailureKind.Network => Texts.T("Не удалось подключиться к GitHub. Проверьте интернет-соединение и повторите попытку."),
        UpdateFailureKind.RateLimited => Texts.T("Превышен лимит запросов к GitHub. Повторите проверку чуть позже."),
        UpdateFailureKind.InvalidResponse => Texts.T("Не удалось проверить данные выпуска. Вы можете открыть страницу релизов на GitHub."),
        UpdateFailureKind.MissingAsset => Texts.T("В этом выпуске не найден подходящий пакет обновления для вашей установки."),
        UpdateFailureKind.HashMismatch => Texts.T("Контрольная сумма файла обновления не совпала. Установка отменена из соображений безопасности."),
        UpdateFailureKind.InsufficientPermissions => Texts.T("Нет прав на запись в папку приложения. Перенесите переносимую версию в доступную папку или установите обновление вручную."),
        UpdateFailureKind.DiskError => Texts.T("Не удалось сохранить или распаковать файлы обновления. Проверьте свободное место на диске."),
        UpdateFailureKind.UnsupportedMode => Texts.T("Автоматическая установка отключена в режиме предпросмотра."),
        _ => Texts.T("Не удалось выполнить обновление.")
    };

    private void NotifyUpdateStateChanged()
    {
        OnPropertyChanged(nameof(UpdateStatusText));
        OnPropertyChanged(nameof(IsCheckingForUpdates));
        OnPropertyChanged(nameof(IsDownloadingUpdate));
        OnPropertyChanged(nameof(IsInstallingUpdate));
        OnPropertyChanged(nameof(IsUpdateBusy));
        OnPropertyChanged(nameof(CanInstallUpdate));
        OnPropertyChanged(nameof(ShowInstallButton));
        CheckForUpdatesCommand.NotifyCanExecuteChanged();
        InstallUpdateCommand.NotifyCanExecuteChanged();
        CancelUpdateCommand.NotifyCanExecuteChanged();
    }

    private void NotifyAvailableUpdateChanged()
    {
        OnPropertyChanged(nameof(HasAvailableUpdate));
        OnPropertyChanged(nameof(ShowUpdateBanner));
        OnPropertyChanged(nameof(AvailableVersionText));
        OnPropertyChanged(nameof(AvailableVersionHeader));
        OnPropertyChanged(nameof(AvailableReleaseSummary));
        OnPropertyChanged(nameof(HasAvailableReleaseSummary));
        OnPropertyChanged(nameof(UpdateBannerText));
        OnPropertyChanged(nameof(CanInstallUpdate));
        OnPropertyChanged(nameof(ShowInstallButton));
        OnPropertyChanged(nameof(HasReleaseLink));
        OnPropertyChanged(nameof(UpdateStatusText));
        InstallUpdateCommand.NotifyCanExecuteChanged();
        OpenReleasePageCommand.NotifyCanExecuteChanged();
    }

    private void OnLanguageChanged()
    {
        OnPropertyChanged(nameof(IsRussian));
        OnPropertyChanged(nameof(IsEnglish));
        OnPropertyChanged(nameof(InstallKindText));
        OnPropertyChanged(nameof(VersionSummaryText));
        OnPropertyChanged(nameof(InstallActionLabel));
        OnPropertyChanged(nameof(UpdateStatusText));
        OnPropertyChanged(nameof(AvailableVersionHeader));
        OnPropertyChanged(nameof(UpdateBannerText));
        UpdateError = "";
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Texts.LanguageChanged -= OnLanguageChanged;
        CancelUpdate();
    }
}
