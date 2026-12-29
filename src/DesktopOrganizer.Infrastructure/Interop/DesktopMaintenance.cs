using System.Runtime.Versioning;
using DesktopOrganizer.Core.Desktop;
using DesktopOrganizer.Core.Storage;
using DesktopOrganizer.Infrastructure.Storage;
using Microsoft.Extensions.Logging.Abstractions;

namespace DesktopOrganizer.Infrastructure.Interop;

// Setup accepts only an explicit acknowledgement. A legacy process returning zero is not proof.
internal enum MaintenanceResult { Incomplete = 1, Busy = 2, NoExplorer = 3, Retry = 4, Ready = 10 }

[SupportedOSPlatform("windows")]
internal static class DesktopMaintenance
{
    internal static async Task<MaintenanceResult> PrepareAsync(string directory)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            // Keep the dispatcher responsive even if a legacy Shell call does not return.
            return await Task.Run(() => RecoverAsync(directory, deadline.Token), deadline.Token).WaitAsync(deadline.Token);
        }
        catch (OperationCanceledException) { return MaintenanceResult.Retry; }
        catch (Exception) { return MaintenanceResult.Incomplete; }
    }

    private static async Task<MaintenanceResult> RecoverAsync(string directory, CancellationToken token)
    {
        using var verified = ShellHookBridge.OpenVerified(ShellHookBridge.ResolvePath(AppContext.BaseDirectory));
        var discovery = new DesktopDiscovery(NullLogger<DesktopDiscovery>.Instance);
        if (discovery.Find() is not { } desktop) return MaintenanceResult.NoExplorer;
        try { _ = ExplorerIconLayer.Scalar(desktop.IconList, 0x1000, 0, 0); }
        catch (System.ComponentModel.Win32Exception) { return MaintenanceResult.Retry; }
        var store = new JsonIconRecoveryStore(directory, NullLogger<JsonIconRecoveryStore>.Instance);
        var pending = store.Load();
        var view = Path.Combine(directory, "shell-view.json");
        using var layer = new ExplorerIconLayer(desktop, discovery, NullLogger<ExplorerIconLayer>.Instance,
            Path.Combine(directory, "desktop-presentation.json"), recoveryOnly: true);
        token.ThrowIfCancellationRequested();
        var hidden = HiddenItemsRecovery.RestoreAll(directory);
        if (pending.Count != 0 || Exists(view))
        {
            using var icons = new DesktopIconService(NullLogger<DesktopIconService>.Instance, NullLogger<DesktopDiscovery>.Instance,
                concealmentJournal: Path.Combine(directory, HiddenItemsRecovery.JournalName));
            await icons.RestoreViewAsync(token);
            if (hidden.Failed.Count == 0 && pending.Count != 0 && !await ReturnParkedAsync(store, icons, Win32DesktopHost.EnumerateMonitorAreas, token))
                return MaintenanceResult.Incomplete;
        }
        if (!discovery.Validate(desktop)) return MaintenanceResult.Retry;
        return hidden.Failed.Count == 0 && !Exists(view) && store.Load().Count == 0
            ? MaintenanceResult.Ready : MaintenanceResult.Incomplete;
    }

    private static bool Exists(string path)
    {
        try { File.GetAttributes(path); return true; }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return false; }
    }

    internal static async Task<bool> ReturnParkedAsync<T>(IIconRecoveryStore store, T icons,
        Func<IReadOnlyList<DesktopArea>> monitors, CancellationToken token = default)
        where T : IDesktopIconService, IDesktopDropPositioner
    {
        var pending = store.Load();
        if (pending.Count == 0) return true;
        var snapshot = await icons.ReadAsync(token);
        if (!snapshot.Connected || !snapshot.CanPosition || snapshot.Error is not null) return false;
        var present = FenceIconLayout.Match(snapshot.Icons);
        if (present.Count != snapshot.Icons.Count) return false;
        var areas = monitors();
        // Keep positions the user already chose. Only send offscreen targets to Explorer.
        var offscreen = pending.Where(t => present.TryGetValue(t.StableId, out var item) &&
            !IconPlacement.Visible(item, areas)).ToArray();
        var targets = IconPlacement.SafeReturns(offscreen, snapshot, areas, token);
        var visible = pending.Where(t => present.TryGetValue(t.StableId, out var item) && IconPlacement.Visible(item, areas))
            .Select(t => t with { Position = present[t.StableId].Position });
        var expected = targets.Concat(visible).Concat(pending).DistinctBy(t => t.StableId, FenceIconLayout.IdentityComparer).ToArray();
        store.Save(expected);
        if (targets.Length != 0)
        {
            await icons.PositionDropAsync(targets, token);
            if (icons is DesktopIconService native) await native.RestoreViewAsync(token);
        }
        var result = await icons.ReadAsync(token);
        if (FenceIconLayout.Match(result.Icons).Count != result.Icons.Count) return false;
        var remaining = IconPlacement.Unresolved(expected, result, monitors());
        token.ThrowIfCancellationRequested();
        store.Save(remaining);
        return remaining.Count == 0;
    }
}
