using System.IO;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopOrganizer.Infrastructure.Interop;
using DesktopOrganizer.Core.Desktop;
using DesktopOrganizer.Infrastructure.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using DesktopOrganizer.Core.Models;
using Microsoft.Extensions.Logging;

try { return await RunAsync(args); }
catch (Exception error)
{
    // A missing desktop/tray in a restricted session is a failed diagnostic,
    // not an unhandled .NET crash/dialog on the user's desktop.
    Console.Error.WriteLine($"DesktopOrganizer diagnostic failed: {DesktopOrganizer.Infrastructure.OperationalLogFormatter.Failure(error)}");
    return 1;
}

static async Task<int> RunAsync(string[] args)
{
if (args.FirstOrDefault() == "--self-test") return DesktopDiagnostics.SelfTest(args);
var probe = args.FirstOrDefault() is "--isolated-session" or "--shell-hook-probe" or "--redraw-visibility" or
    "--composition-lease" or "--wallpaper-composition-probe" or "--drop-batch-roundtrip" or "--motion-capture" or
    "--capture-directory" or "--capture-desktop-corner" or "--background-probe" or "--position-roundtrip" or "--offscreen-roundtrip";
if (probe)
{
    if (!DesktopDiagnostics.AllowSmoke(ref args)) return 2;
}
var exclusive = probe || args.FirstOrDefault() is "--recover-desktop" or "--restore-positions";
using var lease = exclusive ? DesktopSession.TryAcquire() : null;
if (exclusive && lease is null) { Console.Error.WriteLine("Desktop is busy."); return 2; }
var discovery = new DesktopDiscovery(NullLogger<DesktopDiscovery>.Instance);
if (args.Length == 2 && args[0] is "--tray-state" or "--tray-open" or "--tray-exit" or "--tray-menu")
{
    Console.WriteLine(DesktopDiagnostics.TrayState(uint.Parse(args[1]), open: args[0] == "--tray-open", exit: args[0] == "--tray-exit", menu: args[0] == "--tray-menu"));
    return 0;
}
var desktop = discovery.Find();
if (desktop is null) { Console.Error.WriteLine("No validated Explorer desktop host."); return 1; }
if (args is ["--report-preview"])
{
    Console.WriteLine(DesktopDiagnostics.ReportPreview(DesktopDiagnostics.Inspect(desktop)));
    return 0;
}
Console.WriteLine(desktop);
if (args.Length == 1 && args[0] == "--desktop-state")
{
    Console.WriteLine("ListView region=" + DesktopDiagnostics.IconRegion(desktop));
    foreach (var line in DesktopDiagnostics.WallpaperWindowTree(desktop)) Console.WriteLine(line);
    foreach (var area in DesktopDiagnostics.MonitorAreas())
        foreach (var point in new[] { new DesktopPoint(area.X + 20, area.Y + 20), new DesktopPoint(area.X + area.Width / 2, area.Y + area.Height / 2), new DesktopPoint(area.X + area.Width - 100, area.Y + area.Height - 100) })
            Console.WriteLine($"Hit at {point.X},{point.Y}: {DesktopDiagnostics.WindowAt(point)}");
    return 0;
}
if (args.Length == 2 && args[0] == "--recover-desktop")
{
    foreach (var process in System.Diagnostics.Process.GetProcessesByName("DesktopOrganizer.App"))
        using (process) throw new InvalidOperationException("Exit DesktopOrganizer before recovery.");
    if (DesktopDiagnostics.Inspect(desktop).Count != 0) throw new InvalidOperationException("Live Fence surfaces prevent recovery.");
    var directory = Path.GetFullPath(args[1]);
    // Reuse the HWND/PID-validated crash journal; never guess another renderer's original properties.
        using var layer = new ExplorerIconLayer(desktop, discovery, NullLogger<ExplorerIconLayer>.Instance,
            Path.Combine(directory, "desktop-presentation.json"), recoveryOnly: true);
        using var icons = new DesktopIconService(NullLogger<DesktopIconService>.Instance, NullLogger<DesktopDiscovery>.Instance,
            concealmentJournal: Path.Combine(directory, HiddenItemsRecovery.JournalName));
        await icons.RestoreViewAsync(default);
        var journal = new JsonIconRecoveryStore(directory, NullLogger<JsonIconRecoveryStore>.Instance);
        var complete = await DesktopMaintenance.ReturnParkedAsync(journal, icons, DesktopDiagnostics.MonitorAreas);
        Console.WriteLine($"Position recovery: {journal.Load().Count} unresolved. Visible desktop items unchanged.");
        return complete ? 0 : 1;
}
if (args.Length == 1 && args[0] == "--shell-hook-probe")
{
    using var bridge = new ShellHookBridge(NullLogger<ShellHookBridge>.Instance);
    var ok = bridge.TryAttach(desktop);
    Console.WriteLine($"Attach={ok}; IsAttached={bridge.IsAttached}; SharedStateBytes={ShellHookBridge.SharedStateByteSize}");
    if (!ok) return 1;
    bridge.RequestRepaint();
        Thread.Sleep(250); // Keep the receiver HWND on its creating thread through disposal.
    var t1 = bridge.ReadTelemetry();
    Console.WriteLine($"After repaint: {t1}");
    bridge.Detach();
        Console.WriteLine(bridge.DetachConfirmed ? "Native detach acknowledged" : "Native detach unknown");
        return t1.Attached && t1.CustomDrawItemPre > 0 && bridge.DetachConfirmed ? 0 : 1;
}
if (args.Length == 1 && args[0] == "--redraw-visibility")
{
    foreach (var state in await DesktopDiagnostics.ProbeRedrawVisibilityAsync(desktop)) Console.WriteLine(state);
    return 0;
}
if (args.Length == 1 && args[0] == "--composition-lease")
{
    foreach (var state in DesktopDiagnostics.CheckMarqueeCompositionLease()) Console.WriteLine(state);
    Console.WriteLine("PASS: real Explorer composition lease roundtrip; no mouse/marquee/OLE gesture replayed.");
    return 0;
}
if (args.Length == 1 && args[0] == "--presentation-state")
{
    Console.WriteLine(DesktopDiagnostics.CompositionState(desktop)); return 0;
}
if (args.Length == 2 && args[0] == "--wallpaper-composition-probe")
    return await WallpaperCompositionProbe(args[1]);
if (args.Length == 3 && args[0] == "--selection-at")
{
    using var icons = new DesktopIconService(NullLogger<DesktopIconService>.Instance, NullLogger<DesktopDiscovery>.Instance);
    var selection = await icons.ReadSelectionAsync(new(double.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture),
        double.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture)));
    Console.WriteLine(JsonSerializer.Serialize(new { SelectedCount = selection.SelectedIds.Count, HitItem = selection.DraggedItemId is not null }));
    return 0;
}
if (args.Length == 1 && args[0] == "--drop-batch-roundtrip")
{
    if (DesktopDiagnostics.Inspect(desktop).Count != 0) throw new InvalidOperationException("Close DesktopOrganizer before the reversible icon batch probe.");
    var trace = new ExplorerInteractionTrace(new DiagnosticTraceLogger());
    using var icons = new DesktopIconService(NullLogger<DesktopIconService>.Instance, NullLogger<DesktopDiscovery>.Instance, trace);
    await using var fixtures = await ProbeItems.CreateAsync(icons, 5);
    var snapshot = fixtures.Snapshot;
    var source = fixtures.Items;
    var original = source.Select(i => new DesktopIconTarget(i.StableId, i.Position)).ToArray();
    var targets = source.Select((i, n) => new DesktopIconTarget(i.StableId, new(1900 + n % 3 * snapshot.Metrics.StepX, 900 + n / 3 * snapshot.Metrics.StepY))).ToArray();
    try
    {
        var before = icons.PositionCounters;
        trace.Begin();
        await icons.ReconcileDropAsync(_ => []);
        var noOp = icons.PositionCounters;
        if (noOp != before || trace.Snapshot.Any(p => p.Stage.StartsWith("SetRedraw", StringComparison.Ordinal)))
            throw new InvalidOperationException("An assignment-only/no-op drop acquired a redraw lease.");
        trace.Complete("PASS: actual empty native plan; 0 bulk / 0 redraw");
        trace.Begin();
        await icons.ReconcileDropAsync(final =>
        {
            trace.Mark("Layout.compute", source.Length);
            return FenceIconLayout.ChangedTargets(targets, final.Icons);
        });
        if (!IconPlacement.AtTargets(await icons.ReadAsync(), targets)) throw new InvalidOperationException("Actual Shell batch did not retain its positions.");
        var after = icons.PositionCounters;
        Console.WriteLine($"Five real items: BulkCalls={after.Batches-before.Batches}; RedrawCompletions={after.RedrawCompletions-before.RedrawCompletions}");
        if (after.Batches-before.Batches != 1 || after.RedrawCompletions-before.RedrawCompletions != 1) throw new InvalidOperationException("More than one visual batch.");
        trace.Complete("actual Shell API reconciliation; no physical mouse/OLE gesture");
    }
    finally
    {
        await icons.PositionDropAsync(original);
        icons.Dispose();
        using var verifier = new DesktopIconService(NullLogger<DesktopIconService>.Instance, NullLogger<DesktopDiscovery>.Instance);
        if (!IconPlacement.AtTargets(await verifier.ReadAsync(), original)) throw new InvalidOperationException("Original icon positions were not restored.");
    }
    Console.WriteLine("PASS: real Shell bulk positioning + original positions restored. Native mouse/OLE drag was not tested.");
    return 0;
}
if (args.Length == 1 && args[0] == "--input-state")
{
    Console.WriteLine(JsonSerializer.Serialize(DesktopDiagnostics.InputState(desktop)));
    Console.WriteLine(JsonSerializer.Serialize(DesktopDiagnostics.MonitorAreas()));
    return 0;
}
if (args.Length == 2 && args[0] == "--snapshot-positions")
{
    using var icons = new DesktopIconService(NullLogger<DesktopIconService>.Instance, NullLogger<DesktopDiscovery>.Instance);
    var snapshot = await icons.ReadAsync();
        DesktopDiagnostics.SavePositions(args[1], snapshot);
    Console.WriteLine($"Saved {snapshot.Icons.Count} actual icon positions without moving icons.");
    return 0;
}
if (args.Length == 2 && args[0] == "--motion-capture")
{
    Directory.CreateDirectory(args[1]);
    using var icons = new DesktopIconService(NullLogger<DesktopIconService>.Instance, NullLogger<DesktopDiscovery>.Instance);
    await using var fixtures = await ProbeItems.CreateAsync(icons, 1);
    var icon = fixtures.Items.Single();
    DesktopShell.ShowDesktop(); await Task.Delay(200);
    void Capture(string name)
    {
        var pixels = DesktopDiagnostics.CaptureScreenArea(new(0, 0, 1600, 1000));
        var bitmap = BitmapSource.Create(1600, 1000, 96, 96, PixelFormats.Bgr32, null, pixels, 6400);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(args[1], name + ".png")); encoder.Save(file);
    }
    try
    {
        Capture("before");
        await icons.PositionAsync([new(icon.StableId, new(1000, 500))]);
        await Task.Delay(100);
        Console.WriteLine((await icons.ReadAsync()).Icons.Single(i => i.StableId == icon.StableId).Position);
        Capture("after");
    }
    finally { await icons.PositionAsync([new(icon.StableId, icon.Position)]); }
    return 0;
}
if (args.Length == 2 && args[0] == "--capture-desktop-corner")
{
    DesktopShell.ShowDesktop(); Thread.Sleep(200);
    var pixels = DesktopDiagnostics.CaptureScreenArea(new(0, 0, 500, 750));
    var bitmap = BitmapSource.Create(500, 750, 96, 96, PixelFormats.Bgr32, null, pixels, 2000);
    var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
    using var file = File.Create(args[1]); encoder.Save(file); return 0;
}
if (args.Length == 2 && args[0] == "--background-probe")
{
    Directory.CreateDirectory(args[1]);
    using var host = new Win32DesktopHost(discovery, NullLogger<Win32DesktopHost>.Instance);
    host.Connect();
    var fence = new Fence(Guid.NewGuid(), "Background probe", 600, 120, 450, 350);
    var layout = FenceSurfaceLayout.Clip(fence, host.GetArea(), host.GetScale(fence))!.Value;
    host.Update(fence, layout, host.GetScale(fence), null);
    DesktopShell.ShowDesktop();
    Thread.Sleep(200);
    foreach (var mode in new[] { "painted", "hidden" })
    {
        DesktopDiagnostics.ShowProbeBackgrounds(host, mode == "painted"); host.EnsureStacking();
        Console.WriteLine(mode + ": " + string.Join("; ", DesktopDiagnostics.Layers(host.Handles!)));
        DesktopDiagnostics.RepaintProbe(host); host.FlushPainting(); Thread.Sleep(100);
        var pixels = DesktopDiagnostics.CaptureScreenArea(new(600, 120, 450, 350));
        var bitmap = BitmapSource.Create(450, 350, 96, 96, PixelFormats.Bgr32, null, pixels, 450 * 4);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(args[1], mode + ".png")); encoder.Save(file);
    }
    Console.WriteLine("Captured real desktop pixels with the Fence background visible/hidden.");
    return 0;
}
if (args.Length == 3 && args[0] == "--remember-assigned")
{
    using var icons = new DesktopIconService(NullLogger<DesktopIconService>.Instance, NullLogger<DesktopDiscovery>.Instance);
    var snapshot = await icons.ReadAsync();
    var groups = new JsonFenceStore(Path.GetDirectoryName(Path.GetFullPath(args[1]))!, NullLogger<JsonFenceStore>.Instance).Load();
    if (groups.Warning != null || !groups.CanWrite) return 1;
    var ids = groups.Fences.SelectMany(f => f.Icons).Select(i => i.StableId).ToHashSet(FenceIconLayout.IdentityComparer);
    DesktopDiagnostics.SavePositions(args[2], snapshot, ids);
    Console.WriteLine($"Remembered {ids.Count} assigned icon positions without moving them.");
    return 0;
}
if (args.Length == 2 && args[0] == "--restore-positions")
{
    using var icons = new DesktopIconService(NullLogger<DesktopIconService>.Instance, NullLogger<DesktopDiscovery>.Instance);
    var before = await icons.ReadAsync();
    if (!DesktopDiagnostics.Complete(before) || !before.CanPosition) return 1;
    var original = DesktopDiagnostics.LoadPositions(args[1]);
    if (original.Select(i => i.StableId).Except(before.Icons.Select(i => i.StableId), FenceIconLayout.IdentityComparer).Any()) return 1;
    await icons.PositionAsync(original);
    var after = await icons.ReadAsync();
    if (!DesktopDiagnostics.Complete(after)) return 1;
    foreach (var target in original)
        if (after.Icons.Single(i => i.StableId == target.StableId).Position != target.Position) throw new InvalidOperationException("Icon restoration failed.");
    Console.WriteLine($"Restored {original.Length} remembered icon positions.");
    return 0;
}
if (args.Length == 2 && args[0] == "--verify-assigned")
{
    using var icons = new DesktopIconService(NullLogger<DesktopIconService>.Instance, NullLogger<DesktopDiscovery>.Instance);
    var snapshot = await icons.ReadAsync();
    var groups = new JsonFenceStore(Path.GetDirectoryName(Path.GetFullPath(args[1]))!, NullLogger<JsonFenceStore>.Instance).Load().Fences;
    var targets = IconPlacement.Targets(groups, DesktopDiagnostics.MonitorAreas(), snapshot.Metrics);
    if (!IconPlacement.AtTargets(snapshot, targets)) throw new InvalidOperationException("Real icon positions do not match persisted normal/parked assignments.");
    var collapsedCount = groups.Where(f => f.IsCollapsed).Sum(f => f.Icons.Length);
    Console.WriteLine($"Verified {targets.Count} real Explorer icon positions against persisted assignments; {collapsedCount} parked for collapsed Fences.");
    return 0;
}
if (args.Length == 1 && args[0] is "--icons" or "--position-roundtrip" or "--offscreen-roundtrip")
{
    using var icons = new DesktopIconService(NullLogger<DesktopIconService>.Instance, NullLogger<DesktopDiscovery>.Instance);
    var snapshot = await icons.ReadAsync();
    Console.WriteLine(JsonSerializer.Serialize(new { snapshot.Connected, snapshot.CanPosition, snapshot.AutoArrange, snapshot.GridSuspended, Count = snapshot.Icons.Count, snapshot.Metrics, HasError = snapshot.Error != null }));
    if (!DesktopDiagnostics.Complete(snapshot)) return 1;
    if (args[0] == "--icons") return 0;
    await using var fixtures = await ProbeItems.CreateAsync(icons, 1);
    var icon = fixtures.Items.Single();
    var target = args[0] == "--offscreen-roundtrip" ? new DesktopPoint(-8192, -8192) : new DesktopPoint(icon.Position.X + 46, icon.Position.Y + 46);
    try
    {
        await icons.PositionAsync([new(icon.StableId, target)]);
        await Task.Delay(250);
        var moved = (await icons.ReadAsync()).Icons.Single(i => i.StableId == icon.StableId);
        Console.WriteLine($"Actual Explorer move: before={icon.Position}; requested={target}; actual={moved.Position}; same identity={moved.StableId == icon.StableId}");
        if (Math.Abs(moved.Position.X - target.X) + Math.Abs(moved.Position.Y - target.Y) > 2) return 1;
    }
    finally
    {
        await icons.PositionAsync([new(icon.StableId, icon.Position)]);
        await Task.Delay(250);
        var restored = (await icons.ReadAsync()).Icons.Single(i => i.StableId == icon.StableId);
        Console.WriteLine($"Restored actual Explorer position: {restored.Position}");
        if (restored.Position != icon.Position) throw new InvalidOperationException("Icon position restoration failed.");
    }
    return 0;
}
var surfaces = DesktopDiagnostics.Inspect(desktop);
Console.WriteLine(JsonSerializer.Serialize(surfaces, new JsonSerializerOptions { WriteIndented = true }));
if (args.Length == 2 && args[0] == "--capture-directory")
{
    Directory.CreateDirectory(args[1]);
    foreach (var surface in surfaces)
    {
        var area = surface.Bounds;
        var pixels = DesktopDiagnostics.CaptureScreenArea(area);
        var bitmap = BitmapSource.Create(area.Width, area.Height, 96, 96, PixelFormats.Bgr32, null, pixels, area.Width * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        var path = Path.Combine(args[1], $"surface-{surface.Hwnd}.png");
        using var file = File.Create(path);
        encoder.Save(file);
        Console.WriteLine("Saved requested screen capture.");
    }
}
return 0;

}

