using System.IO;
using Microsoft.Extensions.Logging;
using System.Collections.ObjectModel;
using DesktopOrganizer.App.Commands;
using DesktopOrganizer.Core.Desktop;
using DesktopOrganizer.Core.Localization;

namespace DesktopOrganizer.App.ViewModels;

/// <summary>One auto-sort mask of one group, as listed on the Rules page.</summary>
public sealed record RuleRow(string Mask, Guid FenceId, string FenceName);

/// <summary>
/// Rules page: a flat view of the auto-sort masks stored in the groups (see <see cref="FenceAutoSort"/>).
/// Adding or removing a rule edits the masks of the owning group through the normal save-then-update path.
/// </summary>
public sealed partial class MainWindowViewModel
{
    private const int PreviewLimit = 5;
    private string _newRuleMask = "";
    private Guid _newRuleFenceId;
    private CancellationTokenSource? _ruleRead;
    private Task<(string[] Names, bool Partial)>? _desktopNames;
    private int _previewVersion;
    public IReadOnlyList<Core.Models.Fence> RuleTargets => _fences.Where(f => !f.IsSearch).ToArray();
    private string _rulePreviewSummary = "";
    public ObservableCollection<RuleRow> Rules { get; } = [];
    public ObservableCollection<string> RulePreview { get; } = [];
    public RelayCommand AddRuleCommand { get; }
    public ParameterCommand RemoveRuleCommand { get; }
    private ParameterCommand? _useMask;
    /// <summary>A ready-made mask from the Rules page ("*.exe; *.msi") replaces the typed one.</summary>
    public ParameterCommand UseMaskCommand => _useMask ??= new(parameter => { if (parameter is string mask) NewRuleMask = mask; });
    public bool CanEditRules => _canWrite && _interactionOriginal is null && _desktop?.IsPresentingTransition != true;
    public bool HasRules => Rules.Count > 0;
    public bool HasNoRules => Rules.Count == 0;
    public string RulePreviewSummary { get => _rulePreviewSummary; private set => SetProperty(ref _rulePreviewSummary, value); }
    public string NewRuleMask
    {
        get => _newRuleMask;
        set { if (SetProperty(ref _newRuleMask, value)) { UpdateRulePreview(); AddRuleCommand.NotifyCanExecuteChanged(); } }
    }
    /// <summary>Group chosen for the new rule. Null arrives while the list is being rebuilt and is ignored.</summary>
    public Guid? NewRuleFenceId
    {
        get => _newRuleFenceId;
        set { if (value is { } id && SetProperty(ref _newRuleFenceId, id)) AddRuleCommand.NotifyCanExecuteChanged(); }
    }

    private void RefreshRules()
    {
        Rules.Clear();
        foreach (var fence in _fences)
            foreach (var mask in fence.AutoSort) Rules.Add(new RuleRow(mask, fence.Id, fence.Name));
        OnPropertyChanged(nameof(RuleTargets));
        if (RuleTargets.All(f => f.Id != _newRuleFenceId)) NewRuleFenceId = RuleTargets.FirstOrDefault()?.Id ?? Guid.Empty;
        OnPropertyChanged(nameof(NewRuleFenceId));
        OnPropertyChanged(nameof(HasRules)); OnPropertyChanged(nameof(HasNoRules));
        UpdateRulePreview();
        NotifyRuleCommands();
    }

    private void NotifyRuleCommands()
    {
        OnPropertyChanged(nameof(CanEditRules));
        AddRuleCommand.NotifyCanExecuteChanged();
        RemoveRuleCommand.NotifyCanExecuteChanged();
    }

