using System.Globalization;
using Serilog.Events;
using Serilog.Formatting;

namespace DesktopOrganizer.Infrastructure;

/// <summary>File boundary. Never render templates, exception text, scope strings or arbitrary properties.</summary>
public sealed class OperationalLogFormatter : ITextFormatter
{
    private static readonly HashSet<string> Components = new(StringComparer.Ordinal)
    {
        "App", "DesktopIconCoordinator", "DesktopIntegrationService", "InteractionPerformance", "TrayApplicationService",
        "MainWindowViewModel", "SettingsViewModel", "DesktopDiscovery", "DesktopIconEvents", "DesktopIconService",
        "ExplorerIconLayer", "ExplorerInteractionTrace", "RemoteListViewBuffer", "ShellHookBridge", "Win32DesktopHost",
        "WindowsTrayIcon", "JsonAppPreferences", "WindowsStartupRegistration", "JsonFenceStore", "JsonIconRecoveryStore",
        "GitHubAppUpdater", "PortableUpdateApplier"
    };

    private static readonly HashSet<string> Metrics = new(StringComparer.Ordinal)
    {
        "Seen", "Matched", "Assigned", "Skipped", "Completed", "ExplicitSetWindowPosCount", "ExplicitSetWindowPosMilliseconds", "PositionSample",
        "Count", "Requested", "Restored", "Verified", "Frames", "Mean", "Maximum", "Average", "Duration", "Fps",
        "IconMean", "IconMax", "Repaints", "Presents", "Rate", "Coalesced", "Missed", "GeometryUpdates", "UlwCount",
        "UlwTime", "RegionTime", "FrameRedraws", "Redraws", "PreparedAllocations", "FrameAllocations",
        "PreparedRasterizations", "FrameRasterizations", "Megabytes", "Error", "Readiness", "Connected", "Retryable",
        "Elapsed", "Collapsed", "CanPosition", "AutoArrange", "Latency", "Pending", "SelectedCount", "Confirmed", "RestoredCount",
        "StatusCode", "BytesReceived"
    };

    public static string Failure(Exception error)
    {
        var type = error.GetType();
        var name = type.Assembly == typeof(Exception).Assembly || type == typeof(System.ComponentModel.Win32Exception) ||
            type == typeof(System.Text.Json.JsonException) ? type.Name : nameof(Exception);
        return $"{name} HRESULT=0x{error.HResult:X8}";
    }

    private static string Stage(string template) => template switch
    {
        _ when template.StartsWith("Auto-sort seen=", StringComparison.Ordinal) => "AutoSort",
        "DesktopOrganizer started" => "Startup",
        "DesktopOrganizer shutting down" => "Shutdown",
        "Loaded {Count} groups" => "Groups.Loaded",
        "Saved {Count} groups" => "Groups.Saved",
        "Desktop Quick-Hide {State}" => "QuickHide",
        _ when template.StartsWith("Desktop drop", StringComparison.Ordinal) => "Drop",
        _ when template.StartsWith("Desktop interaction", StringComparison.Ordinal) => "Interaction",
        _ when template.Contains("animation", StringComparison.Ordinal) => "Animation",
        _ when template.Contains("recovery", StringComparison.Ordinal) => "Recovery",
        _ when template.Contains("performance", StringComparison.Ordinal) => "Performance",
        "Invalid group data" => "Groups.Validate",
        "Could not read groups" => "Groups.Read",
        "Could not save groups" => "Groups.Write",
        "Corrupt group file preserved" => "Groups.Backup",
        "Native ShellHook missing. Using fallback" => "ShellHook.Missing",
        _ when template.StartsWith("Native Explorer ShellHook attached", StringComparison.Ordinal) => "ShellHook.Attached",
        _ when template.Contains("ShellHook", StringComparison.Ordinal) => "ShellHook",
        _ when template.StartsWith("Desktop icon snapshot", StringComparison.Ordinal) => "Inventory",
        _ when template.StartsWith("Desktop integration", StringComparison.Ordinal) => "Presentation",
        _ when template.Contains("journal", StringComparison.Ordinal) => "Recovery",
        _ when template.Contains("gesture", StringComparison.Ordinal) => "Gesture",
        _ when template.Contains("preferences", StringComparison.Ordinal) => "Preferences",
        _ when template.Contains("cleanup", StringComparison.Ordinal) => "Cleanup",
        _ when template.StartsWith("Update ", StringComparison.Ordinal) => "Update",
        _ => "Event"
    };

    public void Format(LogEvent entry, TextWriter output)
    {
        var component = entry.Properties.TryGetValue("SourceContext", out var context) && context is ScalarValue { Value: string name }
            ? name[(name.LastIndexOf('.') + 1)..] : "";
        output.Write(FormattableString.Invariant($"{entry.Timestamp.UtcDateTime:O} {entry.Level} "));
        output.Write(Components.Contains(component) ? component : "Application");
        output.Write(' ');
        output.Write(Stage(entry.MessageTemplate.Text));
        if (entry.Exception is { } error) { output.Write(' '); output.Write(Failure(error)); }
        foreach (var (key, value) in entry.Properties)
        {
            if (!Metrics.Contains(key) || value is not ScalarValue scalar ||
                scalar.Value is not (bool or byte or short or ushort or int or uint or long or ulong or float or double or decimal)) continue;
            output.Write(' '); output.Write(key); output.Write('='); output.Write(Convert.ToString(scalar.Value, CultureInfo.InvariantCulture));
        }
        output.WriteLine();
    }
}
