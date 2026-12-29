using DesktopOrganizer.App.Commands;
using DesktopOrganizer.Core.Localization;
using System.Globalization;
using System.Windows.Media;
using DesktopOrganizer.Core.Models;

namespace DesktopOrganizer.App.ViewModels;

/// <summary>Appearance editor draft; invalid partial text never reaches the desktop/model.</summary>
public sealed class FenceAppearanceViewModel(Action<string, FenceAppearance> preview) : ObservableObject
{
    private bool _loading;
    private string _name = "", _fontFamily = FenceAppearance.Default.FontFamily, _fontSize = FenceAppearance.Default.FontSize.ToString("G", CultureInfo.CurrentCulture);
    private bool _bold, _italic;
    private FenceTitleAlignment _alignment;
    private string _textColor = FenceAppearance.Default.TextColor, _headerColor = FenceAppearance.Default.HeaderColor,
        _bodyColor = FenceAppearance.Default.BodyColor, _borderColor = FenceAppearance.Default.BorderColor;
    private double _headerOpacity = FenceAppearance.Default.HeaderOpacity, _bodyOpacity = FenceAppearance.Default.BodyOpacity,
        _borderOpacity = FenceAppearance.Default.BorderOpacity;
    private static readonly Lazy<IReadOnlyList<string>> InstalledFonts = new(() =>
        Fonts.SystemFontFamilies.Select(f => f.Source).Order(StringComparer.CurrentCultureIgnoreCase).ToArray());
    private string? _cachedFontKey;
    private IReadOnlyList<string>? _cachedFonts;
    public IReadOnlyList<string> FontFamilies
    {
        get
        {
            var installed = InstalledFonts.Value;
            if (installed.Contains(FontFamily, StringComparer.CurrentCultureIgnoreCase)) return installed;
            if (_cachedFonts is not null && string.Equals(_cachedFontKey, FontFamily, StringComparison.CurrentCultureIgnoreCase))
                return _cachedFonts;
            _cachedFontKey = FontFamily;
            return _cachedFonts = installed.Append(FontFamily).Distinct(StringComparer.CurrentCultureIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
        }
    }
    private RelayCommand? _reset;
    public RelayCommand ResetAppearanceCommand => _reset ??= new(() => { Apply(Name, FenceAppearance.Default); Update(); });
    public IReadOnlyList<FenceTitleAlignment> Alignments { get; } = Enum.GetValues<FenceTitleAlignment>();
    private enum Problem { None, Name, Size, Style }
    private Problem _problem;
    public string Error => _problem switch
    {
        Problem.Name => UiFailure.InvalidName,
        Problem.Size => Texts.T("Размер шрифта: введите число от 8 до 28."),
        Problem.Style => Texts.T("Проверьте название шрифта, размер от 8 до 28 и цвета в формате #RRGGBB."),
        _ => ""
    };
    public bool HasError => _problem != Problem.None;
    private void SetProblem(Problem problem)
    {
        if (_problem == problem) return;
        _problem = problem;
        OnPropertyChanged(nameof(Error));
        OnPropertyChanged(nameof(HasError));
    }
    public string Name { get => _name; set { if (SetProperty(ref _name, value)) Update(); } }
    public string FontFamily { get => _fontFamily; set { if (value is not null && SetProperty(ref _fontFamily, value)) Update(); } }
    public string FontSize { get => _fontSize; set { if (SetProperty(ref _fontSize, value)) Update(); } }
    public bool Bold { get => _bold; set { if (SetProperty(ref _bold, value)) Update(); } }
    public bool Italic { get => _italic; set { if (SetProperty(ref _italic, value)) Update(); } }
    public FenceTitleAlignment Alignment { get => _alignment; set { if (SetProperty(ref _alignment, value)) Update(); } }
    public string TextColor { get => _textColor; set { if (SetProperty(ref _textColor, value)) { Update(); OnPropertyChanged(nameof(TextPreview)); } } }
    public string HeaderColor { get => _headerColor; set { if (SetProperty(ref _headerColor, value)) { Update(); OnPropertyChanged(nameof(HeaderPreview)); } } }
    public string BodyColor { get => _bodyColor; set { if (SetProperty(ref _bodyColor, value)) { Update(); OnPropertyChanged(nameof(BodyPreview)); } } }
    public string BorderColor { get => _borderColor; set { if (SetProperty(ref _borderColor, value)) { Update(); OnPropertyChanged(nameof(BorderPreview)); } } }
    public double HeaderOpacity { get => _headerOpacity; set { if (SetProperty(ref _headerOpacity, value)) Update(); } }
    public double BodyOpacity { get => _bodyOpacity; set { if (SetProperty(ref _bodyOpacity, value)) Update(); } }
    public double BorderOpacity { get => _borderOpacity; set { if (SetProperty(ref _borderOpacity, value)) Update(); } }
    public string TextPreview => PreviewColor(TextColor);
    public string HeaderPreview => PreviewColor(HeaderColor);
    public string BodyPreview => PreviewColor(BodyColor);
    public string BorderPreview => PreviewColor(BorderColor);
    private static string PreviewColor(string value)
    {
        try { return FenceAppearance.NormalizeColor(value); } catch (ArgumentException) { return "#292331"; }
    }
    public void Load(Fence? fence) => Apply(fence?.Name ?? "", fence?.Appearance ?? FenceAppearance.Default);
    private void Apply(string name, FenceAppearance a)
    {
        _loading = true;
        try
        {
            _name = name; _fontFamily = a.FontFamily; _fontSize = a.FontSize.ToString("G", CultureInfo.CurrentCulture);
            _bold = a.Bold; _italic = a.Italic; _alignment = a.Alignment;
            _textColor = a.TextColor; _headerColor = a.HeaderColor; _bodyColor = a.BodyColor; _borderColor = a.BorderColor;
            _headerOpacity = a.HeaderOpacity; _bodyOpacity = a.BodyOpacity; _borderOpacity = a.BorderOpacity; _problem = Problem.None;
            OnPropertyChanged(string.Empty);
        }
        finally { _loading = false; }
    }
    internal void RefreshValidation() { if (HasError) OnPropertyChanged(nameof(Error)); }
    private void Update()
    {
        if (_loading) return;
        try
        {
            if (!(double.TryParse(FontSize, NumberStyles.Float, CultureInfo.CurrentCulture, out var size) ||
                double.TryParse(FontSize, NumberStyles.Float, CultureInfo.InvariantCulture, out size)))
            {
                SetProblem(Problem.Size);
                return;
            }
            var appearance = new FenceAppearance(FontFamily, size, Bold, Italic, Alignment, TextColor,
                HeaderColor, HeaderOpacity, BodyColor, BodyOpacity, BorderColor, BorderOpacity);
            preview(Name, appearance); SetProblem(Problem.None);
        }
        catch (ArgumentException error)
        {
            SetProblem(error.ParamName == "name" ? Problem.Name : Problem.Style);
        }
    }
}
