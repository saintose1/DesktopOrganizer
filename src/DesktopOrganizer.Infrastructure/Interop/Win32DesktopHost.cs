using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using DesktopOrganizer.Core.Desktop;
using DesktopOrganizer.Core.Localization;
using DesktopOrganizer.Core.Models;
using Microsoft.Extensions.Logging;

namespace DesktopOrganizer.Infrastructure.Interop;

public enum FenceContextAction { ToggleCollapse, Configure, CreateNew, Delete }

[SupportedOSPlatform("windows")]
public sealed class Win32DesktopHost(DesktopDiscovery discovery, ILogger<Win32DesktopHost> logger, string? presentationRecoveryPath = null,
    ExplorerInteractionTrace? interactionTrace = null, ILogger<ShellHookBridge>? shellHookLogger = null) : IDisposable
{
    private const string ClassName = "DesktopOrganizer.FenceSurface", BackgroundClass = "DesktopOrganizer.FenceBackground", MenuOwnerClass = "DesktopOrganizer.MenuOwner";
    private static readonly NativeMethods.WindowProc Procedure = WindowProcedure;
    private static readonly HashSet<string> RegisteredClasses = [];
    private nint _menuOwner;
    private readonly DibBudget _dibBudget = new();
    internal long BitmapCapacityBytes => _dibBudget.Bytes;

    internal void TrimIdleBitmaps()
    {
        try
        {
            foreach (var surface in _windows.Values)
                if (surface.Trim(_dibBudget.UnderPressure)) break;
        }
        catch (Win32Exception error) { _logger.LogDebug(error, "Bitmap trim deferred"); }
    }

    private readonly Dictionary<Guid, NativeFenceSurface> _windows = [];
    private readonly ILogger<Win32DesktopHost> _logger = logger;
    private static readonly Dictionary<nint, (Win32DesktopHost Host, DesktopFenceInput Input)> Inputs = [];
    private static readonly Dictionary<nint, NativeFenceSurface> PaintSurfaces = [];
    private readonly HashSet<nint> _ownWindows = [];
    private readonly HashSet<nint> _destroying = [];
    private readonly DesktopIconEvents _iconEvents = new(logger, interactionTrace);
    private readonly ShellHookBridge _shellHook = new(shellHookLogger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<ShellHookBridge>.Instance);
    private readonly Guid[] _hookFenceIds = new Guid[ShellHookBridge.MaxFences];
    private int _hookFenceCount;
    private bool _shellHookEventsWired;
    private bool _attached;
    private Dictionary<string, int>? _verified;
    internal long InventoryGeneration { get; private set; }
    internal long ExplorerGeneration { get; private set; }
    public bool ShellHookAttached => _attached && _shellHook.IsAttached;
    internal bool CanClip => ShellHookAttached && !CapacityExceeded;
    internal bool CapacityExceeded { get; private set; }
    private int _inventorySize;
    internal bool ConfigureLayout(int fenceCount, int? inventorySize = null)
    {
        if (inventorySize.HasValue) _inventorySize = inventorySize.Value;
        bool overflow = fenceCount > ShellHookBridge.MaxFences || _inventorySize > ShellHookBridge.MaxItems;
        if (CapacityExceeded == overflow) return false;
        CapacityExceeded = overflow;
        _hookFenceCount = 0;
        if (overflow) _shellHook.UpdateState([], [], repaint: true);
        return true;
    }
    internal bool InventoryValid => _verified != null;
    internal void InvalidateInventory()
    {
        ++InventoryGeneration;
        _verified = null;
        _hookFenceCount = 0;
        _shellHook.UpdateState([], [], repaint: true);
    }
    internal bool AcceptInventory(long generation, IReadOnlyDictionary<string, DesktopIcon> icons)
    {
        if (generation != InventoryGeneration) return false;
        _verified = icons.ToDictionary(pair => pair.Key, pair => pair.Value.Index, FenceIconLayout.IdentityComparer);
        return true;
    }
    internal bool Verified(DesktopIcon icon) => _verified is not null &&
        _verified.TryGetValue(icon.StableId, out var known) && known == icon.Index;

    private void OnDetached()
    {
        if (!_attached || _shellHook.IsAttached) return;
        _attached = false;
        ++ExplorerGeneration;
        InvalidateInventory();
        SetQuickHide(false);
        EnvironmentChanged?.Invoke();
    }
    public bool QuickHideActive { get; private set; }
    public event Action? QuickHideRequested;
    public event Action<Guid, int>? FenceWheelScrolled;
    public event Action<Guid, FenceContextAction>? FenceContextActionRequested;
    public event Action? EnvironmentChanged;
    public ExplorerInteractionTrace Trace { get; } = interactionTrace ?? new(Microsoft.Extensions.Logging.Abstractions.NullLogger<ExplorerInteractionTrace>.Instance);
    private IReadOnlyDictionary<string, DesktopIcon> _icons = new Dictionary<string, DesktopIcon>(FenceIconLayout.IdentityComparer);
    private bool _stackingDirty;
    private ExplorerIconLayer? _iconLayer;
    private bool _probeCompositionEnabled = true;
    private readonly List<DesktopBounds> _damage = [];
    private int _suppressExplorerPaint;
    public long RepaintCount { get; private set; }
    public long BitmapPresentCount => _windows.Values.Sum(s => s.Presents);
    public double LayeredUpdateMilliseconds => _windows.Values.Sum(s => s.LayeredUpdateMilliseconds);
    public long BitmapAllocationCount => _windows.Values.Sum(s => s.BitmapAllocations);
    public long HeightGeometryUpdates => _windows.Values.Sum(s => s.HeightRegionUpdates);
    public double HeightRegionMilliseconds => _windows.Values.Sum(s => s.HeightRegionMilliseconds);
    private nint _dpiContext;
    private DesktopArea _area, _iconArea;
    private readonly Dictionary<nint, double> _monitorScales = [];
    private IReadOnlyList<(nint Monitor, DesktopArea Area, double Scale)> _topology = [];
    internal IReadOnlyList<DesktopArea> WorkAreas { get; private set; } = [];
    internal long TopologyGeneration { get; private set; }
    private bool _displayDirty;
    internal bool ValidCapture(nint window) => !_displayDirty && Handles is { } handles &&
        NativeMethods.GetParent(window) == handles.Host && NativeMethods.ProcessOf(handles.Host) == handles.ProcessId &&
        NativeMethods.GetParent(handles.IconList) == handles.DefView;
    internal static bool Changed(IReadOnlyList<(nint, DesktopArea, double)> before,
        IReadOnlyList<(nint, DesktopArea, double)> after) => !before.SequenceEqual(after);
    private bool _lastHoverOnDesktop = true;
    private bool _interactionEnabled = true;
    // A short drop commit must finish before a new native Fence collapse/drag mutates its proposal.
    // The caller's write-permission state remains independent and survives the scope.
    public bool InteractionEnabled { get => _interactionEnabled && _suppressExplorerPaint == 0; set => _interactionEnabled = value; }
    public bool HasActiveInteraction
    {
        get { foreach (var surface in _windows.Values) if (Inputs.TryGetValue(surface.Frame, out var input) && input.Input.Active) return true; return false; }
    }
    public event EventHandler<FenceInteractionEventArgs>? Interaction;
    public event Action<Guid>? VisualChanged;
    public event Action? IconPositionsChanged;
    public event Action<string, string>? IconRenamed;
    public event Action<string>? IconRemoved;
    public event Action<ExplorerPointerEvent>? ExplorerPointer;
    public event Action<DesktopPoint, bool>? HoverPointerMoved;
    public event Action? CaptureStarted;
    internal void NotifyCaptureStarted() => CaptureStarted?.Invoke();
    public (DesktopPoint Point, bool OnDesktop) ReadHoverPointer() => ReadHoverPointerAt(null);
    private (DesktopPoint Point, bool OnDesktop) ReadHoverPointerAt(NativeMethods.Point? knownPoint)
    {
        if (Handles is null || !NativeMethods.IsWindow(Handles.IconList)) return (default, false);
        var point = knownPoint ?? GetPointer();
        var target = NativeMethods.WindowFromPoint(point);
        var onDesktop = target == Handles.IconList || target == Handles.DefView || _ownWindows.Contains(target);
        return (new(point.X, point.Y), onDesktop);
    }
    private void OnHoverPointerMoved(NativeMethods.Point point)
    {
        if (HoverPointerMoved is null) return;
        var pointer = ReadHoverPointerAt(point);
        if (!pointer.OnDesktop && !_lastHoverOnDesktop) return;
        _lastHoverOnDesktop = pointer.OnDesktop;
        _iconEvents.HoverCoalesceMs = pointer.OnDesktop ? 16 : 33;
        HoverPointerMoved.Invoke(pointer.Point, pointer.OnDesktop);
    }
    public void CheckExplorerGesture() => _iconEvents.CheckGesture();
    internal ExplorerDrop? TakeExternalDrop() => _iconEvents.TakeExternalDrop();
    public bool HasExplorerGesture => _iconEvents.GestureActive;
    public void SetSelectionReader(IDesktopSelectionReader? reader) => _iconEvents.SelectionReader = reader;
    public event Action<Fence>? CollapseRequested;
    internal void NotifyCollapse(Fence fence) => CollapseRequested?.Invoke(fence);
    public IconGridMetrics IconMetrics { get; set; } = IconGridMetrics.Default;
    public DesktopHandles? Handles { get; private set; }
    public nint SurfaceParent => Handles?.Host ?? 0;
    public bool PresentationConnected => Handles is not null && _iconLayer is not null;
    public int SurfaceCount => _windows.Count;
    public string Diagnostics => Handles is null ? discovery.LastDiagnostics : Handles.ToString();
    internal void SetCompositionForProbe(bool enabled) { _probeCompositionEnabled = enabled; _iconLayer?.SetEnabled(enabled && _windows.Count != 0); }
    public double DpiScale => Handles is null ? 1 : Math.Max(1, NativeMethods.GetDpiForWindow(Handles.Host) / 96.0);
    internal void NotifyInteraction(FenceInteractionEventArgs args)
    {
        if (args.Phase != InteractionPhase.Preview)
            _logger.LogInformation("Desktop interaction {Phase}: Fence={Id}; X={X}; Y={Y}; Width={Width}; Height={Height}",
                args.Phase, args.Fence.Id, args.Fence.X, args.Fence.Y, args.Fence.Width, args.Fence.Height);
        Interaction?.Invoke(this, args);
    }
    internal void NotifyVisualChanged(Guid id) => VisualChanged?.Invoke(id);
    public FenceHit GetHover(Guid id) => _windows.TryGetValue(id, out var surface) && Inputs.TryGetValue(surface.Frame, out var input) ? input.Input.Hover : FenceHit.None;
    public void PollActiveInteraction()
    {
        foreach (var surface in _windows.Values)
            if (Inputs.TryGetValue(surface.Frame, out var input) && input.Input.Active) { input.Input.Poll(); break; }
    }
    public bool IsLeftButtonDown => (NativeMethods.GetAsyncKeyState(1) & 0x8000) != 0;
    public bool IsExplorerDragging
    {
        get
        {
            if (Handles is null || !NativeMethods.IsWindow(Handles.IconList)) return false;
            var thread = NativeMethods.GetWindowThreadProcessId(Handles.IconList, out _);
            var info = new NativeMethods.GuiThreadInfo { Size = (uint)Marshal.SizeOf<NativeMethods.GuiThreadInfo>() };
            return NativeMethods.GetGUIThreadInfo(thread, ref info) && info.Capture != 0;
        }
    }
    internal NativeMethods.Point GetPointer()
    {
        using var dpi = new DesktopDpiScope(_dpiContext);
        Check(NativeMethods.GetCursorPos(out var point));
        return point;
    }
    public IReadOnlyList<DesktopArea> GetMonitorAreas()
    {
        RequireHost();
        return EnumerateMonitorAreas();
    }
    public static IReadOnlyList<DesktopArea> EnumerateMonitorAreas() =>
        ReadTopology().Select(m => m.Area).ToArray();

    // Enumerate physical work areas and effective DPI together, including changes with identical HWND sizes.
    private static IReadOnlyList<(nint Monitor, DesktopArea Area, double Scale)> ReadTopology()
    {
        using var dpi = new DesktopDpiScope();
        var monitors = new List<(nint, DesktopArea, double)>();
        if (!NativeMethods.EnumDisplayMonitors(0, 0, (nint monitor, nint dc, ref NativeMethods.Rect bounds, nint parameter) =>
        {
            var info = new NativeMethods.MonitorInfo { Size = (uint)Marshal.SizeOf<NativeMethods.MonitorInfo>() };
            if (!NativeMethods.GetMonitorInfo(monitor, ref info)) return false;
            var work = info.Work;
            if (work.Right <= work.Left || work.Bottom <= work.Top) return false;
            var scale = NativeMethods.GetDpiForMonitor(monitor, 0, out var x, out _) == 0 ? Math.Max(1, x / 96.0) : 0;
            monitors.Add((monitor, new(work.Left, work.Top, work.Right - work.Left, work.Bottom - work.Top), scale));
            return true;
        }, 0) || monitors.Count == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        return monitors;
    }
    /// <summary>Visible bounds of every other Fence surface, for magnetic edges while one Fence is dragged.</summary>
    internal IReadOnlyList<DesktopBounds> OtherFenceBounds(Guid id)
    {
        var result = new List<DesktopBounds>(_windows.Count);
        foreach (var (key, surface) in _windows)
        {
            if (key == id || !Inputs.TryGetValue(surface.Frame, out var input) || input.Input.Fence is not { } fence) continue;
            result.Add(new(fence.X, fence.Y, fence.Width, FenceInteractionGeometry.VisibleHeight(fence, input.Input.Scale)));
        }
        return result;
    }
    public double GetScale(Fence fence)
    {
        nint monitor;
        using (var dpi = new DesktopDpiScope(_dpiContext))
            monitor = NativeMethods.MonitorFromPoint(new((int)Math.Clamp(fence.X + fence.Width / 2, int.MinValue, int.MaxValue), (int)Math.Clamp(fence.Y, int.MinValue, int.MaxValue)), 2);
        if (_monitorScales.TryGetValue(monitor, out var cached)) return cached;
        using var queryDpi = new DesktopDpiScope();
        var scale = NativeMethods.GetDpiForMonitor(monitor, 0, out var x, out _) == 0 ? Math.Max(1, x / 96.0) : DpiScale;
        if (_monitorScales.Count > 16) _monitorScales.Clear();
        _monitorScales[monitor] = scale;
        return scale;
    }
    internal bool Offline { get; init; }

    public bool Connect()
    {
        if (Offline) return false;
        if (HasActiveInteraction) return Handles is not null;
        var lost = false;
        foreach (var surface in _windows.Values) if (!OwnWindow(surface.Frame) || !OwnWindow(surface.Background) || NativeMethods.GetParent(surface.Frame) != SurfaceParent || NativeMethods.GetParent(surface.Background) != SurfaceParent) { lost = true; break; }
        var found = Handles is not null && !lost && discovery.Validate(Handles) ? Handles : discovery.Find();
        var handlesChanged = found != Handles || lost;
        if (handlesChanged)
        {
            ++ExplorerGeneration;
            _attached = false;
            InvalidateInventory();
            SetQuickHide(false);
            Clear(); _shellHook.Detach(); _iconLayer?.Dispose(); _iconLayer = null; Handles = found;
        }
        if (Handles is null)
        {
            _iconEvents.Connect(null);
            if (handlesChanged) EnvironmentChanged?.Invoke();
            return false;
        }
        OnDetached();
        if (!_shellHookEventsWired)
        {
            _shellHookEventsWired = true;
            _shellHook.IsBackground = IsQuickHideBackground;
            _shellHook.QuickHideRequested += () => QuickHideRequested?.Invoke();
            _shellHook.FenceWheelScrolled += OnShellHookWheel;
            _shellHook.Detached += OnDetached;
            _iconEvents.InventoryChanged += InvalidateInventory;
        }
        var hookReattached = false;
        if (!_shellHook.IsAttachedTo(Handles))
        {
            if (QuickHideActive) SetQuickHide(false);
            hookReattached = _shellHook.TryAttach(Handles);
            if (hookReattached)
            {
                _attached = true;
                ++ExplorerGeneration;
                InvalidateInventory();
            }
        }
        _iconLayer ??= new ExplorerIconLayer(Handles, discovery, _logger, presentationRecoveryPath, _probeCompositionEnabled && _windows.Count != 0, Trace);
        _iconEvents.Changed -= OnIconsChanged;
        _iconEvents.Changed += OnIconsChanged;
        _iconEvents.Renamed -= OnIconRenamed;
        _iconEvents.Renamed += OnIconRenamed;
        _iconEvents.Removed -= OnIconRemoved;
        _iconEvents.Removed += OnIconRemoved;
        _iconEvents.StackingChanged -= OnStackingChanged;
        _iconEvents.StackingChanged += OnStackingChanged;
        _iconEvents.Pointer -= OnExplorerPointer;
        _iconEvents.Pointer += OnExplorerPointer;
        _iconEvents.PointerMoved -= OnHoverPointerMoved;
        _iconEvents.PointerMoved += OnHoverPointerMoved;
        try { _iconEvents.Connect(Handles); }
        catch (Exception error) { _logger.LogWarning(error, "Desktop input/drop notifications unavailable; observation fallback remains active and connection will retry"); }
        _dpiContext = NativeMethods.GetWindowDpiAwarenessContext(SurfaceParent);
        using var dpi = new DesktopDpiScope(_dpiContext);
        Check(NativeMethods.GetClientRect(SurfaceParent, out var rect));
        var origin = new NativeMethods.Point(); Check(NativeMethods.ClientToScreen(SurfaceParent, ref origin));
        var nextArea = new DesktopArea(origin.X, origin.Y, rect.Right - rect.Left, rect.Bottom - rect.Top);
        Check(NativeMethods.GetClientRect(Handles.IconList, out rect)); origin = new(); Check(NativeMethods.ClientToScreen(Handles.IconList, ref origin));
        var nextIconArea = new DesktopArea(origin.X, origin.Y, rect.Right - rect.Left, rect.Bottom - rect.Top);
        var topology = ReadTopology();
        var geometryChanged = nextArea != _area || nextIconArea != _iconArea || _displayDirty || Changed(_topology, topology);
        _area = nextArea;
        _iconArea = nextIconArea;
        if (handlesChanged || geometryChanged)
        {
            ++TopologyGeneration;
            _topology = topology;
            WorkAreas = topology.Select(m => m.Area).ToArray();
            _displayDirty = false;
            _monitorScales.Clear();
            foreach (var monitor in topology) if (monitor.Scale > 0) _monitorScales[monitor.Monitor] = monitor.Scale;
            if (!handlesChanged) InvalidateInventory();
            _lastHoverOnDesktop = true;
            _iconEvents.HoverCoalesceMs = 16;
        }
        if (handlesChanged || hookReattached || geometryChanged) EnvironmentChanged?.Invoke();
        return true;
    }
    public DesktopArea GetArea() => _area;
    public bool Contains(Guid id) => _windows.TryGetValue(id, out var surface) && OwnWindow(surface.Frame) && OwnWindow(surface.Background);
    internal void Update(FenceFrame frame, byte[]? header)
    {
        Update(frame.Fence, frame.Layout, frame.Scale, header, frame.Thumb);
        SyncFrame(frame);
    }

    internal void SyncFrame(FenceFrame frame)
    {
        if (!_windows.TryGetValue(frame.Fence.Id, out var surface) || !Inputs.TryGetValue(surface.Frame, out var input)) return;
        input.Input.Fence = frame.Fence;
        input.Input.Scale = frame.Scale;
        input.Input.Presented = frame;
    }

    public void Update(Fence fence, FenceSurfaceLayout layout, double scale, byte[]? header, ScrollThumbMetrics? scrollThumb = null)
    {
        using var dpi = new DesktopDpiScope(_dpiContext);
        var created = false;
        if (!_windows.TryGetValue(fence.Id, out var surface))
        {
            created = true;
            var handles = RequireHost(); RegisterClass();
            var background = Create(BackgroundClass, "DesktopOrganizer Fence background", SurfaceParent, true);
            nint frame = 0;
            try
            {
                frame = Create(ClassName, $"DesktopOrganizer Fence: {fence.Name}", SurfaceParent, false);
                surface = new NativeFenceSurface(frame, background, _dibBudget);
            }
            catch { if (frame != 0) NativeMethods.DestroyWindow(frame); NativeMethods.DestroyWindow(background); throw; }
            _windows.Add(fence.Id, surface);
            _ownWindows.Add(frame); _ownWindows.Add(background);
            Inputs.Add(frame, (this, new DesktopFenceInput(this, frame) { Fence = fence, Scale = scale }));
            PaintSurfaces.Add(frame, surface); PaintSurfaces.Add(background, surface);
            _stackingDirty = true;
            if (QuickHideActive) { NativeMethods.ShowWindow(frame, 0); NativeMethods.ShowWindow(background, 0); }
            _logger.LogInformation("Created desktop Fence {Id}: frame=0x{Frame:X}; background=0x{Background:X}; Parent=0x{Parent:X}", fence.Id, frame, background, SurfaceParent);
        }
        if (!NativeMethods.IsWindow(surface.Frame) || !NativeMethods.IsWindow(surface.Background) ||
            NativeMethods.GetParent(surface.Frame) != SurfaceParent || NativeMethods.GetParent(surface.Background) != SurfaceParent)
            throw new InvalidOperationException("Desktop surface lost its validated parent.");
        if (Inputs.TryGetValue(surface.Frame, out var input))
        {
            if (input.Input.Fence.Name != fence.Name) Check(NativeMethods.SetWindowText(surface.Frame, $"DesktopOrganizer Fence: {fence.Name}"));
            input.Input.Fence = fence; input.Input.Scale = scale; input.Input.Presented = null;
        }
        var geometryChanged = created || surface.Layout != layout;
        if (geometryChanged) AddDamage(surface.Layout);
        surface.Update(fence, layout, scale, header, GetHover(fence.Id), _area, scrollThumb: scrollThumb);
        Trace.Mark("Fence.ULW/update");
        if (geometryChanged) AddDamage(layout);
        if (_stackingDirty) EnsureStacking();
        // Establish the transparent ListView backing after our layered children and their Z-order exist.
        _iconLayer?.SetEnabled(_probeCompositionEnabled);
    }
    public void Remove(Guid id)
    {
        if (!_windows.TryGetValue(id, out var surface)) return;
        if (Inputs.TryGetValue(surface.Frame, out var entry)) entry.Input.Cancel();
        _windows.Remove(id); Inputs.Remove(surface.Frame);
        _ownWindows.Remove(surface.Frame); _ownWindows.Remove(surface.Background);
        AddDamage(surface.Layout);
        PaintSurfaces.Remove(surface.Frame); PaintSurfaces.Remove(surface.Background);
        try
        {
            DestroyOwnedWindow(surface.Frame);
            DestroyOwnedWindow(surface.Background);
        }
        finally
        {
            _destroying.Remove(surface.Frame); _destroying.Remove(surface.Background);
            surface.Dispose();
        }
        if (_windows.Count == 0) _iconLayer?.SetEnabled(false);
        _logger.LogInformation("Destroyed desktop Fence {Id}", id);
    }
    private void DestroyOwnedWindow(nint window)
    {
        if (!OwnWindow(window) || _destroying.Contains(window)) return;
        if (!NativeMethods.DestroyWindow(window))
        {
            var error = Marshal.GetLastWin32Error();
            // Explorer may concurrently destroy child windows during shell restart (ERROR_INVALID_WINDOW_HANDLE).
            if (error != 1400) throw new Win32Exception(error);
        }
    }
    public HeightAnimation BeginHeightAnimation(Fence fence, FenceSurfaceLayout maximum, double scale, byte[] header)
    {
        if (!_windows.TryGetValue(fence.Id, out var surface) || !Contains(fence.Id))
            throw new InvalidOperationException("Animation requires existing validated Fence windows.");
        using var dpi = new DesktopDpiScope(_dpiContext);
        surface.PrepareHeightAnimation(fence, maximum, scale, header, GetHover(fence.Id), _area);
        SyncFenceModel(fence);
        return new HeightAnimation(this, surface, _dpiContext, SurfaceParent);
    }
    public sealed class HeightAnimation : IDisposable
    {
        private readonly Win32DesktopHost _host;
        private readonly NativeFenceSurface _surface;
        private readonly nint _dpiContext, _parent;
        private bool _disposed;
        internal HeightAnimation(Win32DesktopHost host, NativeFenceSurface surface, nint dpiContext, nint parent)
        { _host = host; _surface = surface; _dpiContext = dpiContext; _parent = parent; }
        public void Present(FenceSurfaceLayout layout)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_host.SurfaceParent != _parent || !OwnWindow(_surface.Frame) || !OwnWindow(_surface.Background) ||
                NativeMethods.GetParent(_surface.Frame) != _parent || NativeMethods.GetParent(_surface.Background) != _parent)
                throw new InvalidOperationException("Animation lost its validated desktop host.");
            using var dpi = new DesktopDpiScope(_dpiContext);
            _surface.PresentHeight(layout); // Compositor updates only: no ListView damage, invalidation or SetRedraw.
        }
        public void Dispose() { if (_disposed) return; _disposed = true; _surface.EndHeightAnimation(); }
    }
    public void Clear() { foreach (var id in _windows.Keys.ToArray()) Remove(id); }
    public void SetIcons(IReadOnlyDictionary<string, DesktopIcon> icons)
    {
        _icons = icons;
    }
    private bool IsQuickHideBackground(int x, int y)
    {
        if (!InteractionEnabled || HasActiveInteraction || Handles is not { } handles || !_shellHook.IsAttachedTo(handles))
            return false;
        using var dpi = new DesktopDpiScope(_dpiContext);
        var point = new NativeMethods.Point(x, y);
        if (!NativeMethods.ClientToScreen(handles.IconList, ref point)) return false;
        var target = NativeMethods.WindowFromPoint(point);
        if (target != handles.IconList && target != handles.DefView) return false;
        if (QuickHideActive) return true;
        // The native clip describes the content only. Include headers, borders and collapsed groups.
        foreach (var surface in _windows.Values)
        {
            if (!OwnWindow(surface.Frame) || !NativeMethods.GetWindowRect(surface.Frame, out var rect) ||
                (point.X >= rect.Left && point.X < rect.Right && point.Y >= rect.Top && point.Y < rect.Bottom)) return false;
        }
        return true;
    }

    public void SetQuickHide(bool hidden)
    {
        if (QuickHideActive == hidden || (hidden && !_shellHook.IsAttached)) return;
        _shellHook.HideAll = hidden;
        if (hidden && !_shellHook.HideAll) return;
        QuickHideActive = hidden;
        var cmd = hidden ? 0 : 8; // SW_HIDE : SW_SHOWNA
        foreach (var surface in _windows.Values)
        {
            if (OwnWindow(surface.Frame)) NativeMethods.ShowWindow(surface.Frame, cmd);
            if (OwnWindow(surface.Background)) NativeMethods.ShowWindow(surface.Background, cmd);
        }
        if (!hidden) EnsureStacking();
        _logger.LogInformation("Desktop Quick-Hide {State}", hidden ? "enabled" : "disabled");
    }
    public void SyncShellHook(IReadOnlyList<Fence> fences, IReadOnlyDictionary<string, DesktopIcon> matched,
        (Guid Id, double Height)? animatedHeight = null, IReadOnlySet<Guid>? scrollableFences = null, bool repaint = false) =>
        PublishFrame(fences, matched, animatedHeight, scrollableFences, repaint);

    internal void PublishFrame(IReadOnlyList<Fence> fences, IReadOnlyDictionary<string, DesktopIcon> matched,
        (Guid Id, double Height)? animatedHeight, IReadOnlySet<Guid>? scrollableFences, bool repaint,
        (Fence Fence, double Scale)? preview = null, FenceFrame? projected = null)
    {
        if (!ShellHookAttached || Handles is null || _verified is null) return;
        var count = fences.Count;
        if (CapacityExceeded || count > ShellHookBridge.MaxFences)
        {
            _hookFenceCount = 0;
            _shellHook.UpdateState([], [], repaint);
            return;
        }
        var routingChanged = _hookFenceCount != count;
        Span<FenceClipDescriptor> descriptors = stackalloc FenceClipDescriptor[count];
        Span<byte> rules = stackalloc byte[ShellHookBridge.MaxItems];
        rules.Clear();
        var maxIndex = -1;
        _hookFenceCount = count;

        for (var i = 0; i < count; i++)
        {
            var fence = fences[i];
            var moving = preview.HasValue && preview.Value.Fence.Id == fence.Id;
            if (moving) fence = preview!.Value.Fence;
            routingChanged |= _hookFenceIds[i] != fence.Id;
            _hookFenceIds[i] = fence.Id;
            if (!_windows.TryGetValue(fence.Id, out var surface))
            {
                descriptors[i] = default; // No reachable header. Leave these items unfiltered in Explorer.
                continue;
            }
            var scale = moving ? preview!.Value.Scale : GetScale(fence);
            var animating = animatedHeight is { } anim && anim.Id == fence.Id;
            var visibleHeight = animating ? animatedHeight!.Value.Height : FenceInteractionGeometry.VisibleHeight(fence, scale);
            // The first publish may precede the native present. Never borrow a different generation's geometry.
            var frame = projected is { } current && current.Fence.Id == fence.Id ? current :
                Inputs.TryGetValue(surface.Frame, out var input) ? input.Input.Presented : null;
            var (left, top, right, bottom) = frame is { } state &&
                state.ExplorerGeneration == ExplorerGeneration && state.TopologyGeneration == TopologyGeneration &&
                ReferenceEquals(state.Fence, fence) && state.Scale == scale && state.Height == visibleHeight
                ? state.ShellClip(_iconArea)
                : FenceFrame.ShellClip(fence, scale, visibleHeight, _iconArea);
            uint flags = 0;
            if (fence.IsCollapsed && !animating) flags |= FenceClipDescriptor.FlagCollapsed;
            if (!animating && !fence.IsSearch && !fence.IsCollapsed &&
                (scrollableFences?.Contains(fence.Id) ?? FenceScrollGeometry.MaxOffset(fence, IconMetrics, scale) > 1))
                flags |= FenceClipDescriptor.FlagScrollable;
            if (animating) flags |= FenceClipDescriptor.FlagAnimating;
            descriptors[i] = new() { Left = left, Top = top, Right = right, Bottom = bottom, Flags = flags };

            var collapsedAndIdle = fence.IsCollapsed && !animating;
            var rule = collapsedAndIdle ? ShellHookBridge.ItemRuleHidden : (byte)(ShellHookBridge.ItemRuleClipBase + i);
            foreach (var assigned in fence.Icons)
            {
                if (!matched.TryGetValue(assigned.StableId, out var icon)) continue;
                if (!Verified(icon)) { InvalidateInventory(); OnIconsChanged(); return; }
                var idx = icon.Index;
                if ((uint)idx >= ShellHookBridge.MaxItems) { InvalidateInventory(); OnIconsChanged(); return; }
                // The live item rect can move during the Shell call. Both paint and input intersect it with this clip.
                rules[idx] = rule;
                if (idx > maxIndex) maxIndex = idx;
            }
        }
        _shellHook.UpdateState(descriptors, maxIndex >= 0 ? rules[..(maxIndex + 1)] : [], repaint, routingChanged);
    }
    private void OnShellHookWheel(int fenceIndex, int delta)
    {
        if (CanClip && _verified != null && fenceIndex >= 0 && fenceIndex < _hookFenceCount)
            FenceWheelScrolled?.Invoke(_hookFenceIds[fenceIndex], delta);
    }
    internal void ShowFenceContextMenu(Fence fence, NativeMethods.Point pointer)
    {
        var menuWindow = EnsureMenuOwner();
        var menu = TrayNative.CreatePopupMenu();
        if (menu == 0) return;
        uint selected;
        try
        {
            if (!fence.IsSearch)
                TrayNative.AppendMenu(menu, 0, 1, fence.IsCollapsed ? Texts.T("Развернуть группу") : Texts.T("Свернуть группу"));
            TrayNative.AppendMenu(menu, 0, 2, Texts.T("Настроить группу…"));
            TrayNative.AppendMenu(menu, 0, 3, Texts.T("Создать новую группу"));
            TrayNative.AppendMenu(menu, 0x800, 0, ""); // MF_SEPARATOR
            TrayNative.AppendMenu(menu, 0, 4, Texts.T("Удалить группу"));
            // Use a process-owned hidden popup owner rather than a child of Explorer's SHELLDLL_DefView
            // so SetForegroundWindow never activates Progman or attaches input threads across processes.
            NativeMethods.SetForegroundWindow(menuWindow);
            selected = TrayNative.TrackPopupMenu(menu, 0x100 | 2, pointer.X, pointer.Y, 0, menuWindow, 0);
            NativeMethods.PostMessage(menuWindow, 0, 0, 0);
        }
        finally { TrayNative.DestroyMenu(menu); }

        var action = selected switch
        {
            1 => (FenceContextAction?)FenceContextAction.ToggleCollapse,
            2 => FenceContextAction.Configure,
            3 => FenceContextAction.CreateNew,
            4 => FenceContextAction.Delete,
            _ => null
        };
        if (action is { } chosen) FenceContextActionRequested?.Invoke(fence.Id, chosen);
    }
    public void ReconcileExplorerPresentation()
    {
        if (HasActiveInteraction || HasExplorerGesture || IsExplorerDragging || _suppressExplorerPaint != 0) return;
        _iconLayer?.EnsureComposition();
        EnsureStacking();
    }
    public void SyncFenceModel(Fence fence)
    {
        if (_windows.TryGetValue(fence.Id, out var surface) && Inputs.TryGetValue(surface.Frame, out var input)) input.Input.Fence = fence;
    }
    public IDisposable SuppressExplorerPainting()
    {
        _suppressExplorerPaint++;
        return new PaintScope(this);
    }
    private sealed class PaintScope(Win32DesktopHost host) : IDisposable
    {
        private bool _disposed;
        public void Dispose() { if (_disposed) return; _disposed = true; host._damage.Clear(); host._suppressExplorerPaint--; }
    }
    public void SetIconTargets(IReadOnlyList<DesktopIconTarget> targets)
    {
        foreach (var target in targets)
        {
            if (_icons.TryGetValue(target.StableId, out var icon))
            {
                _damage.Add(icon.Bounds);
                _damage.Add(icon.Bounds with { X = icon.Bounds.X + target.Position.X - icon.Position.X, Y = icon.Bounds.Y + target.Position.Y - icon.Position.Y });
            }
        }
    }
    // Last model entry is topmost for drop, wheel and both window layers.
    private Guid[] _order = [];
    internal void SetStackOrder(IReadOnlyList<Fence> fences)
    {
        if (_order.Length == fences.Count && _order.SequenceEqual(fences.Select(f => f.Id))) return;
        _order = fences.Select(f => f.Id).ToArray();
        _stackingDirty = true;
    }
    public void EnsureStacking()
    {
        if (Handles is null) return;
        var listSeen = false;
        var ordered = _order.Length == 0 ? _windows.Values.ToArray() :
            _order.Where(_windows.ContainsKey).Select(id => _windows[id]).ToArray();
        int frame = ordered.Length, body = ordered.Length;
        bool framesWrong = false, bodiesWrong = false;
        var iconLayer = Handles.IconList;
        for (var sibling = NativeMethods.GetWindow(SurfaceParent, 5); sibling != 0; sibling = NativeMethods.GetWindow(sibling, 2))
        {
            if (sibling == iconLayer) listSeen = true;
            if (PaintSurfaces.TryGetValue(sibling, out var surface))
            {
                if (sibling == surface.Frame && (listSeen || --frame < 0 || ordered[frame] != surface)) framesWrong = true;
                if (sibling == surface.Background && (!listSeen || --body < 0 || ordered[body] != surface)) bodiesWrong = true;
            }
        }
        _stackingDirty = false;
        var count = (framesWrong ? ordered.Length : 0) + (bodiesWrong ? ordered.Length : 0);
        if (count == 0) return;
        var batch = NativeMethods.BeginDeferWindowPos(count);
        if (batch == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        // A ListView focus/reorder must not also reorder every already-correct body HWND.
        // Cached layered images are composed in the new order without a GDI erase/repaint cascade.
        const uint flags = 0x21B; // NOMOVE | NOSIZE | NOACTIVATE | NOREDRAW | NOOWNERZORDER
        foreach (var surface in ordered)
        {
            if (bodiesWrong && OwnWindow(surface.Background))
                batch = NativeMethods.DeferWindowPos(batch, surface.Background, iconLayer, 0, 0, 0, 0, flags);
            if (batch == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        nint above = 0;
        foreach (var surface in ordered.Reverse())
        {
            if (!OwnWindow(surface.Frame)) continue;
            if (framesWrong)
                batch = NativeMethods.DeferWindowPos(batch, surface.Frame, above, 0, 0, 0, 0, flags);
            if (batch == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            above = surface.Frame;
        }
        Check(NativeMethods.EndDeferWindowPos(batch));
        Trace.Mark("Stacking.corrected.frames", framesWrong ? ordered.Length : 0);
        Trace.Mark("Stacking.corrected.bodies", bodiesWrong ? ordered.Length : 0);
    }
    /// <summary>Finish the single Explorer dirty-region repaint following a surface/icon presentation.</summary>
    public void FlushPainting()
    {
        FlushDamage();
    }
    private void AddDamage(FenceSurfaceLayout layout)
    { if (layout.Width > 0 && layout.Height > 0) _damage.Add(new(layout.X, layout.Y, layout.Width, layout.Height)); }
    public void FlushDamage()
    {
        if (_suppressExplorerPaint != 0) { _damage.Clear(); return; }
        if (_damage.Count == 0) return;
        if (Handles is null || !NativeMethods.IsWindow(Handles.IconList) || NativeMethods.ProcessOf(Handles.IconList) != Handles.ProcessId) { _damage.Clear(); return; }
        var rectangles = DesktopDamage.Clip(_damage, _iconArea); _damage.Clear();
        if (rectangles.Count == 0) return;
        var region = NativeMethods.CreateRectRgn(0, 0, 0, 0);
        if (region == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        var part = NativeMethods.CreateRectRgn(0, 0, 0, 0);
        try
        {
            if (part == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            foreach (var rect in rectangles)
            {
                Check(NativeMethods.SetRectRgn(part, rect.X, rect.Y, rect.X + rect.Width, rect.Y + rect.Height));
                if (NativeMethods.CombineRgn(region, region, part, 2) == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            Check(NativeMethods.RedrawWindow(Handles.IconList, 0, region, 0x45)); // INVALIDATE | ERASE | NOCHILDREN. Clear old glyphs with the transparent key, never repaint the whole desktop.
            Trace.Mark("RedrawWindow.ListView.damage");
            RepaintCount++;
        }
        finally { if (part != 0) NativeMethods.DeleteObject(part); NativeMethods.DeleteObject(region); }
    }
    private void OnExplorerPointer(ExplorerPointerEvent input)
    {
        ExplorerPointer?.Invoke(input);
    }
    private void OnStackingChanged()
    {
        try
        {
            // Z-order is presentation only: do not wait for post-drop/polling to restore headers
            // when Explorer raises its ListView on focus. No icon move/layout/save is performed.
            EnsureStacking();
        }
        catch (Exception error) { _logger.LogWarning(error, "Desktop stacking notification interrupted"); }
    }
    private void OnIconsChanged()
    {
        try { IconPositionsChanged?.Invoke(); }
        catch (Exception error) { _logger.LogWarning(error, "Desktop notification interrupted"); }
    }
    private void OnIconRenamed(string before, string after) => IconRenamed?.Invoke(before, after);
    private void OnIconRemoved(string identity) => IconRemoved?.Invoke(identity);
    public void Dispose()
    {
        _shellHook.Detached -= OnDetached;
        _shellHook.Dispose(); _iconEvents.Dispose(); Clear(); _iconLayer?.Dispose(); _iconLayer = null; Handles = null;
        if (_menuOwner != 0)
        {
            if (NativeMethods.IsWindow(_menuOwner)) NativeMethods.DestroyWindow(_menuOwner);
            _menuOwner = 0;
        }
    }
    private nint EnsureMenuOwner()
    {
        if (_menuOwner != 0 && NativeMethods.IsWindow(_menuOwner)) return _menuOwner;
        RegisterClass();
        _menuOwner = NativeMethods.CreateWindowEx(NativeMethods.ToolWindow | NativeMethods.NoActivate,
            MenuOwnerClass, "", 0x80000000, 0, 0, 0, 0, 0, 0, NativeMethods.GetModuleHandle(null), 0);
        if (_menuOwner == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        return _menuOwner;
    }
    private DesktopHandles RequireHost()
    {
        if (Handles is null || !discovery.Validate(Handles)) throw new InvalidOperationException("Desktop host no longer valid.");
        return Handles;
    }
    private static nint Create(string className, string title, nint parent, bool transparent)
    {
        var window = NativeMethods.CreateWindowEx(NativeMethods.Layered | NativeMethods.NoActivate | NativeMethods.ToolWindow | (transparent ? NativeMethods.Transparent : 0),
            className, title, NativeMethods.Child | NativeMethods.Visible | (transparent ? NativeMethods.Disabled : 0), 0, 0, 1, 1, parent, 0, NativeMethods.GetModuleHandle(null), 0);
        if (window == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        return window;
    }
    private static bool OwnWindow(nint window) => NativeMethods.IsWindow(window) && NativeMethods.ProcessOf(window) == (uint)Environment.ProcessId &&
        NativeMethods.ClassOf(window) is ClassName or BackgroundClass;
    private static void Check(bool success) { if (!success) throw new Win32Exception(Marshal.GetLastWin32Error()); }
    private static void RegisterClass()
    {
        if (RegisteredClasses.Count == 3) return;
        foreach (var name in new[] { ClassName, BackgroundClass, MenuOwnerClass })
        {
            if (RegisteredClasses.Contains(name)) continue;
            var definition = new NativeMethods.WindowClass { Size = (uint)Marshal.SizeOf<NativeMethods.WindowClass>(), Procedure = Procedure, Instance = NativeMethods.GetModuleHandle(null), ClassName = name };
            if (NativeMethods.RegisterClassEx(ref definition) == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            RegisteredClasses.Add(name);
        }
    }
    private static nint WindowProcedure(nint window, uint message, nint wParam, nint lParam)
    {
        try
        {
            if (PaintSurfaces.TryGetValue(window, out var surface))
            {
                if (message == 0xF) { surface.Paint(window); return 0; }
                if (message == 0x14) return 1;
                if (window == surface.Background && message == 0x84) return -1;
            }
            if (Inputs.TryGetValue(window, out var entry))
            {
                if (message is 0x7E or 0x2E0 or 0x2E2 or 0x2E3 or 0x1A)
                {
                    entry.Host._displayDirty = true;
                    entry.Host._monitorScales.Clear();
                    entry.Input.Cancel();
                }
                if (message == 0x82) { Inputs.Remove(window); entry.Host._destroying.Add(window); }
                try { if (entry.Input.Process(message, lParam, out var result)) return result; }
                catch (Exception exception) { entry.Host._logger.LogError(exception, "Desktop mouse interaction failed"); entry.Input.Cancel(); }
            }
        }
        catch (Exception exception) { System.Diagnostics.Debug.WriteLine(exception); }
        return NativeMethods.DefWindowProc(window, message, wParam, lParam);
    }
}
