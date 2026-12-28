using DesktopOrganizer.Core.Models;

namespace DesktopOrganizer.Core.Desktop;

public readonly record struct ScrollThumbMetrics(double TopFraction, double HeightFraction);

/// <summary>Pure vertical scroll math for Fences when native in-process Explorer clipping is active.</summary>
public static class FenceScrollGeometry
{
    public static double MaxOffset(Fence fence, IconGridMetrics metrics, double scale)
    {
        if (fence.IsCollapsed || fence.IsSearch || fence.Icons.IsEmpty) return 0;
        var required = FenceIconLayout.RequiredHeight(fence.Width, fence.Icons.Length, metrics, scale);
        return Math.Max(0, required - fence.Height);
    }

    public static double Clamp(double offset, Fence fence, IconGridMetrics metrics, double scale)
    {
        if (!double.IsFinite(offset) || offset <= 0) return 0;
        var max = MaxOffset(fence, metrics, scale);
        return Math.Min(offset, max);
    }

    /// <summary>Applies a Win32 WM_MOUSEWHEEL delta (positive = wheel up = scroll up toward 0).</summary>
    public static double ApplyWheel(double currentOffset, int wheelDelta, Fence fence, IconGridMetrics metrics, double scale)
    {
        var max = MaxOffset(fence, metrics, scale);
        currentOffset = Clamp(currentOffset, fence, metrics, scale);
        if (max <= 0 || wheelDelta == 0) return currentOffset;
        var rowStep = Math.Max(metrics.StepY, metrics.ItemHeight);
        // Each standard notch (120) scrolls ~half a row so scrolling feels fluid and readable.
        var pixels = -(wheelDelta / 120.0) * Math.Max(40 * scale, rowStep * 0.55);
        return Math.Clamp(currentOffset + pixels, 0, max);
    }

    public static ScrollThumbMetrics? Thumb(Fence fence, double scrollOffset, IconGridMetrics metrics, double scale)
    {
        if (fence.IsCollapsed || fence.IsSearch || fence.Icons.IsEmpty) return null;
        var required = FenceIconLayout.RequiredHeight(fence.Width, fence.Icons.Length, metrics, scale);
        var max = required - fence.Height;
        if (max <= 1) return null;
        var header = FenceInteractionGeometry.HeaderHeight * scale;
        var viewport = Math.Max(1, fence.Height - header);
        var content = Math.Max(viewport, required - header);
        var heightFraction = Math.Clamp(viewport / content, 0.12, 1.0);
        var progress = Math.Clamp(scrollOffset / max, 0, 1);
        var topFraction = progress * (1.0 - heightFraction);
        return new(topFraction, heightFraction);
    }
}