static Task<int> WallpaperCompositionProbe(string directory)
{
    var completion = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
    var thread = new Thread(() =>
    {
        var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext(dispatcher));
        dispatcher.BeginInvoke(new Action(async () =>
        {
            try
            {
                Directory.CreateDirectory(directory);
                var discovery = new DesktopDiscovery(NullLogger<DesktopDiscovery>.Instance);
                var handles = discovery.Find() ?? throw new InvalidOperationException("No Explorer desktop.");
                if (DesktopDiagnostics.Inspect(handles).Count != 0)
                    throw new InvalidOperationException("Close DesktopOrganizer before the reversible wallpaper probe.");
                var before = DesktopDiagnostics.CompositionState(handles);
                foreach (var line in DesktopDiagnostics.WallpaperWindowTree(handles)) Console.WriteLine(line);
                DesktopShell.ShowDesktop();
                await Task.Delay(150);
                var area = DesktopDiagnostics.MonitorAreas().First();
                var sample = new DesktopArea(area.X + area.Width / 2, area.Y + area.Height * 3 / 4, 180, 100);
                foreach (var mode in new[] { "original", "body-only", "header-only", "native-transparent", "native-double-buffer" })
                {
                    using (var host = new Win32DesktopHost(discovery, NullLogger<Win32DesktopHost>.Instance))
                    {
                        if (!host.Connect()) throw new InvalidOperationException("Desktop host lost.");
                        DesktopDiagnostics.SetProbeIconComposition(host, false);
                        var fence = new Fence(Guid.NewGuid(), "Wallpaper composition probe", Math.Round(area.X + area.Width * .65), Math.Round(area.Y + area.Height * .25), 300, 220,
                            appearance: new FenceAppearance(bodyColor: "#EA40C0", bodyOpacity: 70));
                        var scale = host.GetScale(fence);
                        var layout = FenceSurfaceLayout.Clip(fence, host.GetArea(), scale) ?? throw new InvalidOperationException("No probe bounds.");
                        if (mode != "original")
                        {
                            var headerHeight = Math.Min(layout.Height, (int)Math.Ceiling(FenceInteractionGeometry.HeaderHeight * scale));
                            var header = new byte[layout.Width * headerHeight * 4];
                            for (var i = 0; i < header.Length; i += 4)
                            { header[i] = 0x5A; header[i + 1] = 0x41; header[i + 2] = 0x2D; header[i + 3] = 255; }
                            host.Update(fence, layout, scale, header);
                        }
                        DesktopDiagnostics.SetWallpaperProbeMode(host, mode);
                        await Task.Delay(150); // Dispatcher continues serving only the probe's owned HWNDs.
                        Capture(mode + "-wallpaper", sample);
                        Capture(mode + "-fence", new(layout.X, layout.Y, layout.Width, layout.Height));
                        Console.WriteLine(mode + ": " + DesktopDiagnostics.CompositionState(handles));
                    }
                    await Task.Delay(100);
                    if (DesktopDiagnostics.CompositionState(handles) != before)
                        throw new InvalidOperationException("The probe did not restore original Explorer properties after " + mode);
                }
                Capture("restored-wallpaper", sample);
                Console.WriteLine("PASS: original properties restored after every mode; no files/icons moved; pixel comparison still required.");
                completion.SetResult(0);

                void Capture(string name, DesktopArea captureArea)
                {
                    var pixels = DesktopDiagnostics.CaptureScreenArea(captureArea);
                    var bitmap = BitmapSource.Create(captureArea.Width, captureArea.Height, 96, 96, PixelFormats.Bgr32, null, pixels, captureArea.Width * 4);
                    var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    using var file = File.Create(Path.Combine(directory, name + ".png")); encoder.Save(file);
                    var black = 0;
                    for (var i = 0; i < pixels.Length; i += 4)
                        if (pixels[i] < 8 && pixels[i + 1] < 8 && pixels[i + 2] < 8) black++;
                    Console.WriteLine($"{name}: black={(double)black / (captureArea.Width * captureArea.Height):P1}");
                }
            }
            catch (Exception error) { completion.SetException(error); }
            finally { dispatcher.BeginInvokeShutdown(System.Windows.Threading.DispatcherPriority.Send); }
        }));
        System.Windows.Threading.Dispatcher.Run();
    }) { IsBackground = true, Name = "DesktopOrganizer wallpaper composition probe" };
    thread.SetApartmentState(ApartmentState.STA); thread.Start();
    return completion.Task;
}

