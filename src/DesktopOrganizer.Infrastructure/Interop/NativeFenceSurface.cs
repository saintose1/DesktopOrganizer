using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using DesktopOrganizer.Core.Desktop;
using DesktopOrganizer.Core.Models;

namespace DesktopOrganizer.Infrastructure.Interop;

/// <summary>Two compositor-owned images: rounded uniform body below Explorer; alpha-only rounded frame + scrollbar above Explorer.</summary>
internal sealed class NativeFenceSurface : IDisposable
{
    public nint Frame { get; }
    public nint Background { get; }
    public FenceSurfaceLayout Layout { get; private set; }
    public long Presents { get; private set; }
    private readonly LayeredBitmap _body, _frame;
    private double _scale;
    private uint _edge;
    private long _lastResize;
    internal ReadOnlySpan<uint> Pixels(bool frame, int y) => (frame ? _frame : _body).Row(y, Layout.Width);
    private byte[]? _header;
    private int _headerHeight;
    private int _radius;
    private FenceAppearance? _appearance;
    private ScrollThumbMetrics? _scrollThumb;
    private HeightResources? _heightResources;
    public double LayeredUpdateMilliseconds => _body.PresentMilliseconds + _frame.PresentMilliseconds;
    public long BitmapAllocations => _body.Allocations + _frame.Allocations;
    public long HeightRegionUpdates { get; private set; }
    public double HeightRegionMilliseconds { get; private set; }
    public NativeFenceSurface(nint frame, nint background, DibBudget? budget = null)
    {
        Frame = frame; Background = background;
        budget ??= new();
        _body = new(budget); _frame = new(budget);
    }

    internal bool Trim(bool pressure)
    {
        if (_heightResources != null || Stopwatch.GetElapsedTime(_lastResize).TotalSeconds < (pressure ? 5 : 60)) return false;
        return _body.Trim(Layout.Width, Layout.Height) | _frame.Trim(Layout.Width, Layout.Height);
    }

