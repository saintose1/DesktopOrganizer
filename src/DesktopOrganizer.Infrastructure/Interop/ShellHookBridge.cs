using System.ComponentModel;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;

namespace DesktopOrganizer.Infrastructure.Interop;

public readonly record struct ShellHookTelemetry(
    bool Attached, uint CustomDrawPrePaint, uint CustomDrawItemPre, uint CustomDrawSkipped,
    uint CustomDrawClipped, uint WheelEvents, uint DblClickEvents, uint HitTestsFiltered);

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
/// Shares a single 4 KB memory-mapped state table for O(1) NM_CUSTOMDRAW hiding/clipping,
/// desktop double-click Quick-Hide, and Fence mouse-wheel scrolling.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed unsafe class ShellHookBridge : IDisposable
{
    public const uint ProtocolVersion = 1;
    public const uint ProtocolMagic = 0x444F5348u;
    public const int MaxFences = 64;
    public const int MaxItems = 2048;
    public const byte ItemRuleNormal = 0;
    public const byte ItemRuleHidden = 1;
    public const byte ItemRuleClipBase = 2;

    private const uint WmQuickHide = 0x8000 + 0x101;
    private const uint WmFenceWheel = 0x8000 + 0x102;
    private const uint WmDetached = 0x8000 + 0x103;
    private ulong _session = NewSession();
    private static ulong NewSession() => BitConverter.ToUInt64(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8)) | 1UL;
    internal string MappingName => $@"Local\DesktopOrganizer.ShellHook.v1.{_session:X16}";
    internal bool LocalWindowsOnly { get; init; }
    internal bool DetachConfirmed { get; private set; }
    private const string ReceiverClassPrefix = "DesktopOrganizer.ShellBridge.";

    private readonly ILogger<ShellHookBridge> _logger;
    private readonly string _dllPath;
    private readonly string _className = ReceiverClassPrefix + Guid.NewGuid().ToString("N");
    private readonly NativeMethods.WindowProc _proc;
    private static readonly Dictionary<nint, ShellHookBridge> Receivers = [];

    private nint _receiver;
    private ushort _classAtom;
    private nint _module;
    private delegate* unmanaged[Stdcall]<nint, nint, ulong, int> _attachFn;
    private delegate* unmanaged[Stdcall]<nint, ulong, int> _detachFn;
    private delegate* unmanaged[Stdcall]<nint, int> _refreshFn;

    private MemoryMappedFile? _shm;
    private MemoryMappedViewAccessor? _view;
    private byte* _basePtr;
    private ShellHookSharedState* _state;
    private DesktopHandles? _handles;
    private bool _disposed;

    public event Action? QuickHideRequested;
    public event Action<int, int>? FenceWheelScrolled;
    public event Action? Detached;

    public bool IsAttached =>
        !_disposed &&
        _state is not null &&
        _handles is { } handles &&
        NativeMethods.IsWindow(handles.DefView) &&
        NativeMethods.IsWindow(handles.IconList) &&
        Volatile.Read(ref _state->Active) != 0 &&
        Volatile.Read(ref _state->Attached) != 0;

    public bool IsAttachedTo(DesktopHandles handles) => IsAttached && _handles == handles;

    public bool HideAll
    {
        get => !_disposed && _state is not null && Volatile.Read(ref _state->HideAll) != 0;
        set
        {
            if (_disposed || _state is null) return;
            var next = value ? 1u : 0u;
            if (Volatile.Read(ref _state->HideAll) == next) return;
            BeginStateWrite();
            Volatile.Write(ref _state->HideAll, next);
            EndStateWrite();
            RequestRepaint();
        }
    }

    public ShellHookBridge(ILogger<ShellHookBridge> logger, string? dllPath = null)
    {
        _logger = logger;
        _dllPath = dllPath ?? Path.Combine(AppContext.BaseDirectory, "DesktopOrganizer.ShellHook.dll");
        _proc = OnMessage;
    }

    public bool TryAttach(DesktopHandles handles)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (LocalWindowsOnly && (handles.ProcessId != Environment.ProcessId ||
            NativeMethods.ProcessOf(handles.DefView) != Environment.ProcessId ||
            NativeMethods.ProcessOf(handles.IconList) != Environment.ProcessId)) return false;
        if (IsAttachedTo(handles)) return true;
        Detach();

        if (!File.Exists(_dllPath))
        {
            _logger.LogInformation("Native ShellHook DLL not found at {Path}; falling back to out-of-process mode", _dllPath);
            return false;
        }

        try
        {
            DetachConfirmed = false;
            if (_shm is not null)
            {
                ReleaseMapping();
                _session = NewSession();
            }
            EnsureReceiverWindow();
            EnsureSharedMemory();

            BeginStateWrite();
            _state->Version = ProtocolVersion;
            _state->Magic = ProtocolMagic;
            _state->HostWindow = (ulong)_receiver;
            _state->HostPid = (uint)Environment.ProcessId;
            _state->Active = 1;
            _state->HideAll = 0;
            _state->FenceCount = 0;
            _state->ItemRuleCount = 0;
            _state->Attached = 0;
            EndStateWrite();

            if (_module == 0)
            {
                var module = NativeLibrary.Load(_dllPath);
                try
                {
                    var attach = NativeLibrary.GetExport(module, "DO_AttachSession");
                    var detach = NativeLibrary.GetExport(module, "DO_DetachSession");
                    var refresh = NativeLibrary.GetExport(module, "DO_Refresh");
                    _attachFn = (delegate* unmanaged[Stdcall]<nint, nint, ulong, int>)attach;
                    _detachFn = (delegate* unmanaged[Stdcall]<nint, ulong, int>)detach;
                    _refreshFn = (delegate* unmanaged[Stdcall]<nint, int>)refresh;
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

            var attached = Volatile.Read(ref _state->Attached) != 0;
            if (attached)
            {
                _logger.LogInformation("Native Explorer ShellHook attached to DefView=0x{DefView:X}; ListView=0x{List:X}", handles.DefView, handles.IconList);
            }
            else
            {
                Volatile.Write(ref _state->Active, 0);
                _logger.LogWarning("Native Explorer ShellHook did not confirm attachment; falling back to out-of-process mode");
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

    public void UpdateState(ReadOnlySpan<FenceClipDescriptor> fences, ReadOnlySpan<byte> itemRules, bool repaint = false)
    {
        if (_disposed || _state is null) return;
        var fCount = Math.Min(fences.Length, MaxFences);
        var iCount = Math.Min(itemRules.Length, MaxItems);

        if (!repaint &&
            Volatile.Read(ref _state->FenceCount) == (uint)fCount &&
            Volatile.Read(ref _state->ItemRuleCount) == (uint)iCount)
        {
            var sameFences = fCount == 0 || MemoryMarshal.AsBytes(fences[..fCount])
                .SequenceEqual(new ReadOnlySpan<byte>(&_state->Fences, fCount * sizeof(FenceClipDescriptor)));
            if (sameFences && (iCount == 0 || itemRules[..iCount].SequenceEqual(new ReadOnlySpan<byte>(_state->ItemRules, iCount))))
                return;
        }

        BeginStateWrite();
        for (var i = 0; i < fCount; i++)
            _state->Fences[i] = fences[i];
        Volatile.Write(ref _state->FenceCount, (uint)fCount);

        if (iCount > 0)
            itemRules[..iCount].CopyTo(new Span<byte>(_state->ItemRules, MaxItems));
        if (iCount < MaxItems)
            new Span<byte>(_state->ItemRules + iCount, MaxItems - iCount).Clear();
        Volatile.Write(ref _state->ItemRuleCount, (uint)iCount);
        EndStateWrite();

        if (repaint) RequestRepaint();
    }

    private void BeginStateWrite()
    {
        // Seqlock protocol: odd generation marks a write in progress; even generation marks a consistent snapshot.
        var gen = Volatile.Read(ref _state->Generation);
        Volatile.Write(ref _state->Generation, (gen & 1u) != 0 ? gen + 2u : gen + 1u);
        Thread.MemoryBarrier();
    }

    private void EndStateWrite()
    {
        Thread.MemoryBarrier();
        var gen = Volatile.Read(ref _state->Generation);
        Volatile.Write(ref _state->Generation, (gen & 1u) != 0 ? gen + 1u : gen + 2u);
    }

    public void RequestRepaint()
    {
        if (_disposed || _handles is null || _refreshFn is null || !IsAttached) return;
        _refreshFn(_handles.DefView);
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
            Volatile.Read(ref _state->HitTestsFiltered));
    }

    public void Detach()
    {
        if (_state is not null) Volatile.Write(ref _state->Active, 0);
        if (_handles is { } handles && _detachFn is not null && NativeMethods.IsWindow(handles.DefView))
        {
            try
            {
                DetachConfirmed = _state is not null && Volatile.Read(ref _state->Attached) != 0 &&
                    _detachFn(handles.DefView, _session) != 0 && Volatile.Read(ref _state->Attached) == 0;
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
            Receivers.Remove(_receiver);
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
        _classAtom = NativeMethods.RegisterClassEx(ref wc);
        if (_classAtom == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        _receiver = NativeMethods.CreateWindowEx(0, _className, "", 0, 0, 0, 0, 0, -3, 0, wc.Instance, 0); // HWND_MESSAGE
        if (_receiver == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        Receivers.Add(_receiver, this);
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
                if (bridge._disposed || (message != WmDetached && !bridge.IsAttached)) return 0;
                if (message == WmQuickHide) { bridge.QuickHideRequested?.Invoke(); return 0; }
                if (message == WmFenceWheel)
                {
                    var raw = unchecked((uint)(long)wParam);
                    var fenceIndex = (int)(raw & 0xFFFF);
                    var delta = unchecked((short)(raw >> 16));
                    bridge.FenceWheelScrolled?.Invoke(fenceIndex, delta);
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
        public uint Generation;
        public uint Active;
        public uint HideAll;
        public uint FenceCount;
        public uint ItemRuleCount;

        public uint Attached;
        public uint CustomDrawPrePaint;
        public uint CustomDrawItemPre;
        public uint CustomDrawSkipped;
        public uint CustomDrawClipped;
        public uint WheelEvents;
        public uint DblClickEvents;
        public uint HitTestsFiltered;

        public FenceClipArray Fences;
        public fixed byte ItemRules[MaxItems];
    }

    [System.Runtime.CompilerServices.InlineArray(MaxFences)]
    internal struct FenceClipArray
    {
        private FenceClipDescriptor _element0;
    }
}
