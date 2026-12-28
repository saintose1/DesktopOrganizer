using System.Runtime.InteropServices;
using DesktopOrganizer.Core.Desktop;
using DesktopOrganizer.Core.Models;
using DesktopOrganizer.Infrastructure.Interop;
using Microsoft.Extensions.Logging.Abstractions;

namespace DesktopOrganizer.Tests;

public sealed class ShellHookTests
{
    [Fact]
    public void SharedMemoryStructMatchesNativeCppAbiSize()
    {
        Assert.Equal(10880, ShellHookBridge.SharedStateByteSize);
        Assert.Equal(3596, Marshal.SizeOf<ShellHookBridge.Snapshot>());
        Assert.Equal(1548, Marshal.OffsetOf<ShellHookBridge.Snapshot>("ItemRules").ToInt32());
        Assert.Equal(24, Marshal.OffsetOf<ShellHookBridge.ShellHookSharedState>("Session").ToInt32());
        Assert.Equal(36, Marshal.OffsetOf<ShellHookBridge.ShellHookSharedState>("Published").ToInt32());
        Assert.Equal(48, Marshal.OffsetOf<ShellHookBridge.ShellHookSharedState>("AckSession").ToInt32());
        Assert.Equal(88, Marshal.OffsetOf<ShellHookBridge.ShellHookSharedState>("Slots").ToInt32());
        Assert.Equal(24, Marshal.SizeOf<FenceClipDescriptor>());
    }

    [Fact]
    public void LayeredBitmapGrowsOnlyExceededAxisWithoutDoublingUnchangedWidth()
    {
        using var bitmap = new LayeredBitmap();
        Assert.True(bitmap.Ensure(400, 36, 0));
        Assert.Equal(1, bitmap.Allocations);

        // Grow height repeatedly at fixed width: width must stay 400 (never exponentially doubled).
        Assert.True(bitmap.Ensure(400, 200, 0));
        Assert.True(bitmap.Ensure(400, 500, 0));
        Assert.False(bitmap.Ensure(400, 500, 0));

        // Verify width stayed compact by testing row access + memory cap (400px * 800px << 16M cap).
        var row = bitmap.Row(499, 400);
        row[0] = 0xFF112233u;
        Assert.Equal(0xFF112233u, bitmap.Row(499, 400)[0]);
        Assert.Equal(3, bitmap.Allocations);
    }

    [Fact]
    public void ScrollGeometryComputesOverflowWheelStepAndThumb()
    {
        var metrics = new IconGridMetrics(100, 110, 90, 100, -10, -2);
        var icons = Enumerable.Range(0, 12).Select(i => new DesktopIconAssignment("id:" + i, "Item " + i, 0, 0)).ToArray();
        var compact = FenceIconLayout.Arrange(new Fence(Guid.NewGuid(), "Apps", 100, 100, 350, 220, icons: icons), metrics, 1, allowScroll: true);

        Assert.Equal(220, compact.Height); // allowScroll preserves compact user height
        var max = FenceScrollGeometry.MaxOffset(compact, metrics, 1);
        Assert.True(max > 100);

        var down = FenceScrollGeometry.ApplyWheel(0, -120, compact, metrics, 1);
        Assert.InRange(down, 30, max);
        var backUp = FenceScrollGeometry.ApplyWheel(down, 120, compact, metrics, 1);
        Assert.Equal(0, backUp, 3);

        var thumbTop = FenceScrollGeometry.Thumb(compact, 0, metrics, 1);
        var thumbBottom = FenceScrollGeometry.Thumb(compact, max, metrics, 1);
        Assert.NotNull(thumbTop);
        Assert.NotNull(thumbBottom);
        Assert.Equal(0, thumbTop.Value.TopFraction, 3);
        Assert.True(thumbBottom.Value.TopFraction > 0.2);
        Assert.InRange(thumbBottom.Value.TopFraction + thumbBottom.Value.HeightFraction, 0.99, 1.01);
    }