    public void Update(Fence fence, FenceSurfaceLayout layout, double scale, byte[]? header, FenceHit hover, DesktopArea area,
        bool prepareOnly = false, ScrollThumbMetrics? scrollThumb = null)
    {
        var old = Layout;
        int w = layout.Width, h = layout.Height;
        var resized = old.Width != w || old.Height != h;
        var headerHeight = Math.Clamp((int)Math.Ceiling(fence.Y + FenceInteractionGeometry.HeaderHeight * scale - layout.Y), 0, h);
        var border = (int)Math.Ceiling(FenceInteractionGeometry.Border * scale);
        var radius = ComputeRadius(w, h, scale);
        var edge = ComputeEdgePixel(fence.Appearance, hover);
        var reset = _appearance != fence.Appearance || _scale != scale || _radius != radius || _headerHeight != headerHeight;
        var bodyChanged = resized || reset;
        var repaint = bodyChanged || header != null || _scrollThumb != scrollThumb || _edge != edge;
        var narrow = w <= 2 * Math.Max(border, radius) + 2;
        var top = Math.Max(headerHeight, Math.Max(radius, border));
        var bottom = Math.Min(old.Height, h) - Math.Max(radius, border) - 1;
        var patch = !reset && !narrow && old.Width > 2 * Math.Max(border, radius) + 2 && bottom > top;
        if (resized) _lastResize = Stopwatch.GetTimestamp();
        if (header != null) _header = header;
        // A failed allocation/presentation must force both layers to be rebuilt on retry.
        _appearance = null;
        _headerHeight = headerHeight; _radius = radius;
        if (bodyChanged)
        {
            var body = AppearancePixels.FromHex(fence.Appearance.BodyColor, fence.Appearance.BodyOpacity);
            if (_body.Ensure(w, h, 0) || !patch) RenderBodyRows(0, h, w, h, headerHeight, radius, body);
            else
            {
                if (old.Width != w)
                {
                    RenderBodyRows(0, top, w, h, headerHeight, radius, body);
                    for (int y = top; y < bottom; y++)
                    {
                        var row = _body.Row(y, w);
                        if (w > old.Width) row.Slice(old.Width - 1, w - old.Width).Fill(body);
                        row[^1] = 0;
                    }
                }
                RenderBodyRows(bottom, h, w, h, headerHeight, radius, body);
            }
            if (!prepareOnly) { _body.Present(Background, layout.X, layout.Y, w, h); Presents++; }
        }
        if (!prepareOnly && bodyChanged) SetFrameRegion(layout, border, radius);
        if (repaint)
        {
            if (_frame.Ensure(w, h, 0) || !patch || _edge != edge)
                RenderFrameRows(0, h, w, h, headerHeight, border, radius, edge);
            else
            {
                // ThumbBounds stays in the straight right resize band, outside both rounded corners.
                if (_scrollThumb is { } previous && ThumbBounds(old.Width, old.Height, headerHeight, border, radius, scale, previous) is { } box)
                    for (int y = box.Top; y < box.Bottom; y++) WriteRightEdge(_frame.Row(y, old.Width), border, edge);
                if (header != null || old.Width != w)
                    RenderFrameRows(0, top, w, h, headerHeight, border, radius, edge);
                if (old.Width != w)
                    for (int y = top; y < bottom; y++)
                    {
                        var row = _frame.Row(y, w);
                        if (w > old.Width) row.Slice(old.Width - border, w - old.Width).Clear();
                        WriteRightEdge(row, border, edge);
                    }
                if (resized) RenderFrameRows(bottom, h, w, h, headerHeight, border, radius, edge);
            }
            if (scrollThumb is { } thumb)
                DrawScrollThumb(w, h, headerHeight, border, scale, thumb, fence.Appearance.TextColor);
            if (!prepareOnly) { _frame.Present(Frame, layout.X, layout.Y, w, h); Presents++; }
        }
        Layout = layout;
        _appearance = fence.Appearance; _scrollThumb = scrollThumb; _scale = scale; _edge = edge;
        if (!prepareOnly && !resized && (old.X != layout.X || old.Y != layout.Y))
        {
            var batch = NativeMethods.BeginDeferWindowPos(2);
            const uint flags = 0x114; // NOZORDER | NOACTIVATE | NOCOPYBITS. Layered images never enter a GDI parent backing store.
            if (batch != 0) batch = NativeMethods.DeferWindowPos(batch, Background, 0, layout.X - area.X, layout.Y - area.Y, layout.Width, layout.Height, flags);
            if (batch != 0) batch = NativeMethods.DeferWindowPos(batch, Frame, 0, layout.X - area.X, layout.Y - area.Y, layout.Width, layout.Height, flags);
            if (batch == 0 || !NativeMethods.EndDeferWindowPos(batch)) throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    private static void WriteRightEdge(Span<uint> row, int border, uint edge)
    {
        row[^border..].Fill(0x01000000);
        row[^1] = edge;
    }

    public void PrepareHeightAnimation(Fence fence, FenceSurfaceLayout maximum, double scale, byte[] header, FenceHit hover, DesktopArea area)
    {
        EndHeightAnimation();
        var old = Layout;
        _appearance = null; // Rasterize the maximum-size cache once, without changing native geometry.
        Update(fence, maximum, scale, header, hover, area, prepareOnly: true);
        Layout = old;
        var edge = ComputeEdgePixel(fence.Appearance, hover);
        _heightResources = new(maximum, (int)Math.Ceiling(FenceInteractionGeometry.Border * scale), scale, edge,
            AppearancePixels.FromHex(fence.Appearance.BodyColor, fence.Appearance.BodyOpacity));
        if (_heightResources.InnerRegion == 0) { EndHeightAnimation(); throw new Win32Exception(Marshal.GetLastWin32Error()); }
    }

    public void PresentHeight(FenceSurfaceLayout layout)
    {
        var resources = _heightResources ?? throw new InvalidOperationException("Height animation is not prepared.");
        if (layout.Width != resources.Maximum.Width || layout.X != resources.Maximum.X || layout.Y != resources.Maximum.Y ||
            layout.Height < 1 || layout.Height > resources.Maximum.Height) throw new InvalidOperationException("Animation left its cached geometry.");
        if (Layout == layout) return; // Subpixel progress must not submit duplicate integer geometry.
        var width = layout.Width; var border = resources.Border;
        var radius = ComputeRadius(width, layout.Height, resources.Scale);
        var maxRadius = ComputeRadius(width, resources.Maximum.Height, resources.Scale);
        var band = Math.Max(border, maxRadius) + 2;

        if (resources.LastHeight > 0)
        {
            var restoreStart = Math.Max(0, resources.LastHeight - band);
            var restoreEnd = Math.Min(resources.Maximum.Height, resources.LastHeight);
            RenderBodyRows(restoreStart, restoreEnd, width, resources.Maximum.Height, _headerHeight, maxRadius, resources.Body);
            RenderFrameRows(restoreStart, restoreEnd, width, resources.Maximum.Height, _headerHeight, border, maxRadius, resources.Edge);
        }

        var drawStart = Math.Max(0, layout.Height - band);
        RenderBodyRows(drawStart, layout.Height, width, layout.Height, _headerHeight, radius, resources.Body);
        RenderFrameRows(drawStart, layout.Height, width, layout.Height, _headerHeight, border, radius, resources.Edge);
        resources.LastHeight = layout.Height;

        var regionStarted = Stopwatch.GetTimestamp();
        SetFrameRegion(layout, border, radius, resources.InnerRegion);
        HeightRegionMilliseconds += Stopwatch.GetElapsedTime(regionStarted).TotalMilliseconds; HeightRegionUpdates++;
        _body.Present(Background, layout.X, layout.Y, width, layout.Height);
        _frame.Present(Frame, layout.X, layout.Y, width, layout.Height);
        Presents += 2; Layout = layout;
    }

    public void EndHeightAnimation()
    {
        if (_heightResources is null) return;
        _heightResources.Dispose(); _heightResources = null;
        _appearance = null;
        _lastResize = Stopwatch.GetTimestamp();
    }

    private void RenderBodyRows(int startY, int endY, int width, int height, int headerHeight, int radius, uint bodyPixel)
    {
        var r = (float)radius;
        for (var y = startY; y < endY; y++)
        {
            var row = _body.Row(y, width);
            row.Clear();
            if (y < headerHeight || y >= height - 1 || width <= 2) continue;
            var inBottomCornerBand = y >= height - radius;
            if (!inBottomCornerBand)
            {
                row.Slice(1, width - 2).Fill(bodyPixel);
            }
            else if (height >= radius * 2 && width > (radius + 1) * 2)
            {
                var leftEnd = radius + 1;
                var rightStart = width - leftEnd;
                for (var x = 1; x < leftEnd; x++)
                {
                    var cov = CornerFillCoverage(x, y, width, height, r, topCorners: false);
                    if (cov > 0f) row[x] = cov >= 0.999f ? bodyPixel : ScalePremul(bodyPixel, cov);
                }
                row.Slice(leftEnd, rightStart - leftEnd).Fill(bodyPixel);
                for (var x = rightStart; x < width - 1; x++)
                {
                    var cov = CornerFillCoverage(x, y, width, height, r, topCorners: false);
                    if (cov > 0f) row[x] = cov >= 0.999f ? bodyPixel : ScalePremul(bodyPixel, cov);
                }
            }
            else
            {
                for (var x = 1; x < width - 1; x++)
                {
                    var cov = CornerFillCoverage(x, y, width, height, r, topCorners: false);
                    if (cov > 0f) row[x] = cov >= 0.999f ? bodyPixel : ScalePremul(bodyPixel, cov);
                }
            }
        }
    }

    private void RenderFrameRows(int startY, int endY, int width, int height, int headerHeight, int border, int radius, uint edge)
    {
        var r = (float)radius;
        var divider = ScalePremul(edge, 0.55f);
        for (var y = startY; y < endY; y++)
        {
            var row = _frame.Row(y, width);
            row.Clear();

            // Subtle resize hit area inside rounded hull.
            if (y < border || y >= height - border) row.Fill(0x01000000);
            else
            {
                row[..Math.Min(border, width)].Fill(0x01000000);
                row[Math.Max(0, width - border)..].Fill(0x01000000);
            }

            if (y < headerHeight && _header is not null)
                MemoryMarshal.Cast<byte, uint>(_header.AsSpan(y * width * 4, width * 4)).CopyTo(row);

            // Hairline separator between header and body when expanded.
            if (y == headerHeight - 1 && height > headerHeight + 2 && width > 2)
            {
                for (var x = 1; x < width - 1; x++)
                    row[x] = BlendOver(row[x], divider);
            }

            var inCornerBand = y < radius || y >= height - radius;
            if (!inCornerBand)
            {
                row[0] = edge;
                row[width - 1] = edge;
            }
            else if (height >= radius * 2 && width > (radius + 1) * 2)
            {
                var leftEnd = radius + 1;
                var rightStart = width - leftEnd;
                for (var x = 0; x < leftEnd; x++)
                    ApplyFrameCornerPixel(row, x, y, width, height, r, edge);
                if (y == 0 || y == height - 1)
                {
                    var halfEdge = ScalePremul(edge, 0.5f);
                    for (var x = leftEnd; x < rightStart; x++)
                        row[x] = BlendOver(row[x], halfEdge);
                }
                for (var x = rightStart; x < width; x++)
                    ApplyFrameCornerPixel(row, x, y, width, height, r, edge);
            }
            else
            {
                for (var x = 0; x < width; x++)
                    ApplyFrameCornerPixel(row, x, y, width, height, r, edge);
            }
        }
    }

    private static void ApplyFrameCornerPixel(Span<uint> row, int x, int y, int width, int height, float r, uint edge)
    {
        var dist = SignedDistRoundedRect(x + 0.5f, y + 0.5f, width, height, r);
        if (dist >= 0.5f) { row[x] = 0; return; }
        var fillCov = Math.Clamp(0.5f - dist, 0f, 1f);
        if (fillCov < 0.999f) row[x] = ScalePremul(row[x], fillCov);
        // 1px anti-aliased rounded border ring around dist in [-1.0, 0.0]
        var strokeCov = Math.Clamp(0.5f - MathF.Abs(dist + 0.5f), 0f, 1f);
        if (strokeCov > 0f) row[x] = BlendOver(row[x], ScalePremul(edge, strokeCov));
    }

    internal static (int Left, int Top, int Right, int Bottom)? ThumbBounds(int width, int height, int headerHeight,
        int border, int radius, double scale, ScrollThumbMetrics thumb)
    {
        if (border < 1 || width <= border || !double.IsFinite(thumb.TopFraction) || !double.IsFinite(thumb.HeightFraction)) return null;
        var margin = Math.Max(4, (int)Math.Round(4 * scale));
        var top = Math.Max(radius, headerHeight + margin);
        var track = height - Math.Max(radius, border + margin) - top;
        if (track < 12) return null;
        var fraction = Math.Clamp(thumb.HeightFraction, 0, 1);
        var size = Math.Min(track, Math.Max((int)Math.Round(18 * scale), (int)Math.Round(track * fraction)));
        var progress = Math.Clamp(thumb.TopFraction / Math.Max(0.0001, 1 - fraction), 0, 1);
        var start = top + (int)Math.Round((track - size) * progress);
        var thickness = Math.Clamp((int)Math.Round(4 * scale), 1, border);
        var left = width - border + (border - thickness) / 2;
        return (left, start, left + thickness, start + size);
    }

    private void DrawScrollThumb(int width, int height, int headerHeight, int border, double scale, ScrollThumbMetrics thumb, string textColor)
    {
        var bounds = ThumbBounds(width, height, headerHeight, border, _radius, scale, thumb);
        if (bounds is not { } box) return;
        var (thumbLeft, thumbTop, thumbRight, thumbBottom) = box;
        var thumbWidth = thumbRight - thumbLeft;
        var pillColor = AppearancePixels.FromHex(textColor, 48);
        var capRadius = thumbWidth * 0.5f;

        for (var y = thumbTop; y < thumbBottom; y++)
        {
            var row = _frame.Row(y, width);
            for (var x = thumbLeft; x < thumbRight; x++)
            {
                var dist = SignedDistRoundedRect(x - thumbLeft + 0.5f, y - thumbTop + 0.5f, thumbRight - thumbLeft, thumbBottom - thumbTop, capRadius);
                var cov = Math.Clamp(0.5f - dist, 0f, 1f);
                if (cov > 0f) row[x] = BlendOver(row[x], ScalePremul(pillColor, cov));
            }
        }
    }

    private void SetFrameRegion(FenceSurfaceLayout layout, int border, int radius, nint cachedInner = 0)
    {
        // Per-pixel alpha affects composition/hit testing, but Explorer's CLIPSIBLINGS uses the HWND region.
        // A full rectangular frame would prevent the real ListView from painting icons in its transparent content.
        var outer = radius > 1
            ? NativeMethods.CreateRoundRectRgn(0, 0, layout.Width + 1, layout.Height + 1, radius * 2, radius * 2)
            : NativeMethods.CreateRectRgn(0, 0, layout.Width, layout.Height);
        var innerLeft = Math.Min(border, layout.Width);
        var innerRight = Math.Max(innerLeft, layout.Width - border);
        var innerTop = _headerHeight;
        var innerBottom = Math.Max(_headerHeight, layout.Height - border);
        var hasInner = innerRight > innerLeft && innerBottom > innerTop;
        var inner = !hasInner ? 0 : cachedInner == 0 ? NativeMethods.CreateRectRgn(0, 0, 0, 0) : cachedInner;
        try
        {
            if (outer == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            if (hasInner)
            {
                if (inner == 0 || !NativeMethods.SetRectRgn(inner, innerLeft, innerTop, innerRight, innerBottom) ||
                    NativeMethods.CombineRgn(outer, outer, inner, 4) == 0)
                    throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            if (NativeMethods.SetWindowRgn(Frame, outer, false) == 0)
                throw new Win32Exception(Marshal.GetLastWin32Error());
            outer = 0;
        }
        finally { if (outer != 0) NativeMethods.DeleteObject(outer); if (cachedInner == 0 && inner != 0) NativeMethods.DeleteObject(inner); }
    }

    private static int ComputeRadius(int width, int height, double scale) =>
        Math.Clamp((int)Math.Round(10 * scale), 4, Math.Max(4, Math.Min(width, height) / 2));

    private static uint ComputeEdgePixel(FenceAppearance appearance, FenceHit hover)
    {
        var edge = AppearancePixels.FromHex(appearance.BorderColor, appearance.BorderOpacity);
        if (edge == 0) edge = 0x01000000;
        if (hover is not FenceHit.None and not FenceHit.Header and not FenceHit.Collapse)
            edge = AppearancePixels.FromHex(appearance.BorderColor, Math.Min(100, appearance.BorderOpacity + 15));
        return edge;
    }

    private static float SignedDistRoundedRect(float px, float py, float w, float h, float r)
    {
        var hx = w * 0.5f - r;
        var hy = h * 0.5f - r;
        var dx = MathF.Abs(px - w * 0.5f) - hx;
        var dy = MathF.Abs(py - h * 0.5f) - hy;
        var ox = MathF.Max(dx, 0f);
        var oy = MathF.Max(dy, 0f);
        return MathF.Sqrt(ox * ox + oy * oy) + MathF.Min(MathF.Max(dx, dy), 0f) - r;
    }

    private static float CornerFillCoverage(int x, int y, int width, int height, float r, bool topCorners)
    {
        if (!topCorners && y < height - r) return 1f;
        var dist = SignedDistRoundedRect(x + 0.5f, y + 0.5f, width, height, r);
        return Math.Clamp(0.5f - dist, 0f, 1f);
    }

    private static uint ScalePremul(uint bgra, float alpha)
    {
        if (alpha <= 0f) return 0;
        var b = (uint)(byte)Math.Clamp((int)MathF.Round((bgra & 0xFF) * alpha), 0, 255);
        var g = (uint)(byte)Math.Clamp((int)MathF.Round(((bgra >> 8) & 0xFF) * alpha), 0, 255);
        var r = (uint)(byte)Math.Clamp((int)MathF.Round(((bgra >> 16) & 0xFF) * alpha), 0, 255);
        var a = (uint)(byte)Math.Clamp((int)MathF.Round(((bgra >> 24) & 0xFF) * alpha), 0, 255);
        return b | (g << 8) | (r << 16) | (a << 24);
    }

    private static uint BlendOver(uint dst, uint src)
    {
        var sa = (src >> 24) & 0xFF;
        if (sa == 0) return dst;
        if (sa == 255) return src;
        var inv = (255u - sa) / 255f;
        var b = (uint)Math.Min(255, (int)(src & 0xFF) + (int)MathF.Round((dst & 0xFF) * inv));
        var g = (uint)Math.Min(255, (int)((src >> 8) & 0xFF) + (int)MathF.Round(((dst >> 8) & 0xFF) * inv));
        var r = (uint)Math.Min(255, (int)((src >> 16) & 0xFF) + (int)MathF.Round(((dst >> 16) & 0xFF) * inv));
        var a = (uint)Math.Min(255, (int)sa + (int)MathF.Round(((dst >> 24) & 0xFF) * inv));
        return b | (g << 8) | (r << 16) | (a << 24);
    }

    public void Paint(nint window)
    {
        NativeMethods.BeginPaint(window, out var paint);
        NativeMethods.EndPaint(window, ref paint); // ULW owns the pixels. Never BitBlt a frame into Explorer's redirected parent.
    }
    public void Dispose() { EndHeightAnimation(); _body.Dispose(); _frame.Dispose(); }

    private sealed class HeightResources(FenceSurfaceLayout maximum, int border, double scale, uint edge, uint body) : IDisposable
    {
        public readonly FenceSurfaceLayout Maximum = maximum;
        public readonly int Border = border;
        public readonly double Scale = scale;
        public readonly uint Edge = edge, Body = body;
        public int LastHeight;
        public readonly nint InnerRegion = NativeMethods.CreateRectRgn(0, 0, 0, 0);
        public void Dispose() { if (InnerRegion != 0) NativeMethods.DeleteObject(InnerRegion); }
    }
}
