using System.Reflection;
using System.Runtime.Versioning;
using DesktopOrganizer.Core.Updates;
using Microsoft.Win32;

namespace DesktopOrganizer.Infrastructure.Updates;

/// <summary>Determines the running application version and whether it was installed via Inno Setup or extracted from ZIP.</summary>
[SupportedOSPlatform("windows")]
public static class InstallKindDetector
{
    public const string InnoUninstallSubKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{6E0A3C55-2B5D-4D2E-9F1B-8C4A7E1D2F90}_is1";

    public static AppVersion ReadCurrentVersion(Assembly? assembly = null)
    {
        assembly ??= Assembly.GetEntryAssembly() ?? typeof(InstallKindDetector).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (AppVersion.TryParse(informational, out var parsed, allowFourPart: true))
            return parsed;
        return AppVersion.FromSystemVersion(assembly.GetName().Version);
    }

    public static InstallKind Detect(string? applicationDirectory = null)
    {
        var baseDir = NormalizeDirectory(applicationDirectory ?? AppContext.BaseDirectory);
        if (File.Exists(Path.Combine(baseDir, "unins000.exe")))
            return InstallKind.Installed;

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(InnoUninstallSubKey, writable: false);
            if (key?.GetValue("InstallLocation") is string location && !string.IsNullOrWhiteSpace(location))
            {
                var installDir = NormalizeDirectory(location);
                if (string.Equals(baseDir, installDir, StringComparison.OrdinalIgnoreCase))
                    return InstallKind.Installed;
            }
        }
        catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            // Fall back to portable when registry cannot be queried.
        }

        return InstallKind.Portable;
    }

    internal static bool IsDirectoryWritable(string directory)
    {
        var probe = Path.Combine(directory, ".update-write-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                stream.WriteByte(0);
            File.Delete(probe);
            return true;
        }
        catch (Exception error) when (error is UnauthorizedAccessException or IOException)
        {
            try { if (File.Exists(probe)) File.Delete(probe); }
            catch (Exception cleanupError) when (cleanupError is UnauthorizedAccessException or IOException) { }
            return false;
        }
    }

    internal static string NormalizeDirectory(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Trim()));
}
