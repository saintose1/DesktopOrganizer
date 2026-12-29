using System.ComponentModel;
using System.Diagnostics;
using DesktopOrganizer.Core.Desktop;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;

namespace DesktopOrganizer.Infrastructure.Interop;

/// <summary>Read-only native gesture and Shell item notifications; Explorer owns all mouse delivery.</summary>
[SupportedOSPlatform("windows")]
internal sealed class DesktopIconEvents : IDisposable
{
    private readonly NativeMethods.WinEventProc _callback;
    private readonly ILogger _logger;
    private readonly ExplorerInteractionTrace? _trace;
    private readonly List<nint> _hooks = [];
    private readonly List<(uint Registration, nint Pidl)> _shellNotifications = [];
    private DesktopHandles? _handles;
    private const string ReceiverClass = "DesktopOrganizer.IconDropNotifications";
    private static readonly NativeMethods.WindowProc ReceiverProcedure = OnMessage;
    private static readonly Dictionary<nint, DesktopIconEvents> Receivers = [];
    private static bool _registered;
    private nint _receiver;
    private bool _desktopPress;
    private uint _oleThread;
    private uint _externalThread;
    private long _externalRelease;
    private bool _externalEnded;
    private DesktopPoint _externalPoint;
    private readonly HashSet<string> _created = new(FenceIconLayout.IdentityComparer);

    private void ResetExternal()
    {
        _externalThread = 0;
        _externalRelease = 0;
        _externalEnded = false;
        _created.Clear();
    }

    internal ExplorerDrop? TakeExternalDrop()
    {
        if (!_externalEnded || _externalRelease == 0) return null;
        var ids = _created.ToArray();
        var timely = Stopwatch.GetElapsedTime(_externalRelease) < TimeSpan.FromSeconds(2);
        ResetExternal();
        return timely && ids.Length > 0 ? new ExplorerDrop(ids, ids[0], _externalPoint, true) : null;
    }
    private long _releasedAt;

    internal static bool LostRelease(bool validHost, bool interactive, bool pressed, bool capture, bool ole, TimeSpan quiet) =>
        !validHost || (interactive && !pressed && !capture && !ole && quiet >= TimeSpan.FromMilliseconds(250));

    internal void CheckGesture()
    {
        if (!_desktopPress || _handles is not { } handles) return;
        var thread = NativeMethods.GetWindowThreadProcessId(handles.IconList, out var pid);
        var valid = thread != 0 && pid == handles.ProcessId && NativeMethods.GetParent(handles.IconList) == handles.DefView;
        var active = NativeMethods.GetCursorPos(out _);
        var down = (NativeMethods.GetAsyncKeyState(1) & 0x8000) != 0;
        var capture = valid && Captured(thread);
        var ole = _oleThread != 0 && _oleThread != thread && Captured(_oleThread);
        if (!active || down || capture || ole) _releasedAt = 0;
        else if (_releasedAt == 0) _releasedAt = Stopwatch.GetTimestamp();
        if (LostRelease(valid, active, down, capture, ole, Stopwatch.GetElapsedTime(_releasedAt))) CancelPress();

        static bool Captured(uint tid)
        {
            var info = new NativeMethods.GuiThreadInfo { Size = (uint)Marshal.SizeOf<NativeMethods.GuiThreadInfo>() };
            return NativeMethods.GetGUIThreadInfo(tid, ref info) && info.Capture != 0;
        }
    }