internal sealed class DiagnosticTraceLogger : ILogger<ExplorerInteractionTrace>
{
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter) => Console.WriteLine(formatter(state, exception));
}

// Only used by opt-in movement probes. Never include a pre-existing item in a position batch.
internal sealed class ProbeItems(DesktopIconService reader, DesktopIconSnapshot initial) : IAsyncDisposable
{
    private readonly DesktopIconTarget[] _original = initial.Icons.Select(i => new DesktopIconTarget(i.StableId, i.Position)).ToArray();
    private readonly HashSet<string> _owned = new(FenceIconLayout.IdentityComparer);
    public DesktopIconSnapshot Snapshot { get; private set; } = initial;
    public DesktopIcon[] Items => Snapshot.Icons.Where(icon => _owned.Contains(icon.StableId)).ToArray();

    public static async Task<ProbeItems> CreateAsync(DesktopIconService reader, int count)
    {
        var before = await reader.ReadAsync();
        if (!DesktopDiagnostics.Complete(before) || !before.CanPosition) throw new InvalidOperationException("Incomplete baseline.");
        var folder = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException();
        var probe = new ProbeItems(reader, before);
        try
        {
            for (int i = 0; i < count; i++)
            {
                var path = Path.Combine(folder, $"DesktopOrganizer-probe-{Guid.NewGuid():N}.txt");
                using (File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) probe._owned.Add(path);
                DesktopDiagnostics.NotifySmokeItemChange(path);
            }
            for (int i = 0; i < 80; i++)
            {
                var current = await reader.ReadAsync();
                if (current.CanPosition && DesktopDiagnostics.Complete(current) &&
                    probe._owned.IsSubsetOf(current.Icons.Select(item => item.StableId)))
                {
                    probe.Snapshot = current;
                    return probe;
                }
                await Task.Delay(100);
            }
            throw new TimeoutException("Fixture enumeration incomplete.");
        }
        catch { await probe.DisposeAsync(); throw; }
    }

    public async ValueTask DisposeAsync()
    {
        var failures = new List<Exception>();
        reader.Dispose();
        foreach (var path in _owned)
        {
            try
            {
                if (File.Exists(path) && (new FileInfo(path).Length != 0 || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)))
                    throw new IOException("Fixture replaced.");
                File.Delete(path);
                DesktopDiagnostics.NotifySmokeItemChange(path, deleted: true);
            }
            catch (Exception error) { failures.Add(error); }
        }
        if (failures.Count != 0) throw new AggregateException(failures);
        using var verifier = new DesktopIconService(NullLogger<DesktopIconService>.Instance, NullLogger<DesktopDiscovery>.Instance);
        for (int i = 0; i < 80; i++)
        {
            if (DesktopDiagnostics.Unchanged(await verifier.ReadAsync(), _original)) return;
            await Task.Delay(100);
        }
        throw new InvalidOperationException("Desktop baseline not restored.");
    }
}
