using DesktopOrganizer.Core.Models;

namespace DesktopOrganizer.Core.Desktop;

public enum DesktopReadiness { Discovering, Reading, AutoArrange, Unavailable, Fallback, RecoveryFailed, Ready }

public enum DesktopFailure { Discovery, Rendering, ShowDesktop, Transition }
public enum DesktopNotice { None, Capacity, UnconfirmedDrop, PartialRestore, PositionFailed }

public sealed record DesktopConnection(bool Connected, int SurfaceCount, DesktopFailure? Failure = null, int? HResult = null)
{
    public DesktopNotice Notice { get; init; }
    public DesktopReadiness Readiness { get; init; }
}
public sealed class FenceStateChangeRequest(IReadOnlyList<Fence> fences) : EventArgs
{
    public IReadOnlyList<Fence> Fences { get; } = fences;
    public bool Accepted { get; set; }
}

public interface IDesktopIntegration
{
    IReadOnlyList<DesktopArea> WorkAreas => [];
    DesktopConnection Connection { get; }
    bool IsPresentingTransition => false;
    event EventHandler? ConnectionChanged;
    event EventHandler<FenceInteractionEventArgs>? Interaction;
    event EventHandler<FenceStateChangeRequest>? StateChangeRequested;
    Fence NormalizeFence(Fence original, Fence proposed);
    void SetInteractionEnabled(bool enabled);
    void SetFences(IReadOnlyList<Fence> fences);
    void ShowDesktop();
}

public readonly record struct DesktopArea(int X, int Y, int Width, int Height);

/// <summary>Visible pixels only. Coordinates in the model are virtual-screen pixels.</summary>
public readonly record struct FenceSurfaceLayout(int X, int Y, int Width, int Height)
{
    public static FenceSurfaceLayout? Clip(Fence fence, DesktopArea area, double scale = 1)
    {
        if (!double.IsFinite(scale) || scale <= 0) return null;
        return ClipHeight(fence, area, FenceInteractionGeometry.VisibleHeight(fence, scale));
    }

    public static FenceSurfaceLayout? ClipHeight(Fence fence, DesktopArea area, double heightPixels)
    {
        if (area.Width <= 0 || area.Height <= 0 || !double.IsFinite(heightPixels) || heightPixels <= 0) return null;
        var left = Math.Max(fence.X, area.X);
        var top = Math.Max(fence.Y, area.Y);
        var right = Math.Min(fence.X + fence.Width, (double)area.X + area.Width);
        var bottom = Math.Min(fence.Y + heightPixels, (double)area.Y + area.Height);
        if (right <= left || bottom <= top) return null;
        var x = (int)Math.Floor(left);
        var y = (int)Math.Floor(top);
        var width = checked((int)Math.Ceiling(right) - x);
        var height = checked((int)Math.Ceiling(bottom) - y);
        if ((long)width * height > 16_777_216) throw new InvalidOperationException("Native bitmap safety limit exceeded.");
        return new(x, y, width, height);
    }
}
