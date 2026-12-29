using DesktopOrganizer.Core.Localization;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using DesktopOrganizer.App.Commands;
using DesktopOrganizer.Core.Models;
using DesktopOrganizer.Core.Storage;
using Microsoft.Extensions.Logging;
using DesktopOrganizer.Core.Desktop;
using DesktopOrganizer.Infrastructure;
using System.Windows.Threading;

namespace DesktopOrganizer.App.ViewModels;

public sealed partial class MainWindowViewModel : ObservableObject, IDisposable
{
    private readonly IFenceStore _store;
    private readonly ILogger<MainWindowViewModel> _logger;
    private readonly ObservableCollection<Fence> _fences = [];
    private Fence? _selectedFence;
    private string _name = "", _x = "0", _y = "0", _width = "300", _height = "200";
    private string _status = "", _error = "";
    private bool _canWrite;
    private readonly IDesktopIntegration? _desktop;
    private readonly SharedShortcutMigration? _sharedShortcuts;
    private Fence? _interactionOriginal;
    private bool _updatingFromDesktop;
    private bool _isViewOpen = true;
    private AppPage _page = AppPage.Overview;
    private Fence? _appearanceOriginal;
    private readonly DispatcherTimer _appearanceSaveTimer;
    public FenceAppearanceViewModel AppearanceEditor { get; }
    public SettingsViewModel? Settings { get; }
    public AppPage Page
    {
        get => _page;
        private set
        {
            if (!SetProperty(ref _page, value)) return;
            if (!IsRulesPage) CancelRulePreview();
            OnPropertyChanged(nameof(IsOverviewPage)); OnPropertyChanged(nameof(IsFencesPage));
            OnPropertyChanged(nameof(IsRulesPage)); OnPropertyChanged(nameof(IsSettingsPage));
        }
    }
    public bool IsOverviewPage => Page == AppPage.Overview;
    public bool IsFencesPage => Page == AppPage.Fences;
    public bool IsRulesPage => Page == AppPage.Rules;
    public bool IsSettingsPage => Page == AppPage.Settings;
    public RelayCommand OpenOverviewCommand { get; }
    public RelayCommand OpenFencesCommand { get; }
    public RelayCommand OpenRulesCommand { get; }
    public RelayCommand OpenSettingsCommand { get; }
    /// <summary>Opens the Groups page with the group from an Overview card selected.</summary>
    public ParameterCommand OpenFenceCommand { get; }
    public DesktopReadiness Readiness => _desktop?.Connection.Readiness ?? DesktopReadiness.Discovering;
    public string ConnectionLabel => Readiness is DesktopReadiness.Ready or DesktopReadiness.Fallback
        ? _desktop?.Connection.Notice switch
        {
            DesktopNotice.Capacity => Texts.T("Превышен лимит прокрутки. Группы развёрнуты по высоте содержимого."),
            DesktopNotice.UnconfirmedDrop => Texts.T("Для добавления перетащите значок с рабочего стола в группу."),
            DesktopNotice.PartialRestore => Texts.T("Часть значков не удалось вернуть. Проверьте доступ к файлам и повторите восстановление."),
            DesktopNotice.PositionFailed => Texts.T("Не удалось разместить значки. Повторите попытку."),
            _ => Describe(Readiness)
        } : Describe(Readiness);
    internal static string Describe(DesktopReadiness readiness) => readiness switch
    {
        DesktopReadiness.Ready => Texts.T("Рабочий стол подключён"),
        DesktopReadiness.Reading => Texts.T("Чтение значков…"),
        DesktopReadiness.AutoArrange => Texts.T("Отключите «Упорядочить значки автоматически» на рабочем столе для группировки иконок."),
        DesktopReadiness.Unavailable => Texts.T("Группировка недоступна. Проверьте рабочий стол."),
        DesktopReadiness.Fallback => Texts.T("Резервный режим. Прокрутка ShellHook недоступна."),
        DesktopReadiness.RecoveryFailed => Texts.T("Проверьте доступ к журналу восстановления."),
        _ => Texts.T("Подключение к рабочему столу…")
    };

