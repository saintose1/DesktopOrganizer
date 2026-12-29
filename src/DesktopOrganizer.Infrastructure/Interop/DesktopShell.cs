using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using DesktopOrganizer.Core.Desktop;

namespace DesktopOrganizer.Infrastructure.Interop;

[SupportedOSPlatform("windows")]
public static class DesktopShell
{
    public static void ApplyWindowTheme(nint window, bool dark)
    {
        if (window == 0) return;
        var mode = dark ? 1 : 0;
        var round = 2;
        _ = DwmSetWindowAttribute(window, 20, ref mode, sizeof(int));
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            _ = DwmSetWindowAttribute(window, 33, ref round, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);

    public static DesktopArea? WindowWorkArea(nint window)
    {
        var info = new NativeMethods.MonitorInfo { Size = (uint)Marshal.SizeOf<NativeMethods.MonitorInfo>() };
        if (!NativeMethods.GetMonitorInfo(MonitorFromWindow(window, 2), ref info)) return null;
        var work = info.Work;
        return new(work.Left, work.Top, work.Right - work.Left, work.Bottom - work.Top);
    }

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint window, uint flags);

    public static void PlacePopup(nint window, DesktopPoint anchor)
    {
        using var dpi = new DesktopDpiScope();
        if (!NativeMethods.GetWindowRect(window, out var rect)) return;
        var point = new NativeMethods.Point((int)Math.Clamp(anchor.X, int.MinValue, int.MaxValue),
            (int)Math.Clamp(anchor.Y, int.MinValue, int.MaxValue));
        var monitor = NativeMethods.MonitorFromPoint(point, 2);
        var info = new NativeMethods.MonitorInfo { Size = (uint)Marshal.SizeOf<NativeMethods.MonitorInfo>() };
        if (!NativeMethods.GetMonitorInfo(monitor, ref info)) return;
        var width = rect.Right - rect.Left;
        var height = rect.Bottom - rect.Top;
        var x = Math.Clamp(point.X, info.Work.Left, Math.Max(info.Work.Left, info.Work.Right - width));
        var y = Math.Clamp(point.Y, info.Work.Top, Math.Max(info.Work.Top, info.Work.Bottom - height));
        NativeMethods.SetWindowPos(window, 0, x, y, 0, 0, 0x15); // NOSIZE | NOZORDER | NOACTIVATE
    }

    /// <summary>Supported Shell automation equivalent of Show Desktop. No private messages.</summary>
    public static void ShowDesktop()
    {
        var type = Type.GetTypeFromProgID("Shell.Application")
            ?? throw new InvalidOperationException("Shell.Application is unavailable.");
        var shell = Activator.CreateInstance(type)
            ?? throw new InvalidOperationException("Could not create Shell.Application.");
        try { type.InvokeMember("MinimizeAll", System.Reflection.BindingFlags.InvokeMethod, null, shell, null); }
        finally { Marshal.FinalReleaseComObject(shell); }
    }

    /// <summary>Advises Windows to trim idle pages from the tray process working set after UI release.</summary>
    public static void TrimWorkingSet() => SetProcessWorkingSetSize(GetCurrentProcess(), -1, -1);

    [DllImport("kernel32.dll")] private static extern nint GetCurrentProcess();
    [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetProcessWorkingSetSize(nint process, nint min, nint max);
}
