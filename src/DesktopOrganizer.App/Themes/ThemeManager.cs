using System.Windows;
using System.Windows.Interop;
using DesktopOrganizer.Infrastructure.Interop;
using Microsoft.Win32;

namespace DesktopOrganizer.App.Themes;

public static class ThemeManager
{
    private static string? _preference;
    private static bool _watching;
    public static bool IsLight { get; private set; }
    public static event Action? Changed;

    internal static ResourceDictionary Palette(bool light, bool contrast)
    {
        var name = light ? "NeutralLight" : "GraphiteDark";
        var palette = new ResourceDictionary { Source = new Uri($"/DesktopOrganizer.App;component/Themes/{name}.xaml", UriKind.Relative) };
        if (contrast)
        {
            foreach (var key in palette.Keys.Cast<string>().ToArray())
                palette[key] = key switch
                {
                    "ShadeColor" => (object)SystemColors.WindowColor,
                    "OnAccent" => SystemColors.HighlightTextBrush,
                    "AccentFill" or "AccentFillHover" or "CloseHover" => SystemColors.HighlightBrush,
                    "Text" or "Secondary" or "Accent" or "LineStrong" or "Line" or "TopHighlight" or "Muted"
                        or "Warning" or "StatusOnline" or "Danger" => SystemColors.WindowTextBrush,
                    _ => SystemColors.WindowBrush
                };
        }
        return palette;
    }

    public static void Apply(string? preference)
    {
        if (Application.Current is not { } application) return;
        _preference = preference;
        IsLight = preference == "light" || preference == "system" && SystemUsesLightApps();
        if (!_watching)
        {
            _watching = true;
            SystemEvents.UserPreferenceChanged += OnPreference;
            application.Exit += (_, _) => { SystemEvents.UserPreferenceChanged -= OnPreference; _watching = false; };
        }
        var merged = application.Resources.MergedDictionaries;
        var existing = merged.FirstOrDefault(d => d.Source?.OriginalString is { } uri &&
            (uri.EndsWith("/GraphiteDark.xaml", StringComparison.Ordinal) || uri.EndsWith("/NeutralLight.xaml", StringComparison.Ordinal)));
        var dictionary = Palette(IsLight, SystemParameters.HighContrast);
        if (existing is null) merged.Insert(0, dictionary);
        else merged[merged.IndexOf(existing)] = dictionary;
        foreach (Window window in application.Windows) UpdateChrome(window);
        Changed?.Invoke();
    }

    private static void OnPreference(object sender, UserPreferenceChangedEventArgs args) =>
        Application.Current?.Dispatcher.BeginInvoke(() => Apply(_preference));

    internal static void UpdateChrome(Window window) =>
        DesktopShell.ApplyWindowTheme(new WindowInteropHelper(window).Handle, !IsLight && !SystemParameters.HighContrast);

    private static bool SystemUsesLightApps()
    {
        try { return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 0) is int v && v != 0; }
        catch (Exception) { return false; }
    }
}