    [Fact]
    public void NativeClippingKeepsPartiallyVisibleIconsSmoothlyInterpolated()
    {
        var monitors = new[] { new DesktopArea(0, 0, 1920, 1080) };
        var assignment = new DesktopIconAssignment("shell:0", "Icon 0", 40, 68);
        var fence = new Fence(Guid.NewGuid(), "Smooth", 100, 100, 300, 260, false, [assignment]);
        var normal = IconPlacement.Normal(fence, assignment);
        var icon = new DesktopIcon(0, assignment.StableId, assignment.DisplayName, normal, normal, new(normal.X - 30, normal.Y - 2, 100, 80));
        var parked = IconPlacement.Targets([fence.ToggleCollapsed()], monitors, IconGridMetrics.Default);
        var plan = new FenceIconAnimationPlan(fence.ToggleCollapsed(), [icon], parked, monitors, false, parked, 36);

        // Viewport clips the bottom half of the icon: without native clipping it parks, with native clipping it stays smooth!
        var partialViewport = new DesktopBounds(106, 136, 288, 70);
        var outOfProc = new DesktopIconTarget[1];
        var inProc = new DesktopIconTarget[1];
        plan.Fill(0.4, false, outOfProc, partialViewport, nativeClipping: false);
        plan.Fill(0.4, false, inProc, partialViewport, nativeClipping: true);

        Assert.Equal(parked[0].Position, outOfProc[0].Position);
        Assert.NotEqual(parked[0].Position, inProc[0].Position);

        // Once viewport height reaches 0, even native clipping parks the icon.
        var emptyViewport = new DesktopBounds(106, 136, 288, 0);
        plan.Fill(0.95, false, inProc, emptyViewport, nativeClipping: true);
        Assert.Equal(parked[0].Position, inProc[0].Position);
    }

