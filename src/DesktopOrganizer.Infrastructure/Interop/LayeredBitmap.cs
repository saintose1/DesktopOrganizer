using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Diagnostics;

namespace DesktopOrganizer.Infrastructure.Interop;

// Owned by a single desktop host on its presentation thread. Charge the replacement before releasing the old DIB.
internal sealed class DibBudget(long limit = 384L << 20)
{
    internal long Bytes { get; private set; }
    internal bool UnderPressure => Bytes > limit * 3 / 4;
    internal bool Reserve(long bytes)
    {
        if (bytes <= 0 || bytes > limit - Bytes) return false;
        Bytes += bytes;
        return true;
    }
    internal void Release(long bytes) => Bytes -= bytes;
}

/// <summary>Reusable, process-local top-down premultiplied DIB. Never shared with Explorer.</summary>
internal sealed unsafe class LayeredBitmap(DibBudget budget) : IDisposable
{
    public nint Dc { get; private set; } = NativeMethods.CreateCompatibleDC(0);
    private nint _bitmap, _previous, _bits;
    private int _width, _height;
    private long Capacity => (long)_width * _height * 4;
    public long Presents { get; private set; }
    public double PresentMilliseconds { get; private set; }
    public long Allocations { get; private set; }
    public bool Ensure(int width, int height, uint fill)
    {
        if (Dc == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        if (width <= 0 || height <= 0 || (long)width * height > 16_777_216)
            throw new InvalidOperationException("Native bitmap safety limit exceeded.");
        if (width <= _width && height <= _height) return false;
        // Allocate exact size on first use and grow only the axis that exceeded capacity (never double an unchanged axis).
        var capacityWidth = width > _width ? (_width == 0 ? width : Math.Max(width, _width + (_width >> 1))) : _width;
        var capacityHeight = height > _height ? (_height == 0 ? height : Math.Max(height, _height + (_height >> 1))) : _height;
        if ((long)capacityWidth * capacityHeight > 16_777_216) { capacityWidth = Math.Max(width, _width); capacityHeight = Math.Max(height, _height); }
        if ((long)capacityWidth * capacityHeight > 16_777_216) { capacityWidth = width; capacityHeight = height; }
        if (Replace(capacityWidth, capacityHeight, preserve: false) ||
            ((width != capacityWidth || height != capacityHeight) && Replace(width, height, preserve: false)))
        {
            if (fill != 0) new Span<uint>((void*)_bits, checked(_width * _height)).Fill(fill);
            return true;
        }
        throw new InvalidOperationException("Desktop bitmap budget exceeded.");
    }

    internal bool Trim(int width, int height)
    {
        if (width <= 0 || height <= 0 || width > _width || height > _height) return false;
        long used = (long)width * height * 4;
        return Capacity >= 2 * used && Capacity - used >= 1_048_576 && Replace(width, height, preserve: true);
    }

    private bool Replace(int width, int height, bool preserve)
    {
        var bytes = (long)width * height * 4;
        if (!budget.Reserve(bytes)) return false;
        nint bitmap = 0;
        try
        {
            var info = new NativeMethods.BitmapInfo { Size = 40, Width = width, Height = -height, Planes = 1, BitCount = 32 };
            bitmap = NativeMethods.CreateDIBSection(Dc, ref info, 0, out var bits, 0, 0);
            if (bitmap == 0 || bits == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            if (preserve)
                for (int y = 0; y < height; y++) Row(y, width).CopyTo(new Span<uint>((uint*)bits + y * width, width));
            var previous = NativeMethods.SelectObject(Dc, bitmap);
            if (previous == 0 || previous == -1) throw new Win32Exception(Marshal.GetLastWin32Error());
            if (_bitmap == 0) _previous = previous;
            else { NativeMethods.DeleteObject(_bitmap); budget.Release(Capacity); }
            _bitmap = bitmap; _bits = bits; _width = width; _height = height;
            Allocations++;
            return true;
        }
        catch
        {
            if (bitmap != 0) NativeMethods.DeleteObject(bitmap);
            budget.Release(bytes);
            throw;
        }
    }

    public Span<uint> Row(int y, int width)
    {
        if ((uint)y >= (uint)_height || (uint)width > (uint)_width) throw new ArgumentOutOfRangeException();
        return new((void*)(_bits + checked(y * _width * 4)), width);
    }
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
        budget.Release(Capacity);
        Dc = _bitmap = _previous = _bits = 0;
        _width = _height = 0;
    }
}
