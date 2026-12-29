using System.Diagnostics;
using System.Windows;
using DesktopOrganizer.App.Desktop;
using DesktopOrganizer.App.ViewModels;
using DesktopOrganizer.App.Views;
using DesktopOrganizer.Core.Desktop;
using DesktopOrganizer.Core.Models;
using DesktopOrganizer.Core.Storage;
using DesktopOrganizer.Infrastructure.Interop;
using Microsoft.Extensions.Logging.Abstractions;

internal static class Program
{
    internal static bool IncludeImages { get; private set; }

    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--ui-self-test"]) return OfflineUi.Run();
        if (!DesktopDiagnostics.AllowSmoke(ref args)) return 2;
        if (args.FirstOrDefault() == "--include-images") { IncludeImages = true; args = args[1..]; }
        using var owner = DesktopSession.TryAcquire();
        if (owner is null) { Console.Error.WriteLine("Desktop is busy."); return 2; }
        if (args.Length == 1 && args[0] == "--parking-drop-probe") return ParkingDropProbe.Run();
        if (args.Length == 2 && args[0] == "--notify-smoke-removal")
        {
            try
            {
                try { System.IO.File.GetAttributes(args[1]); throw new InvalidOperationException("Refusing to announce removal of a file that still exists."); }
                catch (System.IO.FileNotFoundException) { }
                catch (System.IO.DirectoryNotFoundException) { }
                DesktopDiagnostics.NotifySmokeItemChange(args[1], deleted: true);
                Console.WriteLine("Published Shell removal notification for an already absent, guarded smoke fixture.");
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error.Message); return 1; }
        }
        if (args.Length == 1 && args[0] == "--composition-ab") return CompositionAB.Run();
        if (args.Length == 1 && args[0] == "--outline-composition")
        {
            foreach (var line in DesktopDiagnostics.CheckMarqueeCompositionLease()) Console.WriteLine(line);
            return 0;
        }
        if (args.Length == 1 && args[0] == "--selection-enumeration")
        {
            var handles = new DesktopDiscovery(NullLogger<DesktopDiscovery>.Instance).Find() ?? throw new InvalidOperationException("No desktop.");
            using var reader = new DesktopIconService(NullLogger<DesktopIconService>.Instance, NullLogger<DesktopDiscovery>.Instance);
            Console.WriteLine(DesktopDiagnostics.ProbeSelectionEnumerationAsync(handles, reader).GetAwaiter().GetResult());
            return 0;
        }
        if (args.Length == 1 && args[0] == "--icons-smoke") return DesktopSmoke.Run();
        if (args.Length == 1 && args[0] == "--explorer-stability-smoke") return ExplorerStabilitySmoke.Run();
        if (args.Length == 1 && args[0] == "--rendering-smoke") return RenderingSmoke.Run();
        if (args.Length == 1 && args[0] == "--rendering-smoke-background") return RenderingSmoke.Run(showDesktop: false);
        if (args.Length == 1 && args[0] == "--animation-cadence") return AnimationCadenceSmoke.Run();
        if (args.Length == 1 && args[0] == "--input-hit-smoke") return InputHitSmoke.Run();
        if (args.Length != 0) { Console.Error.WriteLine("Unknown benchmark."); return 2; }
        var app = new Application();
        LoadResources(app);
        var discovery = new DesktopDiscovery(NullLogger<DesktopDiscovery>.Instance);
        using var host = new Win32DesktopHost(discovery, NullLogger<Win32DesktopHost>.Instance);
        using var desktop = new DesktopIntegrationService(host, new FenceBitmapRenderer(), NullLogger<DesktopIntegrationService>.Instance);
        var original = new Fence(Guid.NewGuid(), "Performance probe", 600, 120, 450, 350);
        using var vm = new MainWindowViewModel(new ProbeStore(original), NullLogger<MainWindowViewModel>.Instance, desktop);
        var window = new MainWindow(vm);
        window.Show();
        desktop.Start();
        if (!desktop.Connection.Connected) { Console.Error.WriteLine($"{desktop.Connection.Failure} (HRESULT={desktop.Connection.HResult:X8})"); window.Close(); return 1; }
        Action<FenceInteractionEventArgs> update = host.NotifyInteraction;
        var renderer = new FenceBitmapRenderer();
        Measure("GetArea + GetScale", i => { _ = host.GetArea(); _ = host.GetScale(original); });
        Measure("Cached header 450x36", i => renderer.Render(original, new(600, 120, 450, 350), 1));
        foreach (var resize in new[] { false, true })
        {
            var hit = resize ? FenceHit.Right | FenceHit.Bottom : FenceHit.Header;
            update(new(original, InteractionPhase.Started) { Hit = hit });
            Measure(resize ? "Native resize pipeline + GDI paint" : "Native drag pipeline + GDI paint", i =>
            {
                var next = original.WithBounds(600 + i % 120, 120 + i % 60, 450 + (resize ? i % 180 : 0), 350 + (resize ? i % 120 : 0));
                update(new(next, InteractionPhase.Preview) { Hit = hit });
                host.FlushPainting();
                window.UpdateLayout();
            });
            update(new(original, InteractionPhase.Cancelled));
        }
        window.Close();
        return 0;
    }
    private static void Measure(string label, Action<int> action)
    {
        for (var i = 0; i < 20; i++) action(i);
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        double total = 0, maximum = 0;
        var duration = Stopwatch.StartNew();
        const int count = 240;
        for (var i = 0; i < count; i++)
        {
            var start = Stopwatch.GetTimestamp(); action(i);
            var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            total += ms; maximum = Math.Max(maximum, ms);
        }
        Console.WriteLine($"{label}: mean={total/count:F3}ms; max={maximum:F3}ms; updates/sec={count/duration.Elapsed.TotalSeconds:F1}; allocated/update={(GC.GetAllocatedBytesForCurrentThread()-allocated)/count:N0} bytes");
    }
    internal static void LoadResources(Application app)
    {
        foreach (var name in new[] { "GraphiteDark", "NeutralIcons", "NeutralControls" })
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
                { Source = new Uri($"/DesktopOrganizer.App;component/Themes/{name}.xaml", UriKind.Relative) });
    }

    private sealed class ProbeStore(Fence fence) : IFenceStore
    {
        public FenceLoadResult Load() => new([fence]);
        public void Save(IReadOnlyCollection<Fence> fences) => throw new InvalidOperationException("A preview benchmark must never save.");
    }
}
