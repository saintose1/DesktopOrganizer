using DesktopOrganizer.Core.Models;

namespace DesktopOrganizer.Core.Desktop;

/// <summary>A frame in physical virtual-screen pixels. Only the Shell clip is converted to ListView client pixels.</summary>
public readonly record struct FenceFrame(Fence Fence, FenceSurfaceLayout Layout, double Scale, FenceHit Hover,
    ScrollThumbMetrics? Thumb, double Height, double Offset, long ModelRevision, long ExplorerGeneration, long TopologyGeneration)
{
    public bool Contains(DesktopPoint point) => point.X >= Fence.X && point.X < Fence.X + Fence.Width &&
        point.Y >= Fence.Y && point.Y < Fence.Y + Height;

    public FenceHit Hit(DesktopPoint point) => Contains(point)
        ? FenceInteractionGeometry.HitTest(Fence, point.X - Fence.X, point.Y - Fence.Y, Scale, Height)
        : FenceHit.None;

    public DesktopBounds Content
    {
        get
        {
            var top = (int)Math.Ceiling(Fence.Y + FenceInteractionGeometry.HeaderHeight * Scale);
            var border = (int)Math.Ceiling(FenceInteractionGeometry.Border * Scale);
            return new(Layout.X + border, top, Math.Max(0, Layout.Width - 2 * border),
                Math.Max(0, Layout.Y + Layout.Height - border - top));
        }
    }

    // Shell rounds the logical bounds outwards before applying the client origin. Do not use the clipped DIB width.
    public (int Left, int Top, int Right, int Bottom) ShellClip(DesktopArea client) =>
        ShellClip(Fence, Scale, Height, client);

    public static (int Left, int Top, int Right, int Bottom) ShellClip(Fence fence, double scale, double height, DesktopArea client)
    {
        int header = (int)Math.Ceiling(FenceInteractionGeometry.HeaderHeight * scale);
        int border = (int)Math.Ceiling(FenceInteractionGeometry.Border * scale);
        int left = (int)Math.Floor(fence.X + border) - client.X;
        int top = (int)Math.Floor(fence.Y + header) - client.Y;
        int right = (int)Math.Ceiling(fence.X + fence.Width - border) - client.X;
        int bottom = (int)Math.Ceiling(fence.Y + height - border) - client.Y;
        return (left, top, Math.Max(left, right), Math.Max(top, bottom));
    }
}