    private void CancelPress()
    {
        if (!_desktopPress) return;
        _desktopPress = _dragNotified = false;
        _oleThread = 0;
        Pointer?.Invoke(new(ExplorerPointerPhase.Cancelled, default, false, false));
    }
    private NativeMethods.Point _pressPoint;
    private bool _dragNotified;
    private int _dragX, _dragY;
    private long _lastHoverNotifyAt;
    private NativeMethods.Point _lastHoverPoint;
    private bool _hasHoverPoint;
    private const uint ShellChanged = 0x8003;
    public IDesktopSelectionReader? SelectionReader { get; set; }
    public int HoverCoalesceMs { get; set; } = 16;
    public bool GestureActive => _desktopPress;
    public event Action? Changed;
    public event Action? InventoryChanged;
    public event Action<string, string>? Renamed;
    public event Action<string>? Removed;
    public event Action? StackingChanged;
    public event Action<ExplorerPointerEvent>? Pointer;
    public event Action<NativeMethods.Point>? PointerMoved;
    public DesktopIconEvents(ILogger logger, ExplorerInteractionTrace? trace = null) { _callback = OnEvent; _logger = logger; _trace = trace; }
    public void Connect(DesktopHandles? handles)
    {
        if (_handles == handles && (handles is null || _receiver != 0)) return;
        Dispose(); _handles = handles;
        if (handles is null) return;
        try
        {
            if (!_registered)
            {
                var definition = new NativeMethods.WindowClass { Size = (uint)Marshal.SizeOf<NativeMethods.WindowClass>(),
                    Procedure = ReceiverProcedure, Instance = NativeMethods.GetModuleHandle(null), ClassName = ReceiverClass };
                if (NativeMethods.RegisterClassEx(ref definition) == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
                _registered = true;
            }
            _receiver = NativeMethods.CreateWindowEx(0, ReceiverClass, "", 0, 0, 0, 0, 0, -3, 0, NativeMethods.GetModuleHandle(null), 0); // HWND_MESSAGE
            if (_receiver == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            Receivers.Add(_receiver, this);
            if (!NativeMethods.RegisterRawInputDevices([new() { Page = 1, Usage = 2, Flags = 0x100, Target = _receiver }], 1,
                    (uint)Marshal.SizeOf<NativeMethods.RawInputDevice>())) throw new Win32Exception(Marshal.GetLastWin32Error());
            foreach (var range in new[] { (0x8u, 0x9u), (0xEu, 0xFu), (0x800Bu, 0x800Cu), (0x8004u, 0x8004u), (0x8000u, 0x8001u) })
            {
                var hook = NativeMethods.SetWinEventHook(range.Item1, range.Item2, 0, _callback, handles.ProcessId, 0, 2); // OUTOFCONTEXT | SKIPOWNPROCESS
                if (hook == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
                _hooks.Add(hook);
            }
            RegisterShellNotifications();
        }
        catch { Dispose(); throw; }
    }
    private static nint OnMessage(nint window, uint message, nint wParam, nint lParam)
    {
        if (message == ShellChanged && Receivers.TryGetValue(window, out var shellReceiver))
        {
            shellReceiver.OnShellChanged(wParam, unchecked((uint)(long)lParam)); return 0;
        }
        if (message == 0xFF && Receivers.TryGetValue(window, out var receiver))
        {
            try
            {
                var size = (uint)Marshal.SizeOf<NativeMethods.RawInput>();
                if (NativeMethods.GetRawInputData(lParam, 0x10000003, out var input, ref size, (uint)Marshal.SizeOf<NativeMethods.RawInputHeader>()) != uint.MaxValue && input.Header.Type == 0)
                {
                    var buttons = input.Mouse.Buttons;
                    if (!receiver.ShouldProcessRawMouse(buttons)) return NativeMethods.DefWindowProc(window, message, wParam, lParam);
                    using var dpi = new DesktopDpiScope();
                    // WM_INPUT's queued screen point preserves the press origin even if the cursor has since moved.
                    var point = MouseMessagePoint.Unpack(NativeMethods.GetMessagePos());
                    receiver.OnRawMouse(buttons, point);
                    receiver.NotifyPointerMoved(buttons, point);
                }
            }
            catch (Exception error) { System.Diagnostics.Debug.WriteLine(error); }
        }
        return NativeMethods.DefWindowProc(window, message, wParam, lParam);
    }
    private bool ShouldProcessRawMouse(ushort buttons)
    {
        if (_desktopPress || (buttons & 3) != 0) return true;
        if (PointerMoved is null) return false;
        if (buttons != 0) return true;
        return _lastHoverNotifyAt == 0 || Stopwatch.GetElapsedTime(_lastHoverNotifyAt).TotalMilliseconds >= HoverCoalesceMs;
    }
    private void NotifyPointerMoved(ushort buttons, NativeMethods.Point point)
    {
        var handler = PointerMoved;
        if (handler is null) return;
        // High-polling mice (up to 1000 Hz) fire WM_INPUT even while another app is active.
        // Deliver button transitions immediately, and coalesce pure movement.
        if (buttons == 0)
        {
            if (_hasHoverPoint && point.X == _lastHoverPoint.X && point.Y == _lastHoverPoint.Y) return;
            var now = Stopwatch.GetTimestamp();
            if (_lastHoverNotifyAt != 0 && Stopwatch.GetElapsedTime(_lastHoverNotifyAt, now).TotalMilliseconds < HoverCoalesceMs) return;
            _lastHoverNotifyAt = now;
        }
        else _lastHoverNotifyAt = Stopwatch.GetTimestamp();
        _lastHoverPoint = point; _hasHoverPoint = true;
        handler.Invoke(point);
    }
    private void OnRawMouse(ushort buttons, NativeMethods.Point point)
    {
        if (_handles is null) return;
        if ((buttons & 1) != 0)
        {
            var target = NativeMethods.WindowFromPoint(point);
            ResetExternal();
            var onDesktop = target == _handles.IconList || target == _handles.DefView;
            if (onDesktop) BeginPress(point);
        }
        if (_desktopPress && !_dragNotified &&
            (Math.Abs((long)point.X - _pressPoint.X) > _dragX || Math.Abs((long)point.Y - _pressPoint.Y) > _dragY)) NotifyDrag();
        if ((buttons & 2) != 0 && !_desktopPress && _externalThread != 0)
        {
            var target = NativeMethods.WindowFromPoint(point);
            if (target == _handles.IconList || target == _handles.DefView)
            {
                _externalPoint = new(point.X, point.Y);
                _externalRelease = Stopwatch.GetTimestamp();
                Changed?.Invoke();
            }
            else ResetExternal();
        }
        if ((buttons & 2) != 0 && _desktopPress) // RI_MOUSE_LEFT_BUTTON_UP
        {
            _desktopPress = false;
            var target = NativeMethods.WindowFromPoint(point);
            var desktopTarget = target == _handles.IconList || target == _handles.DefView ||
                NativeMethods.GetParent(target) == _handles.DefView && NativeMethods.ClassOf(target) == "DesktopOrganizer.FenceSurface";
            Pointer?.Invoke(new(ExplorerPointerPhase.Released, new(point.X, point.Y), false, desktopTarget));
            Changed?.Invoke();
        }
    }
    private void BeginPress(NativeMethods.Point point)
    {
        _trace?.Begin();
        _releasedAt = 0; _oleThread = 0;
        _desktopPress = true; _pressPoint = point; _dragNotified = false;
        _dragX = Math.Max(4, NativeMethods.GetSystemMetrics(68)); _dragY = Math.Max(4, NativeMethods.GetSystemMetrics(69));
        var selection = SelectionReader?.ReadSelectionAsync(new(point.X, point.Y));
        Pointer?.Invoke(new(ExplorerPointerPhase.Pressed, new(point.X, point.Y), false, true) { SelectionSnapshot = selection });
    }
    private void NotifyDrag()
    {
        if (!_desktopPress || _dragNotified) return;
        _dragNotified = true;
        Pointer?.Invoke(new(ExplorerPointerPhase.DragStarted, new(_pressPoint.X, _pressPoint.Y), false, true));
    }
    private void OnEvent(nint hook, uint kind, nint window, int objectId, int childId, uint thread, uint time)
    {
        var handles = _handles;
        if (handles is null || !NativeMethods.IsWindow(handles.IconList)) return;
        if (kind == 0xE && !_desktopPress && NativeMethods.ClassOf(NativeMethods.GetAncestor(window, 2)) == "CabinetWClass")
        {
            ResetExternal();
            _externalThread = thread;
            return;
        }
        if (kind == 0xF && thread != 0 && thread == _externalThread)
        {
            _externalEnded = true;
            Changed?.Invoke();
            return;
        }
        if (kind >= 0x8000 && window != handles.IconList) return;
        if (kind is 0x8000 or 0x8001 or 0x800C && (objectId != -4 || childId <= 0)) return; // OBJID_CLIENT item only
        // OLE owns capture on its own window during a drag; its CAPTUREEND marks the end of Explorer's drop.
        if (kind < 0x8000 && !(kind is 0xF or 0x9 && _dragNotified) &&
            window != handles.IconList && window != handles.DefView && window != handles.Progman && window != handles.WorkerW) return;
        // Subscribers enqueue work and do not make Shell/COM calls from the reentrant callback.
        if (kind is 0x8000 or 0x8001 or 0x800C || kind == 0x8004 && objectId == -4)
        {
            InventoryChanged?.Invoke();
            if (kind == 0x8004) Changed?.Invoke();
        }
        // Pure Z-order reorder (e.g., Alt-Tab / focus change) only updates Fence stacking, never full icon enumeration.
        if (kind == 0x8004) { StackingChanged?.Invoke(); return; }
        if (kind == 0x8) return;
        if (kind == 0xE) { _oleThread = thread; NotifyDrag(); }
        if (kind == 0xF) _oleThread = 0;
        if (kind == 0xF) _trace?.Mark("Explorer.OLE.end");
        if (kind == 0x9 && _dragNotified) _trace?.Mark("Explorer.capture.end");
        if (kind == 0xF && _desktopPress && _dragNotified && (NativeMethods.GetAsyncKeyState(1) & 0x8000) != 0)
        {
            // Escape/right-button cancellation can finish OLE while the physical left button is still held.
            CancelPress();
        }
        Changed?.Invoke();
    }
    private void RegisterShellNotifications()
    {
        foreach (var folder in new[] { new Guid("B4BFCC3A-DB2C-424C-B029-7FE99A87C641"), new Guid("C4AA340D-F20F-4863-AFEF-F87EF2E6BA25") })
        {
            var id = folder;
            nint pidl = 0;
            try
            {
                Marshal.ThrowExceptionForHR(SHGetKnownFolderIDList(ref id, 0, 0, out pidl));
                var entry = new ShellChangeEntry { Pidl = pidl };
                const int events = 0x1 | 0x2 | 0x4 | 0x8 | 0x10 | 0x1000 | 0x2000 | 0x20000; // rename/create/delete/update immediate desktop children
                var registration = SHChangeNotifyRegister(_receiver, 0x8003, events, ShellChanged, 1, ref entry); // INTERRUPT | SHELL | NEWDELIVERY
                if (registration == 0) throw new InvalidOperationException("Shell desktop membership registration failed.");
                _shellNotifications.Add((registration, pidl)); pidl = 0;
            }
            catch (Exception error) { _logger.LogWarning("Shell desktop membership notifications unavailable ({ExceptionType})", error.GetType().Name); }
            finally { if (pidl != 0) Marshal.FreeCoTaskMem(pidl); }
        }
    }
    private void OnShellChanged(nint change, uint process)
    {
        InventoryChanged?.Invoke();
        var token = SHChangeNotification_Lock(change, process, out var pidls, out var kind);
        string? before = null, after = null;
        try
        {
            if (token == 0) { Changed?.Invoke(); return; }
            if (pidls != 0 && (kind & (0x1 | 0x2 | 0x4 | 0x8 | 0x10 | 0x20000)) != 0)
            {
                var oldPidl = Marshal.ReadIntPtr(pidls); var newPidl = Marshal.ReadIntPtr(pidls, IntPtr.Size);
                if (oldPidl != 0) before = ShellFolderView.Name(oldPidl, 0x80028000);
                if ((kind & (0x1 | 0x20000)) != 0 && newPidl != 0) after = ShellFolderView.Name(newPidl, 0x80028000);
            }
        }
        catch (Exception error) { _logger.LogWarning("Shell desktop membership notification unavailable ({ExceptionType})", error.GetType().Name); }
        finally { if (token != 0) SHChangeNotification_Unlock(token); }
        try
        {
            if (before is not null && (kind & (0x2 | 0x8)) != 0 && _externalThread != 0)
            {
                if (_created.Count >= 256) ResetExternal();
                else _created.Add(before);
            }
            if (before is not null && after is not null) Renamed?.Invoke(before, after);
            if (before is not null && (kind & (0x4 | 0x10)) != 0) Removed?.Invoke(before);
            Changed?.Invoke();
        }
        catch (Exception error) { _logger.LogWarning("Shell desktop membership subscriber interrupted ({ExceptionType})", error.GetType().Name); }
    }
    public void Dispose()
    {
        CancelPress();
        ResetExternal();
        foreach (var notification in _shellNotifications)
        {
            SHChangeNotifyDeregister(notification.Registration);
            Marshal.FreeCoTaskMem(notification.Pidl);
        }
        _shellNotifications.Clear();
        if (_receiver != 0)
        {
            NativeMethods.RegisterRawInputDevices([new() { Page = 1, Usage = 2, Flags = 1 }], 1, (uint)Marshal.SizeOf<NativeMethods.RawInputDevice>());
            Receivers.Remove(_receiver); NativeMethods.DestroyWindow(_receiver); _receiver = 0;
        }
        foreach (var hook in _hooks) NativeMethods.UnhookWinEvent(hook);
        _hooks.Clear(); _handles = null; _desktopPress = false;
        GC.KeepAlive(_callback);
    }
    [StructLayout(LayoutKind.Sequential)] private struct ShellChangeEntry { public nint Pidl; public int Recursive; }
    [DllImport("shell32.dll")] private static extern int SHGetKnownFolderIDList(ref Guid folder, uint flags, nint token, out nint pidl);
    [DllImport("shell32.dll")] private static extern uint SHChangeNotifyRegister(nint window, int sources, int events, uint message, int count, ref ShellChangeEntry entry);
    [DllImport("shell32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SHChangeNotifyDeregister(uint registration);
    [DllImport("shell32.dll")] private static extern nint SHChangeNotification_Lock(nint change, uint process, out nint pidls, out int kind);
    [DllImport("shell32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SHChangeNotification_Unlock(nint token);
}