    public string Title => Texts.T("DesktopOrganizer — группы");
    public string SelectionLabel => SelectedFence?.Name ?? Texts.T("Выберите группу");
    public ReadOnlyObservableCollection<Fence> Fences { get; }
    private readonly FenceLoadIssue? _loadIssue;
    private readonly string? _backupPath;
    public string? LoadWarning => _loadIssue switch
    {
        FenceLoadIssue.Unreadable => Texts.T("Не удалось прочитать группы. Изменения заблокированы, чтобы сохранить исходный файл. Проверьте доступ и перезапустите приложение."),
        FenceLoadIssue.CorruptPreserved => Texts.F("Файл групп повреждён. Исходный файл сохранён: {0}. Можно создавать новые группы.", _backupPath),
        FenceLoadIssue.BackupFailed => Texts.T("Файл групп повреждён, и его резервную копию создать не удалось. Изменения заблокированы. Проверьте доступ и перезапустите приложение."),
        _ => null
    };
    public bool HasLoadWarning => !string.IsNullOrEmpty(LoadWarning);
    public bool HasSelection => SelectedFence is not null;
    public bool CanEdit => HasSelection && _canWrite && _interactionOriginal is null && _desktop?.IsPresentingTransition != true;
    public bool HasError => !string.IsNullOrEmpty(Error);
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public string Error
    {
        get => _error;
        private set { if (SetProperty(ref _error, value)) OnPropertyChanged(nameof(HasError)); }
    }

    public Fence? SelectedFence
    {
        get => _selectedFence;
        set
        {
            // ListBox temporarily clears selection when an immutable item is replaced.
            // Keep the editor draft during desktop preview; the replacement restores selection.
            if (_updatingFromDesktop && value is null) return;
            if (!_updatingFromDesktop && _selectedFence?.Id != value?.Id) FlushAppearanceChanges();
            if (SetProperty(ref _selectedFence, value))
            {
                ResetEditor();
                OnPropertyChanged(nameof(HasSelection));
                OnPropertyChanged(nameof(SelectionLabel));
                OnPropertyChanged(nameof(CanEdit));
                ApplyCommand.NotifyCanExecuteChanged();
                DeleteCommand.NotifyCanExecuteChanged();
                SaveAutoSortCommand.NotifyCanExecuteChanged();
            }
        }
    }
    public string Name { get => _name; set => SetProperty(ref _name, value); }
    public string X { get => _x; set => SetProperty(ref _x, value); }
    public string Y { get => _y; set => SetProperty(ref _y, value); }
    public string Width { get => _width; set => SetProperty(ref _width, value); }
    public string Height { get => _height; set => SetProperty(ref _height, value); }
    private string _autoSort = "";
    /// <summary>File-name rules of the selected group, e.g. "*.png; *.lnk; Steam*".</summary>
    public string AutoSort { get => _autoSort; set => SetProperty(ref _autoSort, value); }
    public RelayCommand SaveAutoSortCommand { get; }
    public RelayCommand CreateCommand { get; }
    public RelayCommand CreateSearchFenceCommand { get; }
    public RelayCommand ApplyCommand { get; }
    public RelayCommand DeleteCommand { get; }
    public RelayCommand ShowDesktopCommand { get; }

