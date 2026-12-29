using System.ComponentModel;
using System.IO;
using DesktopOrganizer.App.Commands;
using DesktopOrganizer.Core.Localization;
using DesktopOrganizer.Infrastructure;

namespace DesktopOrganizer.App.ViewModels;

public sealed class ProgramSearchViewModel : ObservableObject, IDisposable
{
    private CancellationTokenSource? _loading;
    private bool _closed;
    private readonly ProgramShortcutSearch _search;
    private IReadOnlyList<ProgramShortcut> _index = [];
    private IReadOnlyList<ProgramShortcut> _results = [];
    private string _query = "";
    private string _notice = "";
    private ProgramShortcut? _selected;
    public event Action? Opened;

    public ProgramSearchViewModel(ProgramShortcutSearch search)
    {
        _search = search;
        OpenCommand = new(Open, () => !_closed && Selected is not null);
    }

    public RelayCommand OpenCommand { get; }
    public IReadOnlyList<ProgramShortcut> Results { get => _results; private set => SetProperty(ref _results, value); }
    public ProgramShortcut? Selected { get => _selected; set { if (SetProperty(ref _selected, value)) OpenCommand.NotifyCanExecuteChanged(); } }
    public string Query { get => _query; set { if (SetProperty(ref _query, value)) Filter(); } }
    public string Notice { get => _notice; private set => SetProperty(ref _notice, value); }

    public async Task LoadAsync()
    {
        if (_closed) return;
        _loading?.Cancel();
        using var request = _loading = new();
        Notice = Texts.T("Загрузка ярлыков…");
        try
        {
            var index = await _search.LoadAsync(request.Token);
            if (request.IsCancellationRequested) return;
            _index = index;
            Filter();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception) { if (!request.IsCancellationRequested) Notice = Texts.T("Не удалось загрузить ярлыки."); }
        finally { if (_loading == request) _loading = null; }
    }

    public void Dispose()
    {
        _closed = true;
        _loading?.Cancel();
        Selected = null;
    }

    private void Filter()
    {
        Results = ProgramShortcutSearch.Match(_index, Query);
        var first = Results.FirstOrDefault();
        var ambiguous = first is not null && Results.Skip(1).Any(x => string.Equals(first.Name, x.Name, StringComparison.CurrentCultureIgnoreCase));
        Selected = ambiguous ? null : first;
        Notice = ambiguous ? Texts.T("Выберите источник ярлыка.") : Results.Count == 0 ? Texts.T("Совпадений нет") : "";
    }

    private void Open()
    {
        if (_closed || Selected is not { } item) return;
        try { _search.Open(item); Opened?.Invoke(); }
        catch (Exception error) when (error is Win32Exception or IOException or UnauthorizedAccessException)
        { Notice = Texts.T("Не удалось открыть ярлык."); }
    }
}
