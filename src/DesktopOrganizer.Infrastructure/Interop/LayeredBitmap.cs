using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Diagnostics;

namespace DesktopOrganizer.Infrastructure.Interop;

/// <summary>Reusable, process-local top-down premultiplied DIB. Never shared with Explorer.</summary>
internal sealed unsafe class LayeredBitmap : IDisposable
{
    public nint Dc { get; } = NativeMethods.CreateCompatibleDC(0);
    private nint _bitmap, _previous, _bits;
    private int _width, _height;
    public long Presents { get; private set; }
    public double PresentMilliseconds { get; private set; }
    public long Allocations { get; private set; }
    public bool Ensure(int width, int height, uint fill)
    {
        if (Dc == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        if (width <= _width && height <= _height) return false;
        // Allocate exact size on first use and grow only the axis that exceeded capacity (never double an unchanged axis).
        var capacityWidth = width > _width ? (_width == 0 ? width : Math.Max(width, _width + (_width >> 1))) : _width;
        var capacityHeight = height > _height ? (_height == 0 ? height : Math.Max(height, _height + (_height >> 1))) : _height;
        if ((long)capacityWidth * capacityHeight > 16_777_216) { capacityWidth = Math.Max(width, _width); capacityHeight = Math.Max(height, _height); }
        if ((long)capacityWidth * capacityHeight > 16_777_216) { capacityWidth = width; capacityHeight = height; }
        if (capacityWidth < 1 || capacityHeight < 1 || (long)capacityWidth * capacityHeight > 16_777_216) throw new InvalidOperationException("Native bitmap safety limit exceeded.");
        var info = new NativeMethods.BitmapInfo { Size = 40, Width = capacityWidth, Height = -capacityHeight, Planes = 1, BitCount = 32 };
        var bitmap = NativeMethods.CreateDIBSection(Dc, ref info, 0, out var bits, 0, 0);
        Allocations++;
        if (bitmap == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        var previous = NativeMethods.SelectObject(Dc, bitmap);
        if (previous == 0 || previous == -1) { NativeMethods.DeleteObject(bitmap); throw new Win32Exception(Marshal.GetLastWin32Error()); }
        if (_bitmap == 0) _previous = previous; else NativeMethods.DeleteObject(_bitmap);
        _bitmap = bitmap; _bits = bits; _width = capacityWidth; _height = capacityHeight;
        // CreateDIBSection pages are kernel zero-initialized; avoid faulting unused capacity pages into RAM when fill == 0.
        if (fill != 0) new Span<uint>((void*)_bits, checked(_width * _height)).Fill(fill);
        return true;
    }
    public Span<uint> Row(int y, int width) => new((void*)(_bits + checked(y * _width * 4)), width);
    public void Present(nint window, int x, int y, int width, int height)
    {
        var destination = new NativeMethods.Point(x, y); var size = new NativeMethods.Size(width, height);
        var source = new NativeMethods.Point(); var blend = new NativeMethods.Blend { Alpha = 255, AlphaFormat = 1 };
        var started = Stopwatch.GetTimestamp();
        var success = NativeMethods.UpdateLayeredWindow(window, 0, ref destination, ref size, Dc, ref source, 0, ref blend, 2);
        PresentMilliseconds += Stopwatch.GetElapsedTime(started).TotalMilliseconds; Presents++;
        if (!success)
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }
    public void Dispose()
    {
        if (_previous != 0) NativeMethods.SelectObject(Dc, _previous);
        if (_bitmap != 0) NativeMethods.DeleteObject(_bitmap);
        if (Dc != 0) NativeMethods.DeleteDC(Dc);
    }
}
