using DesktopOrganizer.Core.Models;

namespace DesktopOrganizer.Core.Desktop;

/// <summary>
/// Magnetic edges for a Fence being moved by its header: monitor work-area edges and the edges of other Fences
/// (side by side, aligned, or stacked). Pure geometry; X and Y snap independently to the nearest candidate.
/// </summary>
public static class FenceSnapping
{
    public const double Threshold = 12;

    public static Fence Snap(Fence moving, double visibleHeight, IReadOnlyList<DesktopBounds> others,
        IReadOnlyList<DesktopArea> monitors, double scale)
    {
        var threshold = Threshold * scale;
        double left = moving.X, top = moving.Y, right = moving.X + moving.Width, bottom = moving.Y + visibleHeight;
        double bestX = moving.X, distX = threshold;
        double bestY = moving.Y, distY = threshold;
        for (var i = 0; i < monitors.Count; i++)
        {
            var m = monitors[i];
            Consider(m.X, moving.X, ref bestX, ref distX);
            Consider(m.X + m.Width - moving.Width, moving.X, ref bestX, ref distX);
            Consider(m.Y, moving.Y, ref bestY, ref distY);
            Consider(m.Y + m.Height - visibleHeight, moving.Y, ref bestY, ref distY);
        }
        for (var i = 0; i < others.Count; i++)
        {
            var o = others[i];
            // Only Fences that overlap on the other axis (or nearly) are neighbours worth snapping to.
            if (top < o.Y + o.Height + threshold && bottom > o.Y - threshold)
            {
                Consider(o.X + o.Width, moving.X, ref bestX, ref distX);                // to the right of it
                Consider(o.X - moving.Width, moving.X, ref bestX, ref distX);           // to the left of it
                Consider(o.X, moving.X, ref bestX, ref distX);                          // left edges aligned
                Consider(o.X + o.Width - moving.Width, moving.X, ref bestX, ref distX); // right edges aligned
            }
            if (left < o.X + o.Width + threshold && right > o.X - threshold)
            {
                Consider(o.Y + o.Height, moving.Y, ref bestY, ref distY);               // below it
                Consider(o.Y - visibleHeight, moving.Y, ref bestY, ref distY);          // above it
                Consider(o.Y, moving.Y, ref bestY, ref distY);                          // tops aligned
            }
        }
        return bestX == moving.X && bestY == moving.Y ? moving : moving.WithBounds(bestX, bestY, moving.Width, moving.Height);
    }

    private static void Consider(double candidate, double value, ref double best, ref double distance)
    {
        var d = Math.Abs(candidate - value);
        if (d <= distance) { distance = d; best = candidate; }
    }
}