    [Fact]
    public async Task NativeShellHookDllAttachesFiltersCustomDrawHitTestWheelAndDoubleClickOnRealListView()
    {
        var dllPath = Path.Combine(AppContext.BaseDirectory, "DesktopOrganizer.ShellHook.dll");
        Assert.True(File.Exists(dllPath), $"Expected compiled native DLL at {dllPath}");

        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            nint parent = 0, list = 0;
            ushort atom = 0;
            var className = "DesktopOrganizer.TestHost." + Guid.NewGuid().ToString("N");
            Action? onDraw = null;
            NativeMethods.WindowProc proc = (hwnd, message, wp, lp) =>
            {
                if (message == 0x4E && lp != 0 && Marshal.ReadInt32(lp, 2 * IntPtr.Size) == -12)
                    onDraw?.Invoke(); // NM_CUSTOMDRAW, nested below our DefView subclass
                return NativeMethods.DefWindowProc(hwnd, message, wp, lp);
            };
            try
            {
                var icc = new InitCommonControlsExData { Size = 8, Icc = 1 }; // ICC_LISTVIEW_CLASSES
                InitCommonControlsEx(ref icc);

                var wc = new NativeMethods.WindowClass
                {
                    Size = (uint)Marshal.SizeOf<NativeMethods.WindowClass>(),
                    Procedure = proc,
                    Instance = NativeMethods.GetModuleHandle(null),
                    ClassName = className
                };
                atom = NativeMethods.RegisterClassEx(ref wc);
                Assert.NotEqual((ushort)0, atom);

                parent = NativeMethods.CreateWindowEx(0, className, "TestDefView", 0x02000000, // WS_CLIPCHILDREN, hidden even on negative-coordinate monitors
                    -2000, -2000, 400, 400, 0, 0, wc.Instance, 0);
                Assert.NotEqual(0, parent);

                list = NativeMethods.CreateWindowEx(0, "SysListView32", "FolderView", 0x50000000, // WS_CHILD | WS_VISIBLE | LVS_ICON
                    0, 0, 400, 400, parent, 0, wc.Instance, 0);
                Assert.NotEqual(0, list);

                InsertItem(list, 0, "Normal", 20, 20);
                InsertItem(list, 1, "Hidden", 120, 20);
                InsertItem(list, 2, "Clipped", 220, 20);

                using var bridge = new ShellHookBridge(NullLogger<ShellHookBridge>.Instance, dllPath) { LocalWindowsOnly = true };
                var quickHideCalls = 0;
                (int FenceIndex, int Delta)? wheelReceived = null;
                bridge.QuickHideRequested += () => quickHideCalls++;
                bridge.FenceWheelScrolled += (idx, delta) => wheelReceived = (idx, delta);

                var handles = new DesktopHandles(parent, 0, parent, list, parent, (uint)Environment.ProcessId);
                Assert.False(bridge.TryAttach(handles with { ProcessId = 0 }));
                using var control = new ShellHookBridge(NullLogger<ShellHookBridge>.Instance) { LocalWindowsOnly = true };
                Assert.NotEqual(control.MappingName, bridge.MappingName);
                using var map = System.IO.MemoryMappedFiles.MemoryMappedFile.CreateNew(control.MappingName, 4096);
                using var view = map.CreateViewAccessor();
                view.Write(0, 123456);
                Assert.True(bridge.TryAttach(handles));
                Assert.True(bridge.IsAttached);

                var fences = new[]
                {
                    new FenceClipDescriptor { Left = 200, Top = 0, Right = 320, Bottom = 120, Flags = FenceClipDescriptor.FlagScrollable }
                };
                var rules = new byte[] { ShellHookBridge.ItemRuleNormal, ShellHookBridge.ItemRuleHidden, ShellHookBridge.ItemRuleClipBase + 0 };
                bridge.UpdateState(fences, rules, repaint: false);

                // Paint into an offscreen memory DC via WM_PRINTCLIENT so SysListView32 renders every item
                // without depending on screen visibility or flashing a window on the user's desktop.
                PrintToMemoryDc(list, 400, 400);
                PumpMessages();

                var telemetry = bridge.ReadTelemetry();
                Assert.True(telemetry.Attached);
                Assert.True(telemetry.CustomDrawPrePaint > 0, "Expected NM_CUSTOMDRAW CDDS_PREPAINT to fire");
                Assert.True(telemetry.CustomDrawItemPre >= 3, $"Expected >=3 CDDS_ITEMPREPAINT calls, got {telemetry.CustomDrawItemPre}");
                Assert.True(telemetry.CustomDrawSkipped >= 1, "Expected hidden item to be skipped via CDRF_SKIPDEFAULT");
                Assert.True(telemetry.CustomDrawClipped >= 1, "Expected clipped item to be clipped via IntersectClipRect");

                // LVM_HITTEST on the hidden item must return -1.
                var hiddenPos = GetItemPos(list, 1);
                var hitHidden = HitTest(list, hiddenPos.X + 8, hiddenPos.Y + 8);
                Assert.Equal(-1, hitHidden);

                // Double-click on empty background (outside fence) must notify QuickHideRequested.
                NativeMethods.SendMessage(list, 0x203, 1, Pack(380, 380)); // WM_LBUTTONDBLCLK
                PumpMessages();
                Assert.Equal(1, quickHideCalls);

                // Mouse wheel over scrollable fence 0 must notify FenceWheelScrolled with exact index and delta.
                var pt = new NativeMethods.Point(250, 50);
                NativeMethods.ClientToScreen(list, ref pt);
                var wParam = unchecked((nint)((uint)(ushort)unchecked((short)-120) << 16));
                NativeMethods.SendMessage(list, 0x20A, wParam, Pack(pt.X, pt.Y)); // WM_MOUSEWHEEL
                PumpMessages();
                Assert.Equal((0, -120), wheelReceived);

                // Quick-Hide hides all items on next paint.
                var skippedBefore = bridge.ReadTelemetry().CustomDrawSkipped;
                bridge.HideAll = true;
                PrintToMemoryDc(list, 400, 400);
                PumpMessages();
                Assert.True(bridge.ReadTelemetry().CustomDrawSkipped >= skippedBefore + 3);

                bridge.Detach();
                Assert.True(bridge.DetachConfirmed);
                PumpMessages();
                Assert.False(bridge.IsAttached);
                Assert.True(bridge.TryAttach(handles));
                using var observed = System.IO.MemoryMappedFiles.MemoryMappedFile.OpenExisting(bridge.MappingName);
                using var status = observed.CreateViewAccessor();
                var attachedOffset = Marshal.OffsetOf<ShellHookBridge.ShellHookSharedState>("Attached").ToInt32();
                var oldSession = status.ReadUInt64(24);
                var receiver = (nint)status.ReadUInt64(8);
                var stillHeld = false;
                onDraw = () =>
                {
                    onDraw = null;
                    bridge.Detach();
                    Thread.Sleep(5200); // Longer than the old unconditional unload timeout.
                    stillHeld = status.ReadUInt32(attachedOffset) != 0;
                };
                PrintToMemoryDc(list, 400, 400);
                Assert.True(stillHeld);
                Assert.Equal(0u, status.ReadUInt32(attachedOffset));
                Assert.False(bridge.DetachConfirmed); // Nested request could not claim synchronous completion.
                Assert.True(bridge.TryAttach(handles));
                Assert.Equal(~oldSession, status.ReadUInt64(48));
                NativeMethods.SendMessage(receiver, 0x8101, 0, unchecked((nint)oldSession));
                Assert.Equal(1, quickHideCalls);
                status.Write(48, oldSession);
                Assert.True(bridge.IsAttached);
                Assert.Throws<ArgumentException>(() => bridge.UpdateState([], [2]));
                Assert.Throws<ArgumentException>(() => bridge.UpdateState([new() { Reserved = 1 }], []));
                var full = new byte[ShellHookBridge.MaxItems];
                full[^1] = 65;
                var all = new FenceClipDescriptor[ShellHookBridge.MaxFences];
                all[^1] = new() { Left = -1600, Top = -300, Right = 15, Bottom = 80 };
                bridge.UpdateState(all, full);
                using (var published = System.IO.MemoryMappedFiles.MemoryMappedFile.OpenExisting(bridge.MappingName))
                using (var current = published.CreateViewAccessor())
                {
                    var offset = 88 + (current.ReadUInt32(36) & 3) * 3596;
                    Assert.Equal(-1600, current.ReadInt32(offset + 12 + 63 * 24));
                    Assert.Equal(65, current.ReadByte(offset + 3595));
                    current.Write(48, oldSession);
                    Assert.False(bridge.IsAttached);
                    current.Write(48, current.ReadUInt64(24));
                }
                bridge.Detach();
                Assert.True(bridge.DetachConfirmed);
                Assert.True(bridge.TryAttach(handles));
                using var ownerMap = System.IO.MemoryMappedFiles.MemoryMappedFile.OpenExisting(bridge.MappingName);
                using var owner = ownerMap.CreateViewAccessor();
                owner.Write(Marshal.OffsetOf<ShellHookBridge.ShellHookSharedState>("HostPid").ToInt32(), 0u);
                NativeMethods.SendMessage(list, 0x203, 1, Pack(380, 380));
                PumpMessages();
                Assert.False(bridge.IsAttached);
                Assert.Equal(1, quickHideCalls);
                Assert.Equal(123456, view.ReadInt32(0));
                done.SetResult();
            }
            catch (Exception error) { done.SetException(error); }
            finally
            {
                if (list != 0) NativeMethods.DestroyWindow(list);
                if (parent != 0) NativeMethods.DestroyWindow(parent);
                if (atom != 0) NativeMethods.UnregisterClass(className, NativeMethods.GetModuleHandle(null));
                GC.KeepAlive(proc);
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await done.Task;
    }

    [Fact]
    public async Task NativeShellHookBridgeReattachesCleanlyAfterTargetExplorerWindowDestroyed()
    {
        var dllPath = Path.Combine(AppContext.BaseDirectory, "DesktopOrganizer.ShellHook.dll");
        Assert.True(File.Exists(dllPath), $"Expected compiled native DLL at {dllPath}");

        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            nint parent1 = 0, list1 = 0, parent2 = 0, list2 = 0;
            ushort atom = 0;
            var className = "DesktopOrganizer.RestartHost." + Guid.NewGuid().ToString("N");
            NativeMethods.WindowProc proc = NativeMethods.DefWindowProc;
            try
            {
                var icc = new InitCommonControlsExData { Size = 8, Icc = 1 };
                InitCommonControlsEx(ref icc);

                var wc = new NativeMethods.WindowClass
                {
                    Size = (uint)Marshal.SizeOf<NativeMethods.WindowClass>(),
                    Procedure = proc,
                    Instance = NativeMethods.GetModuleHandle(null),
                    ClassName = className
                };
                atom = NativeMethods.RegisterClassEx(ref wc);
                Assert.NotEqual((ushort)0, atom);

                parent1 = NativeMethods.CreateWindowEx(0, className, "TestDefView1", 0x02000000, -2000, -2000, 400, 400, 0, 0, wc.Instance, 0);
                list1 = NativeMethods.CreateWindowEx(0, "SysListView32", "FolderView", 0x50000000, 0, 0, 400, 400, parent1, 0, wc.Instance, 0);
                InsertItem(list1, 0, "Hidden", 40, 40);

                using var bridge = new ShellHookBridge(NullLogger<ShellHookBridge>.Instance, dllPath) { LocalWindowsOnly = true };
                var handles1 = new DesktopHandles(parent1, 0, parent1, list1, parent1, (uint)Environment.ProcessId);
                Assert.True(bridge.TryAttach(handles1));
                Assert.True(bridge.IsAttachedTo(handles1));

                // Simulate Explorer crash/restart: old DefView & ListView are destroyed without calling Detach first.
                NativeMethods.DestroyWindow(list1); list1 = 0;
                NativeMethods.DestroyWindow(parent1); parent1 = 0;
                PumpMessages();

                Assert.False(bridge.IsAttached);
                Assert.False(bridge.IsAttachedTo(handles1));

                // Create a brand new DefView + ListView (new Explorer session) and re-attach.
                parent2 = NativeMethods.CreateWindowEx(0, className, "TestDefView2", 0x02000000, -2000, -2000, 400, 400, 0, 0, wc.Instance, 0);
                list2 = NativeMethods.CreateWindowEx(0, "SysListView32", "FolderView", 0x50000000, 0, 0, 400, 400, parent2, 0, wc.Instance, 0);
                InsertItem(list2, 0, "HiddenAfterRestart", 40, 40);
                InsertItem(list2, 1, "ClippedAfterRestart", 220, 40);

                var handles2 = new DesktopHandles(parent2, 0, parent2, list2, parent2, (uint)Environment.ProcessId);
                Assert.True(bridge.TryAttach(handles2));
                Assert.True(bridge.IsAttachedTo(handles2));

                var fences = new[] { new FenceClipDescriptor { Left = 200, Top = 0, Right = 320, Bottom = 120 } };
                var rules = new byte[] { ShellHookBridge.ItemRuleHidden, ShellHookBridge.ItemRuleClipBase + 0 };
                bridge.UpdateState(fences, rules, repaint: false);

                var before = bridge.ReadTelemetry();
                PrintToMemoryDc(list2, 400, 400);
                PrintToMemoryDc(list2, 400, 400);
                PumpMessages();

                var after = bridge.ReadTelemetry();
                Assert.True(after.Attached);
                Assert.True(after.CustomDrawSkipped >= before.CustomDrawSkipped + 2, "Expected hidden item skipped after Explorer restart");
                Assert.True(after.CustomDrawClipped >= before.CustomDrawClipped + 2, "Expected clipped item clipped after Explorer restart");

                bridge.Detach();
                Assert.True(bridge.DetachConfirmed);
                PumpMessages();
                Assert.False(bridge.IsAttached);
                done.SetResult();
            }
            catch (Exception error) { done.SetException(error); }
            finally
            {
                if (list1 != 0) NativeMethods.DestroyWindow(list1);
                if (parent1 != 0) NativeMethods.DestroyWindow(parent1);
                if (list2 != 0) NativeMethods.DestroyWindow(list2);
                if (parent2 != 0) NativeMethods.DestroyWindow(parent2);
                if (atom != 0) NativeMethods.UnregisterClass(className, NativeMethods.GetModuleHandle(null));
                GC.KeepAlive(proc);
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await done.Task;
    }

    [Fact]
    public void PublicationSkipsCurrentAndPinnedSlotAcrossWrap()
    {
        var previous = uint.MaxValue - 9;
        for (uint i = 0; i < 1_000_000; ++i)
        {
            var pin = i % 3;
            var next = ShellHookBridge.NextPublication(previous, pin);
            if ((next & 3) >= 3 || (next & 3) == (previous & 3) || (next & 3) == pin)
                Assert.Fail($"Slot collision at {i}");
            previous = next;
        }
    }

    [Fact]
    public void MissingExportsRemainSafeOnRetry()
    {
        using var bridge = new ShellHookBridge(NullLogger<ShellHookBridge>.Instance,
            Path.Combine(Environment.SystemDirectory, "kernel32.dll")) { LocalWindowsOnly = true };
        var window = NativeMethods.CreateWindowEx(0, "STATIC", "", 0, 0, 0, 1, 1, -3, 0, 0, 0);
        Assert.NotEqual(0, window);
        try
        {
            var handles = new DesktopHandles(window, 0, window, window, window, (uint)Environment.ProcessId);
            Assert.False(bridge.TryAttach(handles));
            Assert.False(bridge.TryAttach(handles));
            Assert.False(bridge.DetachConfirmed);
        }
        finally { NativeMethods.DestroyWindow(window); }
    }

    private static void PrintToMemoryDc(nint window, int width, int height)
    {
        var screen = NativeMethods.GetDC(0);
        var dc = NativeMethods.CreateCompatibleDC(screen);
        var info = new NativeMethods.BitmapInfo { Size = 40, Width = width, Height = -height, Planes = 1, BitCount = 32 };
        var bmp = NativeMethods.CreateDIBSection(dc, ref info, 0, out _, 0, 0);
        var prev = NativeMethods.SelectObject(dc, bmp);
        try { NativeMethods.SendMessage(window, 0x0318, dc, 4 | 2); } // WM_PRINTCLIENT | PRF_CLIENT | PRF_ERASEBKGND
        finally
        {
            NativeMethods.SelectObject(dc, prev);
            NativeMethods.DeleteObject(bmp);
            NativeMethods.DeleteDC(dc);
            NativeMethods.ReleaseDC(0, screen);
        }
    }

    private static void PumpMessages()
    {
        for (var i = 0; i < 64 && PeekMessage(out var msg, 0, 0, 0, 1); i++)
        {
            TranslateMessage(ref msg);
            DispatchMessage(ref msg);
        }
    }

    private static nint Pack(int x, int y) => unchecked((int)((uint)(ushort)x | ((uint)(ushort)y << 16)));

    private static void InsertItem(nint list, int index, string text, int x, int y)
    {
        var item = new LvItem { Mask = 1, Index = index, Text = Marshal.StringToHGlobalUni(text) };
        try
        {
            var ptr = Marshal.AllocHGlobal(Marshal.SizeOf<LvItem>());
            try
            {
                Marshal.StructureToPtr(item, ptr, false);
                NativeMethods.SendMessage(list, 0x104D, 0, ptr); // LVM_INSERTITEMW
                NativeMethods.SendMessage(list, 0x100F, index, Pack(x, y)); // LVM_SETITEMPOSITION
            }
            finally { Marshal.FreeHGlobal(ptr); }
        }
        finally { Marshal.FreeHGlobal(item.Text); }
    }

    private static NativeMethods.Point GetItemPos(nint list, int index)
    {
        var ptr = Marshal.AllocHGlobal(Marshal.SizeOf<NativeMethods.Point>());
        try
        {
            NativeMethods.SendMessage(list, 0x1010, index, ptr); // LVM_GETITEMPOSITION
            return Marshal.PtrToStructure<NativeMethods.Point>(ptr);
        }
        finally { Marshal.FreeHGlobal(ptr); }
    }

    private static int HitTest(nint list, int x, int y)
    {
        var ht = new LvHitTest { Point = new(x, y) };
        var ptr = Marshal.AllocHGlobal(Marshal.SizeOf<LvHitTest>());
        try
        {
            Marshal.StructureToPtr(ht, ptr, false);
            return (int)NativeMethods.SendMessage(list, 0x1012, 0, ptr); // LVM_HITTEST
        }
        finally { Marshal.FreeHGlobal(ptr); }
    }

    [StructLayout(LayoutKind.Sequential)] private struct InitCommonControlsExData { public uint Size, Icc; }
    [StructLayout(LayoutKind.Sequential)] private struct LvItem
    {
        public uint Mask; public int Index, SubItem; public uint State, StateMask; public nint Text;
        public int TextLength, Image; public nint Parameter; public int Indent, GroupId; public uint Columns;
        public nint ColumnArray, ColumnFormats; public int Group;
    }
    [StructLayout(LayoutKind.Sequential)] private struct LvHitTest { public NativeMethods.Point Point; public uint Flags; public int Item, SubItem, Group; }
    [StructLayout(LayoutKind.Sequential)] private struct Msg { public nint Window; public uint Id; public nuint WParam; public nint LParam; public uint Time; public NativeMethods.Point Pt; public uint Private; }
    [DllImport("comctl32.dll")] private static extern bool InitCommonControlsEx(ref InitCommonControlsExData data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool PeekMessage(out Msg msg, nint window, uint min, uint max, uint remove);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref Msg msg);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint DispatchMessage(ref Msg msg);
}
