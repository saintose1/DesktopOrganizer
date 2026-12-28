using DesktopOrganizer.Core.Models;

namespace DesktopOrganizer.Core.Desktop;

/// <summary>Physical screen coordinates; parking never changes persisted Fence-relative offsets.</summary>
public static class IconPlacement
{
    public static DesktopPoint Parking(IReadOnlyList<DesktopArea> monitors, int slot, IconGridMetrics metrics)
    {
        if (monitors.Count == 0 || slot < 0) throw new ArgumentException("A monitor and nonnegative parking slot are required.");
        var left = monitors.Min(m => m.X);
        var top = monitors.Min(m => m.Y);
        return new(Math.Max(int.MinValue + 65536.0, left - 4096.0 - slot * Math.Max(128, metrics.StepX)), top - 4096.0);
    }

    public static DesktopPoint Normal(Fence fence, DesktopIconAssignment assignment, double scrollOffset = 0) =>
        new(fence.X + assignment.OffsetX, fence.Y + assignment.OffsetY - scrollOffset);

    public static IReadOnlyList<DesktopIconTarget> Targets(IReadOnlyList<Fence> fences, IReadOnlyList<DesktopArea> monitors, IconGridMetrics metrics,
        Guid? onlyFence = null, IReadOnlyDictionary<Guid, double>? scrollOffsets = null)
    {
        var result = new List<DesktopIconTarget>(); var slot = 0;
        foreach (var fence in fences)
        {
            // Reserve slots while expanded so opening one fence never moves another fence's parked icons.
            if (onlyFence is { } id && fence.Id != id) { slot += fence.Icons.Length; continue; }
            var scroll = !fence.IsCollapsed && scrollOffsets is not null && scrollOffsets.TryGetValue(fence.Id, out var offset) ? offset : 0;
            foreach (var icon in fence.Icons)
            {
                result.Add(new(icon.StableId, fence.IsCollapsed ? Parking(monitors, slot, metrics) : Normal(fence, icon, scroll)));
                slot++;
            }
            if (onlyFence.HasValue) break;
        }
        return result;
    }

    public static IReadOnlyList<DesktopIconTarget> Recovery(IReadOnlyList<Fence> fences) => fences.Where(f => f.IsCollapsed)
        .SelectMany(f => f.Icons.Select(i => new DesktopIconTarget(i.StableId, Normal(f, i)))).ToArray();

    public static IReadOnlyList<DesktopIconTarget> ChangedFenceTargets(IReadOnlyList<Fence> before, IReadOnlyList<Fence> after,
        IReadOnlyList<DesktopArea> monitors, IconGridMetrics metrics, IReadOnlyDictionary<Guid, double>? scrollOffsets = null,
        IReadOnlyDictionary<Guid, double>? scales = null)
    {
        var affected = after.Where(f => !before.Any(old => old.Id == f.Id && old.X == f.X && old.Y == f.Y &&
            old.Width == f.Width && old.Height == f.Height && old.IsCollapsed == f.IsCollapsed && old.Icons.SequenceEqual(f.Icons)))
            .SelectMany(f => f.Icons).Select(i => i.StableId).ToHashSet(FenceIconLayout.IdentityComparer);
        if (scrollOffsets is { Count: > 0 } && scales is not null)
            scrollOffsets = after.Where(f => scrollOffsets.ContainsKey(f.Id)).ToDictionary(f => f.Id,
                f => FenceScrollGeometry.Clamp(scrollOffsets[f.Id], f, metrics, scales[f.Id]));
        return Targets(after, monitors, metrics, scrollOffsets: scrollOffsets).Where(t => affected.Contains(t.StableId)).ToArray();
    }
    public static IReadOnlyList<DesktopIconTarget> ReturnPositions(IReadOnlyList<Fence> fences) => fences
        .SelectMany(f => f.Icons.Select(i => new DesktopIconTarget(i.StableId, Normal(f, i)))).ToArray();

    /// <summary>
    /// Explorer can bring offscreen items back into its grid after OLE drop. Every untouched item of a collapsed
    /// group that is visible after the drop is parked again: at its exact previous parking position when it was
    /// parked before the gesture, otherwise at its canonical parking slot (an earlier interrupted repair must not
    /// leave items stranded on the desktop).
    /// </summary>
    public static IReadOnlyList<DesktopIconTarget> DisplacedParking(IReadOnlyList<Fence> fences, IReadOnlyList<DesktopIcon> before,
        DesktopIconSnapshot after, IReadOnlyList<string> draggedIds, IReadOnlyList<DesktopArea> monitors)
    {
        if (!after.Connected || !after.CanPosition || after.Error is not null || monitors.Count == 0) return [];
        var hasCollapsedIcons = false;
        foreach (var fence in fences)
            if (fence.IsCollapsed && !fence.Icons.IsEmpty) { hasCollapsedIcons = true; break; }
        if (!hasCollapsedIcons) return [];

        var current = FenceIconLayout.Match(after.Icons);
        var dragged = draggedIds.Count == 0 ? null : draggedIds.ToHashSet(FenceIconLayout.IdentityComparer);
        Dictionary<string, DesktopIcon>? previous = null;
        Dictionary<string, DesktopPoint>? canonical = null;
        List<DesktopIconTarget>? displaced = null;
        bool Visible(DesktopIcon icon)
        {
            for (var i = 0; i < monitors.Count; i++)
            {
                var m = monitors[i];
                if (icon.Bounds.X < m.X + m.Width && icon.Bounds.X + icon.Bounds.Width > m.X &&
                    icon.Bounds.Y < m.Y + m.Height && icon.Bounds.Y + icon.Bounds.Height > m.Y)
                    return true;
            }
            return false;
        }
        foreach (var fence in fences)
        {
            if (!fence.IsCollapsed) continue;
            foreach (var i in fence.Icons)
            {
                if (dragged is not null && dragged.Contains(i.StableId)) continue;
                if (!current.TryGetValue(i.StableId, out var item) || !Visible(item)) continue;
                previous ??= FenceIconLayout.Match(before);
                canonical ??= Targets(fences, monitors, after.Metrics).ToDictionary(t => t.StableId, t => t.Position, FenceIconLayout.IdentityComparer);
                (displaced ??= []).Add(new DesktopIconTarget(i.StableId,
                    previous.TryGetValue(i.StableId, out var old) && !Visible(old) ? old.Position : canonical[i.StableId]));
            }
        }
        return displaced is null ? [] : displaced.ToArray();
    }