    private void AddRule()
    {
        if (!FlushAppearanceChanges()) return;
        var target = RuleTargets.FirstOrDefault(f => f.Id == _newRuleFenceId);
        if (target is null) { Error = Texts.T("Выберите группу для правила."); return; }
        IReadOnlyList<string> added;
        try { added = FenceAutoSort.Parse(NewRuleMask); }
        catch (ArgumentException exception) { Error = exception.Message; return; }
        if (added.Count == 0) { Error = Texts.T("Введите маску, например *.pdf"); return; }
        var merged = target.AutoSort.Concat(added).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        try { if (!ApplyAutoSort(target, merged)) return; }
        catch (ArgumentException exception) { Error = exception.Message; return; }
        Error = "";
        NewRuleMask = "";
        RefreshRules();
    }

    private void RemoveRule(object? parameter)
    {
        if (parameter is not RuleRow row || !FlushAppearanceChanges()) return;
        var target = _fences.FirstOrDefault(f => f.Id == row.FenceId);
        if (target is null) return;
        if (ApplyAutoSort(target, target.AutoSort.Where(m => !string.Equals(m, row.Mask, StringComparison.OrdinalIgnoreCase)).ToArray())) RefreshRules();
    }

    private void CancelRulePreview()
    {
        ++_previewVersion;
        _ruleRead?.Cancel();
        _ruleRead?.Dispose();
        _ruleRead = null;
        _desktopNames = null;
        RulePreview.Clear();
    }

    private void UpdateRulePreview()
    {
        var version = ++_previewVersion;
        RulePreview.Clear();
        if (RuleTargets.Count == 0) { RulePreviewSummary = Texts.T("Сначала создайте обычную группу."); return; }
        IReadOnlyList<string> patterns;
        try { patterns = FenceAutoSort.Parse(NewRuleMask); }
        catch (ArgumentException) { patterns = []; }
        if (patterns.Count == 0) { RulePreviewSummary = Texts.T("Введите маску, чтобы увидеть подходящие файлы на рабочем столе."); return; }
        RulePreviewSummary = MatchesText(0);
        if (_desktop is null || !_isViewOpen || !IsRulesPage) return;
        var token = (_ruleRead ??= new()).Token;
        _desktopNames ??= Task.Run(() => ReadDesktopNames(token), token);
        _ = PreviewAsync(_desktopNames, patterns, token, version);
    }

    private async Task PreviewAsync(Task<(string[] Names, bool Partial)> read, IReadOnlyList<string> patterns,
        CancellationToken token, int version)
    {
        try
        {
            var (names, partial) = await read;
            if (_previewVersion != version) return;
            var matches = await Task.Run(() => names.Where(name =>
            {
                token.ThrowIfCancellationRequested();
                return patterns.Any(p => FenceAutoSort.Matches(name, p));
            }).ToArray(), token);
            if (_previewVersion != version) return;
            foreach (var name in matches.Take(PreviewLimit))
            {
                var winner = FenceAutoSort.TargetFor(RuleTargets, name);
                RulePreview.Add(winner is null ? name : $"{name} → {winner.Name}");
            }
            RulePreviewSummary = MatchesText(matches.Length) + ". " + Texts.T("Совпадения по имени. Правила применяются только к новым объектам.") +
                (partial ? " " + Texts.T("Список неполный.") : "");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            _logger.LogWarning(error, "Rule preview unavailable");
            if (_previewVersion == version) RulePreviewSummary = Texts.T("Список неполный.");
        }
    }

    internal static (string[] Names, bool Partial) ReadDesktopNames(CancellationToken token, string[]? roots = null)
    {
        var names = new List<string>();
        var partial = false;
        foreach (var path in roots ?? [Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                     Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)])
        {
            try
            {
                token.ThrowIfCancellationRequested();
                if (path.Length == 0) { partial = true; continue; }
                foreach (var entry in Directory.EnumerateFileSystemEntries(path))
                {
                    token.ThrowIfCancellationRequested();
                    var name = Path.GetFileName(entry);
                    if (name.Length == 0 || name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                    if (names.Count == 5000) return ([.. names], true);
                    names.Add(name);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { partial = true; }
        }
        return ([.. names], partial);
    }
}
