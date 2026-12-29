using DesktopOrganizer.Core.Desktop;
using DesktopOrganizer.Core.Models;

namespace DesktopOrganizer.App.Desktop;

/// <summary>One absolute virtual-screen-pixel projection. No incremental DIP/pixel conversions.</summary>
public sealed class FenceHeightAnimationGeometry(Fence target, DesktopArea area)
{
    public FenceSurfaceLayout? At(double height)
    {
        if (!double.IsFinite(height) || height <= 0) throw new ArgumentException("Invalid presentation height.", nameof(height));
        return FenceSurfaceLayout.ClipHeight(target, area, height);
    }
}