    private static bool Fits(DesktopBounds b, IReadOnlyList<DesktopArea> monitors) => b.Width > 0 && b.Height > 0 &&
        monitors.Any(m => b.X >= m.X && b.Y >= m.Y && b.X + b.Width <= m.X + m.Width && b.Y + b.Height <= m.Y + m.Height);

    // Keep unavailable items in pending. Only send verified identities with a complete visible destination.
    public static DesktopIconTarget[] SafeReturns(IReadOnlyList<DesktopIconTarget> pending, DesktopIconSnapshot snapshot,
        IReadOnlyList<DesktopArea> monitors, CancellationToken token = default)
    {
        if (!snapshot.Connected || !snapshot.CanPosition || snapshot.Error != null || monitors.Count == 0 || pending.Count == 0) return [];
        var icons = FenceIconLayout.Match(snapshot.Icons);
        if (icons.Count != snapshot.Icons.Count) return [];
        var occupied = snapshot.Icons.Where(i => Visible(i, monitors)).ToDictionary(i => i.StableId, i => i.Bounds, FenceIconLayout.IdentityComparer);
        var result = new List<DesktopIconTarget>();
        var grid = snapshot.Metrics.Validated();
        foreach (var target in pending)
        {
            token.ThrowIfCancellationRequested();
            if (!icons.TryGetValue(target.StableId, out var item)) continue;
            var bounds = item.Bounds;
            var dx = bounds.X - item.Position.X;
            var dy = bounds.Y - item.Position.Y;
            occupied.Remove(target.StableId);
            bool Free(DesktopBounds b) => Fits(b, monitors) && !occupied.Values.Any(o =>
                b.X < o.X + o.Width && b.X + b.Width > o.X && b.Y < o.Y + o.Height && b.Y + b.Height > o.Y);
            var proposed = bounds with { X = target.Position.X + dx, Y = target.Position.Y + dy };
            var best = proposed;
            if (!Free(best))
            {
                double distance = double.PositiveInfinity;
                foreach (var m in monitors)
                {
                    var sx = Math.Max(grid.StepX, bounds.Width);
                    var sy = Math.Max(grid.StepY, bounds.Height);
                    for (double y = m.Y; y + bounds.Height <= m.Y + m.Height; y += sy)
                    {
                        token.ThrowIfCancellationRequested();
                        for (double x = m.X; x + bounds.Width <= m.X + m.Width; x += sx)
                        {
                            var d = Math.Abs(x - proposed.X) + Math.Abs(y - proposed.Y);
                            var cell = bounds with { X = x, Y = y };
                            if (d >= distance || !Free(cell)) continue;
                            best = cell;
                            distance = d;
                        }
                    }
                }
                if (!double.IsFinite(distance)) { occupied[target.StableId] = bounds; continue; }
            }
            occupied[target.StableId] = best;
            result.Add(new(target.StableId, new(best.X - dx, best.Y - dy)));
        }
        return result.ToArray();
    }

    public static bool Visible(DesktopIcon icon, IReadOnlyList<DesktopArea> monitors) =>
        monitors.Any(m => icon.Bounds.X < m.X + m.Width && icon.Bounds.X + icon.Bounds.Width > m.X &&
            icon.Bounds.Y < m.Y + m.Height && icon.Bounds.Y + icon.Bounds.Height > m.Y);

    public static IReadOnlyList<DesktopIconTarget> Unresolved(IReadOnlyList<DesktopIconTarget> pending,
        DesktopIconSnapshot verified, IReadOnlyList<DesktopArea> monitors, IReadOnlySet<string>? stillHidden = null)
    {
        if (!verified.Connected || !verified.CanPosition || verified.Error is not null) return pending;
        var present = FenceIconLayout.Match(verified.Icons);
        return pending.Where(t => stillHidden?.Contains(t.StableId) == true ||
            !present.TryGetValue(t.StableId, out var icon) || !Fits(icon.Bounds, monitors) ||
            Math.Abs(t.Position.X - icon.Position.X) + Math.Abs(t.Position.Y - icon.Position.Y) > 2).ToArray();
    }

    public static bool AtTargets(DesktopIconSnapshot snapshot, IReadOnlyList<DesktopIconTarget> targets)
    {
        if (!snapshot.Connected || !snapshot.CanPosition || snapshot.Error is not null) return false;
        if (targets.Count == 0) return true;
        var present = FenceIconLayout.Match(snapshot.Icons);
        foreach (var target in targets)
        {
            if (!present.TryGetValue(target.StableId, out var icon) ||
                Math.Abs(icon.Position.X - target.Position.X) + Math.Abs(icon.Position.Y - target.Position.Y) > 2)
                return false;
        }
        return true;
    }
}
