using System.ComponentModel;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;

namespace DesktopOrganizer.Infrastructure.Interop;

public readonly record struct ShellHookTelemetry(
    bool Attached, uint CustomDrawPrePaint, uint CustomDrawItemPre, uint CustomDrawSkipped,
    uint CustomDrawClipped, uint WheelEvents, uint DblClickEvents, uint HitTestsFiltered)
{
    public uint QuickHideAttempts { get; init; }
}

[StructLayout(LayoutKind.Sequential, Pack = 8)]
public struct FenceClipDescriptor
{
    public int Left;
    public int Top;
    public int Right;
    public int Bottom;
    public uint Flags;
    public uint Reserved;

    public const uint FlagCollapsed = 1u << 0;
    public const uint FlagScrollable = 1u << 1;
    public const uint FlagAnimating = 1u << 2;
}

/// <summary>
/// Host-side controller for DesktopOrganizer.ShellHook.dll running inside explorer.exe's desktop thread.
/// Shares a versioned memory-mapped state table for O(1) NM_CUSTOMDRAW hiding/clipping,
/// desktop double-click Quick-Hide, and Fence mouse-wheel scrolling.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed unsafe class ShellHookBridge : IDisposable
{
    public const uint ProtocolVersion = 2;
    public const uint ProtocolMagic = 0x444F5348u;
    public const int MaxFences = 64;
    public const int MaxItems = 2048;
    public const byte ItemRuleNormal = 0;
    public const byte ItemRuleHidden = 1;
    public const byte ItemRuleClipBase = 2;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string name);
    private static readonly uint RefreshMessage = RegisterWindowMessage("DesktopOrganizer.ShellHook.Refresh.v2");
    private const uint WmQuickHide = 0x8000 + 0x101;
    private const uint WmFenceWheel = 0x8000 + 0x102;
    private const uint WmDetached = 0x8000 + 0x103;
    private ulong _session = NewSession();
    private static ulong NewSession() => BitConverter.ToUInt64(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8)) | 1UL;
    internal string MappingName => $@"Local\DesktopOrganizer.ShellHook.v2.{_session:X16}";
    internal bool LocalWindowsOnly { get; init; }
    internal bool DetachConfirmed { get; private set; }
    private const string ReceiverClassPrefix = "DesktopOrganizer.ShellBridge.";

    private readonly ILogger<ShellHookBridge> _logger;
    private readonly string _dllPath;
    private readonly string _className = ReceiverClassPrefix + Guid.NewGuid().ToString("N");
    private readonly NativeMethods.WindowProc _proc;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<nint, ShellHookBridge> Receivers = new();

    private nint _receiver;
    private ushort _classAtom;
    private nint _module;
    private delegate* unmanaged[Stdcall]<nint, nint, ulong, int> _attachFn;
    private delegate* unmanaged[Stdcall]<nint, ulong, int> _detachFn;
    private delegate* unmanaged[Stdcall]<nint, ulong, int> _refreshFn;

    private MemoryMappedFile? _shm;
    private MemoryMappedViewAccessor? _view;
    private byte* _basePtr;
    private ShellHookSharedState* _state;
    private DesktopHandles? _handles;
    private bool _disposed;
    private int _ownerThread;
    private Snapshot _snapshot;
    private uint _publication;

    internal Func<int, int, bool>? IsBackground { get; set; }
    public event Action? QuickHideRequested;
    public event Action<int, int>? FenceWheelScrolled;
    public event Action? Detached;

    public bool IsAttached =>
        !_disposed &&
        _state is not null &&
        _handles is { } handles &&
        NativeMethods.ProcessOf(handles.DefView) == handles.ProcessId &&
        NativeMethods.ProcessOf(handles.IconList) == handles.ProcessId &&
        Volatile.Read(ref _state->Active) != 0 &&
        Volatile.Read(ref _state->Attached) == 1 && Volatile.Read(ref _state->AckSession) == _session;

    public bool IsAttachedTo(DesktopHandles handles) => IsAttached && _handles == handles;

    public bool HideAll
    {
        get => !_disposed && _state is not null && _snapshot.HideAll != 0;
        set
        {
            if (!IsAttached || HideAll == value) return;
            VerifyWriter();
            _snapshot.HideAll = value ? 1u : 0u;
            Publish();
            RequestRepaint();
        }
    }

    public ShellHookBridge(ILogger<ShellHookBridge> logger, string? dllPath = null)
    {
        _logger = logger;
        _dllPath = Path.GetFullPath(dllPath ?? ResolvePath(AppContext.BaseDirectory));
        _proc = OnMessage;
    }

    private static string ExpectedHash()
    {
        using var resource = typeof(ShellHookBridge).Assembly.GetManifestResourceStream("DesktopOrganizer.ShellHook.sha256")
            ?? throw new InvalidDataException("Missing native digest.");
        using var reader = new StreamReader(resource);
        return reader.ReadToEnd().Trim();
    }

    internal static string ResolvePath(string directory)
    {
        var installed = Path.Combine(directory, $"DesktopOrganizer.ShellHook.{ExpectedHash()}.dll");
        return File.Exists(installed) ? installed : Path.Combine(directory, "DesktopOrganizer.ShellHook.dll");
    }

    internal static FileStream OpenVerified(string path)
    {
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            var expected = ExpectedHash();
            if (RuntimeInformation.ProcessArchitecture != Architecture.X64 ||
                !string.Equals(expected, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream)), StringComparison.Ordinal))
                throw new InvalidDataException("ShellHook does not match this build.");
            return stream;
        }
        catch { stream.Dispose(); throw; }
    }

    public bool TryAttach(DesktopHandles handles)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_receiver == 0) _ownerThread = Environment.CurrentManagedThreadId;
        if (_ownerThread != Environment.CurrentManagedThreadId || !Environment.Is64BitProcess) return false;
        if (LocalWindowsOnly && (handles.ProcessId != Environment.ProcessId ||
            NativeMethods.ProcessOf(handles.DefView) != Environment.ProcessId ||
            NativeMethods.ProcessOf(handles.IconList) != Environment.ProcessId)) return false;
        if (IsAttachedTo(handles)) return true;
        Detach();

        if (!File.Exists(_dllPath))
        {
            _logger.LogInformation("Native ShellHook missing. Using fallback");
            return false;
        }

        try
        {
            using var verified = OpenVerified(_dllPath);
            DetachConfirmed = false;
            if (_shm is not null)
            {
                ReleaseMapping();
                _session = NewSession();
            }
            EnsureReceiverWindow();
            EnsureSharedMemory();

            _state->Version = ProtocolVersion;
            _state->Magic = ProtocolMagic;
            _state->HostWindow = (ulong)_receiver;
            _state->HostPid = (uint)Environment.ProcessId;
            _state->StateSize = (uint)sizeof(ShellHookSharedState);
            _state->Session = _session;
            _state->Reading = uint.MaxValue;
            _snapshot = default;
            _publication = 0;
            Interlocked.Exchange(ref _state->Active, 1);

            if (_module == 0)
            {
                var module = NativeLibrary.Load(_dllPath, typeof(ShellHookBridge).Assembly, DllImportSearchPath.System32);
                try
                {
                    var attach = NativeLibrary.GetExport(module, "DO_AttachV2");
                    var detach = NativeLibrary.GetExport(module, "DO_DetachV2");
                    var refresh = NativeLibrary.GetExport(module, "DO_RefreshV2");
                    _attachFn = (delegate* unmanaged[Stdcall]<nint, nint, ulong, int>)attach;
                    _detachFn = (delegate* unmanaged[Stdcall]<nint, ulong, int>)detach;
                    _refreshFn = (delegate* unmanaged[Stdcall]<nint, ulong, int>)refresh;
                    _module = module;
                }
                catch { NativeLibrary.Free(module); throw; }
            }

            _handles = handles;
            if (_attachFn(handles.DefView, handles.IconList, _session) == 0)
            {
                _logger.LogWarning("DesktopOrganizer.ShellHook DO_Attach returned false; falling back to out-of-process mode");
                Detach();
                return false;
            }

            var attached = IsAttached;
            if (attached)
            {
                _logger.LogInformation("Native Explorer ShellHook attached to DefView=0x{DefView:X}; ListView=0x{List:X}", handles.DefView, handles.IconList);
            }
            else
            {
                Detach();
                _logger.LogWarning("Native Explorer ShellHook did not confirm attachment; native error {Error}", _state->Error);
            }
            return attached;
        }
        catch (Exception error)
        {
            _logger.LogWarning(error, "Native Explorer ShellHook unavailable; continuing in out-of-process mode");
            Detach();
            return false;
        }
    }

    public void UpdateState(ReadOnlySpan<FenceClipDescriptor> fences, ReadOnlySpan<byte> itemRules, bool repaint = false) =>
        UpdateState(fences, itemRules, repaint, false);

    internal void UpdateState(ReadOnlySpan<FenceClipDescriptor> fences, ReadOnlySpan<byte> itemRules, bool repaint, bool routingChanged)
    {
        if (!IsAttached) return;
        VerifyWriter();
        if (fences.Length > MaxFences || itemRules.Length > MaxItems)
            throw new ArgumentOutOfRangeException(nameof(fences));
        foreach (var fence in fences)
            if (fence.Reserved != 0 || (fence.Flags & ~7u) != 0 ||
                fence.Left > fence.Right || fence.Top > fence.Bottom ||
                fence.Left < -16777216 || fence.Top < -16777216 || fence.Right > 16777216 || fence.Bottom > 16777216)
                throw new ArgumentException("Invalid clip descriptor.", nameof(fences));
        foreach (var rule in itemRules)
            if (rule >= ItemRuleClipBase + fences.Length)
                throw new ArgumentException("Unknown clip index.", nameof(itemRules));

        if (routingChanged || _publication == 0 || _snapshot.FenceCount != fences.Length || _snapshot.ItemRuleCount != itemRules.Length ||
            !MemoryMarshal.AsBytes(fences).SequenceEqual(MemoryMarshal.AsBytes(_snapshot.Fences[..fences.Length])) ||
            !itemRules.SequenceEqual(_snapshot.ItemRules[..itemRules.Length]))
        {
            _snapshot.FenceCount = (uint)fences.Length;
            _snapshot.ItemRuleCount = (uint)itemRules.Length;
            fences.CopyTo(_snapshot.Fences);
            itemRules.CopyTo(_snapshot.ItemRules);
            Publish();
            // The desktop thread ignores superseded requests. Selection-only sync never invalidates a frame.
            if (!repaint && _handles is { } handles && RefreshMessage != 0 &&
                !NativeMethods.PostMessage(handles.DefView, RefreshMessage, unchecked((nint)_session), (nint)_publication))
                _logger.LogDebug("Selection sync deferred to next ListView input");
        }
        if (repaint) RequestRepaint();
    }

    // Only the owning HWND thread writes. A reader pins at most one slot. Never overwrite
    // either that slot or the current publication. Interlocked pairs with Win32 interlocked ops.
    private void VerifyWriter()
    {
        if (Environment.CurrentManagedThreadId != _ownerThread) throw new InvalidOperationException("Wrong ShellHook thread.");
    }

    private void Publish() => Publish(ref *_state, ref _publication, in _snapshot);

    internal static void Publish(ref ShellHookSharedState state, ref uint publication, in Snapshot snapshot)
    {
        var reading = Interlocked.CompareExchange(ref state.Reading, 0, 0);
        publication = NextPublication(publication, reading);
        state.Slots[(int)(publication & 3)] = snapshot;
        Interlocked.Exchange(ref state.Published, publication);
    }

    internal static uint NextPublication(uint previous, uint reading)
    {
        uint slot = 0;
        while (slot == (previous & 3) || slot == reading) slot++;
        return (unchecked(previous + 4) & ~3u) | slot;
    }

    public void RequestRepaint()
    {
        if (_disposed || _handles is null || _refreshFn is null || !IsAttached) return;
        _refreshFn(_handles.DefView, _session);
    }

    public ShellHookTelemetry ReadTelemetry()
    {
        if (_disposed || _state is null) return default;
        return new(
            IsAttached,
            Volatile.Read(ref _state->CustomDrawPrePaint),
            Volatile.Read(ref _state->CustomDrawItemPre),
            Volatile.Read(ref _state->CustomDrawSkipped),
            Volatile.Read(ref _state->CustomDrawClipped),
            Volatile.Read(ref _state->WheelEvents),
            Volatile.Read(ref _state->DblClickEvents),
            Volatile.Read(ref _state->HitTestsFiltered)) { QuickHideAttempts = Volatile.Read(ref _state->QuickHideAttempts) };
    }

    internal static bool ConfirmsDetach(ulong session, bool returned, uint attached, ulong ack) =>
        session != 0 && returned && attached == 0 && ack != 0 && ack == ~session;

    public void Detach()
    {
        if (_state is not null) Volatile.Write(ref _state->Active, 0);
        if (_handles is { } handles && _detachFn is not null && NativeMethods.ProcessOf(handles.DefView) == handles.ProcessId)
        {
            try
            {
                DetachConfirmed = _state is not null && Volatile.Read(ref _state->Attached) != 0 &&
                    ConfirmsDetach(_session, _detachFn(handles.DefView, _session) != 0,
                        Volatile.Read(ref _state->Attached), Volatile.Read(ref _state->AckSession));
            }
            catch (Exception error) { _logger.LogDebug(error, "ShellHook DO_Detach interrupted"); }
        }
        _handles = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Detach();
        if (_receiver != 0)
        {
            Receivers.TryRemove(_receiver, out _);
            NativeMethods.DestroyWindow(_receiver);
            _receiver = 0;
        }
        if (_classAtom != 0)
        {
            NativeMethods.UnregisterClass(_className, NativeMethods.GetModuleHandle(null));
            _classAtom = 0;
        }
        ReleaseMapping();
        if (_module != 0)
        {
            NativeLibrary.Free(_module);
            _module = 0;
            _attachFn = null; _detachFn = null; _refreshFn = null;
        }
        GC.KeepAlive(_proc);
    }

    private void ReleaseMapping()
    {
        if (_view is not null)
        {
            if (_basePtr is not null) { _view.SafeMemoryMappedViewHandle.ReleasePointer(); _basePtr = null; _state = null; }
            _view.Dispose();
            _view = null;
        }
        _shm?.Dispose();
        _shm = null;
    }

    private void EnsureReceiverWindow()
    {
        if (_receiver != 0) return;
        var wc = new NativeMethods.WindowClass
        {
            Size = (uint)Marshal.SizeOf<NativeMethods.WindowClass>(),
            Procedure = _proc,
            Instance = NativeMethods.GetModuleHandle(null),
            ClassName = _className
        };
        if (_classAtom == 0) _classAtom = NativeMethods.RegisterClassEx(ref wc);
        if (_classAtom == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        _receiver = NativeMethods.CreateWindowEx(0, _className, "", 0, 0, 0, 0, 0, -3, 0, wc.Instance, 0); // HWND_MESSAGE
        if (_receiver == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        Receivers[_receiver] = this;
    }

    private void EnsureSharedMemory()
    {
        if (_state is not null) return;
        var size = sizeof(ShellHookSharedState);
        _shm = MemoryMappedFile.CreateNew(MappingName, size, MemoryMappedFileAccess.ReadWrite);
        _view = _shm.CreateViewAccessor(0, size, MemoryMappedFileAccess.ReadWrite);
        _view.SafeMemoryMappedViewHandle.AcquirePointer(ref _basePtr);
        _state = (ShellHookSharedState*)_basePtr;
        new Span<byte>(_basePtr, size).Clear();
    }

    private static nint OnMessage(nint window, uint message, nint wParam, nint lParam)
    {
        if (Receivers.TryGetValue(window, out var bridge))
        {
            try
            {
                if (message is not (WmDetached or WmQuickHide or WmFenceWheel))
                    return NativeMethods.DefWindowProc(window, message, wParam, lParam);
                if (bridge._disposed || unchecked((ulong)lParam) != bridge._session) return 0;
                if (message != WmDetached && (!bridge.IsAttached || (uint)((ulong)wParam >> 32) != bridge._publication)) return 0;
                if (message == WmQuickHide)
                {
                    if (bridge.IsBackground?.Invoke(unchecked((short)wParam), unchecked((short)(wParam >> 16))) != false &&
                        bridge.IsAttached && (uint)((ulong)wParam >> 32) == bridge._publication)
                        bridge.QuickHideRequested?.Invoke();
                    return 0;
                }
                if (message == WmFenceWheel)
                {
                    var raw = unchecked((uint)(long)wParam);
                    var fenceIndex = (int)(raw & 0xFFFF);
                    var delta = unchecked((short)(raw >> 16));
                    if (fenceIndex < bridge._snapshot.FenceCount && delta != 0) bridge.FenceWheelScrolled?.Invoke(fenceIndex, delta);
                    return 0;
                }
                if (message == WmDetached && unchecked((ulong)lParam) == bridge._session) { bridge.Detached?.Invoke(); return 0; }
            }
            catch (Exception error) { bridge._logger.LogWarning(error, "ShellHook message handler interrupted"); }
        }
        return NativeMethods.DefWindowProc(window, message, wParam, lParam);
    }

    internal static int SharedStateByteSize => sizeof(ShellHookSharedState);

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    internal struct ShellHookSharedState
    {
        public uint Version;
        public uint Magic;
        public ulong HostWindow;
        public uint HostPid;
        public uint StateSize;
        public ulong Session;
        public uint Active, Published, Reading, Attached;
        public ulong AckSession;
        public uint CustomDrawPrePaint;
        public uint CustomDrawItemPre;
        public uint CustomDrawSkipped;
        public uint CustomDrawClipped;
        public uint WheelEvents;
        public uint DblClickEvents;
        public uint HitTestsFiltered;
        public uint Error;
        public SnapshotArray Slots;
        public uint QuickHideAttempts;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    internal struct Snapshot
    {
        public uint HideAll, FenceCount, ItemRuleCount;
        public FenceClipArray Fences;
        public RuleArray ItemRules;
    }

    [System.Runtime.CompilerServices.InlineArray(3)]
    internal struct SnapshotArray { private Snapshot _element0; }

    [System.Runtime.CompilerServices.InlineArray(MaxItems)]
    internal struct RuleArray { private byte _element0; }

    [System.Runtime.CompilerServices.InlineArray(MaxFences)]
    internal struct FenceClipArray
    {
        private FenceClipDescriptor _element0;
    }
}
