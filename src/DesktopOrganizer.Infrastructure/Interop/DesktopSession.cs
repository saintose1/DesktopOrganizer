using System.IO.MemoryMappedFiles;
using System.Runtime.Versioning;

namespace DesktopOrganizer.Infrastructure.Interop;

[SupportedOSPlatform("windows")]
public static class DesktopSession
{
    // Lifetime is the handle, not thread affinity (diagnostics can resume on a different thread).
    internal const string MaintenanceGate = @"Local\DesktopOrganizer.Maintenance";
    public static Mutex? TryAcquire() => TryAcquire(false);
    internal static Mutex? TryAcquire(bool maintenance) =>
        TryAcquire(@"Local\DesktopOrganizer.Desktop.Owner", @"Local\DesktopOrganizer.ShellHook.v1", MaintenanceGate, maintenance);

    internal static Mutex? TryAcquire(string name, string legacyMapping, string gate, bool maintenance)
    {
        var lease = TryAcquire(name, legacyMapping);
        if (lease is null) return null;
        try
        {
            // Check after taking the desktop lease so Setup cannot miss a concurrent startup.
            var active = Mutex.TryOpenExisting(gate, out var handle);
            handle?.Dispose();
            if (active == maintenance) return lease;
        }
        catch { lease.Dispose(); throw; }
        lease.Dispose();
        return null;
    }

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