    public MainWindowViewModel(IFenceStore store, ILogger<MainWindowViewModel> logger, IDesktopIntegration? desktop = null,
        SettingsViewModel? settings = null, SharedShortcutMigration? sharedShortcuts = null)
    {
        _store = store;
        _logger = logger;
        _desktop = desktop;
        _sharedShortcuts = sharedShortcuts;
        Texts.LanguageChanged += OnLanguageChanged;
        AppearanceEditor = new FenceAppearanceViewModel(PreviewAppearance);
        _appearanceSaveTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(650) };
        _appearanceSaveTimer.Tick += OnAppearanceSaveTick;
        Settings = settings;
        OpenOverviewCommand = new(() => { Page = AppPage.Overview; RefreshOverview(); });
        OpenFencesCommand = new(() => Page = AppPage.Fences);
        OpenRulesCommand = new(() => { Page = AppPage.Rules; RefreshRules(); });
        OpenSettingsCommand = new(() => { Settings?.Refresh(); Page = AppPage.Settings; });
        OpenFenceCommand = new(parameter =>
        {
            if (parameter is Guid id && _fences.FirstOrDefault(f => f.Id == id) is { } fence) SelectedFence = fence;
            Page = AppPage.Fences;
        });
        AddRuleCommand = new(AddRule, () => CanEditRules && RuleTargets.Any(f => f.Id == _newRuleFenceId));
        RemoveRuleCommand = new(RemoveRule, parameter => CanEditRules && parameter is RuleRow);
        Fences = new ReadOnlyObservableCollection<Fence>(_fences);
        CreateCommand = new RelayCommand(Create, () => _canWrite && _interactionOriginal is null && _desktop?.IsPresentingTransition != true);
        CreateSearchFenceCommand = new RelayCommand(CreateSearchFence, () => CreateCommand.CanExecute(null));
        ApplyCommand = new RelayCommand(Apply, () => CanEdit);
        DeleteCommand = new RelayCommand(Delete, () => CanEdit);
        SaveAutoSortCommand = new RelayCommand(SaveAutoSort, () => CanEdit && SelectedFence?.IsSearch == false);
        ShowDesktopCommand = new RelayCommand(() => _desktop?.ShowDesktop(), () => _desktop?.Connection.Connected == true);
        var result = store.Load();
        _canWrite = result.CanWrite;
        _desktop?.SetInteractionEnabled(_canWrite);
        _loadIssue = result.Warning;
        _backupPath = result.BackupPath;
        foreach (var fence in result.Fences) _fences.Add(fence);
        _desktop?.SetFences(_fences.ToArray());
        _fences.CollectionChanged += (_, _) =>
        {
            if (!_updatingFromDesktop) _desktop?.SetFences(_fences.ToArray());
            if (_isViewOpen)
            {
                if (IsOverviewPage) RefreshOverview();
                if (IsRulesPage) RefreshRules();
            }
            OnPropertyChanged(nameof(HasSharedShortcuts));
        };
        if (_desktop is not null)
        {
            _desktop.ConnectionChanged += OnDesktopConnectionChanged;
            _desktop.Interaction += OnDesktopInteraction;
            _desktop.StateChangeRequested += OnDesktopStateChange;
        }
        SelectedFence = _fences.FirstOrDefault();
        RefreshOverview();
        Status = Texts.F("Загружено групп: {0}. Изменения сохраняются автоматически.", _fences.Count);
        logger.LogInformation("Main window initialized with {Count} groups", _fences.Count);
    }

    private void Create()
    {
        if (!FlushAppearanceChanges()) return;
        var number = 1;
        while (_fences.Any(fence => fence.Name == Texts.F("Группа {0}", number))) number++;
        var fence = new Fence(Guid.NewGuid(), Texts.F("Группа {0}", number), 0, 0, 300, 200);
        if (!TrySave(_fences.Append(fence).ToArray())) return;
        _fences.Add(fence);
        SelectedFence = fence;
    }

    private void CreateSearchFence()
    {
        if (!FlushAppearanceChanges()) return;
        if (_fences.FirstOrDefault(fence => fence.IsSearch) is { } existing) { SelectedFence = existing; return; }
        var fence = new Fence(Guid.NewGuid(), Texts.T("Поиск программ"), 48, 120, 330, 200, isSearch: true);
        if (!TrySave(_fences.Append(fence).ToArray())) return;
        _fences.Add(fence);
        SelectedFence = fence;
    }

    private void Apply()
    {
        if (!FlushAppearanceChanges()) return;
        if (SelectedFence is null) return;
        Fence replacement;
        try
        {
            replacement = new Fence(SelectedFence.Id, Name,
                Parse(X, "X"), Parse(Y, "Y"), Parse(Width, Texts.T("Ширина")), Parse(Height, Texts.T("Высота")), SelectedFence.IsCollapsed, SelectedFence.Icons, SelectedFence.Appearance, SelectedFence.AutoSort, SelectedFence.IsSearch);
            replacement = _desktop?.NormalizeFence(SelectedFence, replacement) ?? replacement;
        }
        catch (ArgumentException exception)
        {
            Error = exception.ParamName == "name" ? UiFailure.InvalidName :
                Texts.T("Проверьте координаты и размеры. Ширина и высота должны быть больше нуля.");
            return;
        }
        var index = _fences.IndexOf(SelectedFence);
        if (index < 0) return;
        var snapshot = _fences.ToArray();
        snapshot[index] = replacement;
        if (!TrySave(snapshot)) return;
        _fences[index] = replacement;
        SelectedFence = replacement;
        ResetEditor();
    }

    private void SaveAutoSort()
    {
        if (!FlushAppearanceChanges() || SelectedFence is null) return;
        try { ApplyAutoSort(SelectedFence, FenceAutoSort.Parse(AutoSort)); }
        catch (ArgumentException) { Error = UiFailure.InvalidRule; }
    }

    /// <summary>Replaces the auto-sort masks of one group: save first, then update the model (see AGENTS.md).</summary>
    private bool ApplyAutoSort(Fence target, IReadOnlyList<string> patterns)
    {
        if (target.IsSearch) return false;
        var index = _fences.IndexOf(target);
        if (index < 0) return false;
        var replacement = target.WithAutoSort(patterns);
        var snapshot = _fences.ToArray();
        snapshot[index] = replacement;
        if (!TrySave(snapshot)) return false;
        var wasSelected = SelectedFence?.Id == target.Id;
        _fences[index] = replacement;
        if (wasSelected) SelectedFence = replacement;
        Status = replacement.AutoSort.IsEmpty ? Texts.T("Авто-сортировка выключена.") : Texts.T("Новые подходящие файлы будут попадать в эту группу.");
        return true;
    }

    private void Delete()
    {
        if (!FlushAppearanceChanges()) return;
        if (SelectedFence is null) return;
        DeleteFenceById(SelectedFence.Id);
    }

    public void SelectFenceForConfiguration(Guid id)
    {
        if (_fences.FirstOrDefault(f => f.Id == id) is { } fence) SelectedFence = fence;
        Page = AppPage.Fences;
    }

    public void CreateFenceFromDesktop()
    {
        if (CreateCommand.CanExecute(null)) Create();
    }

    public void DeleteFenceById(Guid id)
    {
        if (!_canWrite || _interactionOriginal is not null || _desktop?.IsPresentingTransition == true) return;
        if (!FlushAppearanceChanges()) return;
        var removed = _fences.FirstOrDefault(f => f.Id == id);
        if (removed is null) return;
        var index = _fences.IndexOf(removed);
        if (!TrySave(_fences.Where(fence => fence.Id != removed.Id).ToArray())) return;
        _fences.Remove(removed);
        if (SelectedFence?.Id == removed.Id)
            SelectedFence = _fences.Count == 0 ? null : _fences[Math.Min(index, _fences.Count - 1)];
    }

    private bool TrySave(IReadOnlyCollection<Fence> snapshot)
    {
        try
        {
            _store.Save(snapshot);
            Error = "";
            Status = Texts.F("Сохранено групп: {0}. {1:T}", snapshot.Count, DateTime.Now);
            return true;
        }
        catch (FenceStorageException exception)
        {
            _logger.LogError(exception, "Group command could not be persisted");
            Error = Texts.T("Не удалось сохранить изменения. Предыдущее состояние сохранено. Проверьте доступ к папке и свободное место, затем повторите действие.");
            return false;
        }
    }

    private void OnDesktopInteraction(object? sender, FenceInteractionEventArgs args)
    {
        if (!_canWrite) return;
        var current = _fences.FirstOrDefault(f => f.Id == args.Fence.Id);
        if (current is null) return;
        if (args.Phase == InteractionPhase.Started)
        {
            _appearanceSaveTimer.Stop(); // Commit pending style with the completed gesture, never mid-drag.
            if (_interactionOriginal is not null) return;
            _interactionOriginal = current;
            NotifyInteractionCommands();
            return;
        }
        if (_interactionOriginal?.Id != args.Fence.Id) return;
        if (args.Phase == InteractionPhase.Preview)
        {
            _updatingFromDesktop = true;
            try { ReplaceFence(args.Fence); } finally { _updatingFromDesktop = false; }
            Status = Texts.T("Изменение на рабочем столе. Сохранение после отпускания мыши.");
            return;
        }
        var original = _interactionOriginal;
        _interactionOriginal = null;
        NotifyInteractionCommands();
        if (args.Phase == InteractionPhase.Cancelled)
        {
            ReplaceFence(original);
            Status = Texts.T("Изменение отменено.");
            FlushAppearanceChanges();
        }
        else if (current != original || _appearanceOriginal is not null)
        {
            if (!TrySave(_fences.ToArray()))
            {
                var error = Error;
                var baseline = _fences.Select(f =>
                    f.Id == _appearanceOriginal?.Id ? _appearanceOriginal : f.Id == original.Id ? original : f).ToArray();
                ApplySavedFences(baseline);
                AppearanceEditor.Load(SelectedFence);
                Error = error;
            }
            _appearanceOriginal = null;
        }
        _desktop?.SetFences(_fences.ToArray());
    }

    private void OnDesktopStateChange(object? sender, FenceStateChangeRequest request)
    {
        if (!_canWrite || _interactionOriginal is not null || request.Fences.Count != _fences.Count) return;
        for (var i = 0; i < _fences.Count; i++) if (_fences[i].Id != request.Fences[i].Id) return;
        if (!TrySave(request.Fences.ToArray()))
        {
            if (_appearanceOriginal is { } original)
            {
                var error = Error; _appearanceOriginal = null; _appearanceSaveTimer.Stop();
                ReplaceFence(original); _desktop?.SetFences(_fences.ToArray()); Error = error;
            }
            return;
        }
        ApplySavedFences(request.Fences);
        request.Accepted = true;
    }

    private void ApplySavedFences(IReadOnlyList<Fence> fences)
    {
        _appearanceOriginal = null; _appearanceSaveTimer.Stop();
        var selectedId = SelectedFence?.Id;
        _updatingFromDesktop = true;
        try
        {
            for (var i = 0; i < _fences.Count; i++)
                if (_fences[i] != fences[i]) _fences[i] = fences[i];
            SelectedFence = _fences.FirstOrDefault(f => f.Id == selectedId);
        }
        finally { _updatingFromDesktop = false; }
        _desktop?.SetFences(_fences.ToArray());
    }

    private void ReplaceFence(Fence replacement)
    {
        var index = -1;
        for (var i = 0; i < _fences.Count; i++) if (_fences[i].Id == replacement.Id) { index = i; break; }
        if (index < 0 || _fences[index] == replacement) return;
        var selected = SelectedFence?.Id == replacement.Id;
        _fences[index] = replacement;
        if (selected)
        {
            if (_updatingFromDesktop)
            {
                _selectedFence = replacement; OnPropertyChanged(nameof(SelectedFence));
                X = Format(replacement.X); Y = Format(replacement.Y); Width = Format(replacement.Width); Height = Format(replacement.Height);
            }
            else SelectedFence = replacement;
        }
    }
    private void NotifyInteractionCommands()
    {
        OnPropertyChanged(nameof(CanEdit));
        CreateCommand.NotifyCanExecuteChanged();
        CreateSearchFenceCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(HasSharedShortcuts));
        ApplyCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
        SaveAutoSortCommand.NotifyCanExecuteChanged();
        NotifyRuleCommands();
    }

    private void ResetEditor()
    {
        AppearanceEditor.Load(SelectedFence);
        Name = SelectedFence?.Name ?? "";
        AutoSort = FenceAutoSort.Format(SelectedFence?.AutoSort ?? []);
        X = Format(SelectedFence?.X ?? 0);
        Y = Format(SelectedFence?.Y ?? 0);
        Width = Format(SelectedFence?.Width ?? 300);
        Height = Format(SelectedFence?.Height ?? 200);
        Error = "";
    }
    private void PreviewAppearance(string name, FenceAppearance appearance)
    {
        if (!CanEdit || SelectedFence is null) return;
        var next = SelectedFence.WithPresentation(name, appearance);
        if (next == SelectedFence) return;
        _appearanceOriginal ??= SelectedFence;
        _updatingFromDesktop = true;
        try { ReplaceFence(next); Name = next.Name; }
        finally { _updatingFromDesktop = false; }
        _desktop?.SetFences(_fences.ToArray());
        Status = Texts.T("Предпросмотр. Изменения сохраняются автоматически.");
        _appearanceSaveTimer.Stop(); _appearanceSaveTimer.Start();
    }
    private void OnAppearanceSaveTick(object? sender, EventArgs args) => FlushAppearanceChanges();
    public bool FlushAppearanceChanges()
    {
        if (_interactionOriginal is not null || _desktop?.IsPresentingTransition == true) return true;
        _appearanceSaveTimer.Stop();
        if (_appearanceOriginal is not { } original) return true;
        _appearanceOriginal = null;
        if (TrySave(_fences.ToArray())) return true;
        var error = Error;
        ReplaceFence(original);
        AppearanceEditor.Load(SelectedFence);
        _desktop?.SetFences(_fences.ToArray());
        Error = error;
        return false;
    }
    public void SetViewOpen(bool open)
    {
        if (_isViewOpen == open) return;
        _isViewOpen = open;
        if (open)
        {
            if (IsOverviewPage) RefreshOverview();
            else if (IsRulesPage) RefreshRules();
        }
        else
        {
            CancelRulePreview();
            RulePreview.Clear();
        }
    }
    private void OnDesktopConnectionChanged(object? sender, EventArgs args)
    {
        OnPropertyChanged(nameof(ConnectionLabel));
        OnPropertyChanged(nameof(Readiness));
        OnPropertyChanged(nameof(Map));
        ShowDesktopCommand.NotifyCanExecuteChanged();
        NotifyInteractionCommands();
    }
    private void OnLanguageChanged()
    {
        OnPropertyChanged(nameof(Title)); OnPropertyChanged(nameof(ConnectionLabel)); OnPropertyChanged(nameof(SelectionLabel));
        OnPropertyChanged(nameof(LoadWarning));
        AppearanceEditor.RefreshValidation();
        Status = "";
        Error = "";
        if (_isViewOpen)
        {
            if (IsOverviewPage) RefreshOverview();
            if (IsRulesPage) RefreshRules();
        }
    }
    public void Dispose()
    {
        CancelRulePreview();
        Texts.LanguageChanged -= OnLanguageChanged;
        if (_desktop is not null)
        {
            _desktop.ConnectionChanged -= OnDesktopConnectionChanged;
            _desktop.Interaction -= OnDesktopInteraction;
            _desktop.StateChangeRequested -= OnDesktopStateChange;
        }
        _appearanceSaveTimer.Stop();
        _appearanceSaveTimer.Tick -= OnAppearanceSaveTick;
    }
    private static string Format(double value) => value.ToString("G", CultureInfo.CurrentCulture);
    private static double Parse(string text, string field)
    {
        if (!(double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out var value) ||
              double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) || !double.IsFinite(value))
            throw new ArgumentException(Texts.F("{0}: введите конечное число.", field));
        return value;
    }
}
