using System.IO.MemoryMappedFiles;
using System.Runtime.Versioning;

namespace DesktopOrganizer.Infrastructure.Interop;

[SupportedOSPlatform("windows")]
public static class DesktopSession
{
    // Lifetime is the handle, not thread affinity (diagnostics can resume on a different thread).
    public static Mutex? TryAcquire() => TryAcquire(@"Local\DesktopOrganizer.Desktop.Owner", @"Local\DesktopOrganizer.ShellHook.v1");

    internal static Mutex? TryAcquire(string name, string legacyMapping)
    {
        var lease = new Mutex(false, name, out var created);
        if (!created) { lease.Dispose(); return null; }
        try
        {
            using var legacy = MemoryMappedFile.OpenExisting(legacyMapping, MemoryMappedFileRights.Read);
        }
        catch (FileNotFoundException) { return lease; }
        catch { lease.Dispose(); throw; }
        lease.Dispose();
        return null;
    }
}
