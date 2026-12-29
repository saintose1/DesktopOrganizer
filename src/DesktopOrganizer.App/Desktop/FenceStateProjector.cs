using DesktopOrganizer.Core.Desktop;
using DesktopOrganizer.Core.Models;
using DesktopOrganizer.Infrastructure.Interop;

namespace DesktopOrganizer.App.Desktop;

/// <summary>Projects durable group bounds without persisting hover expansion, monitor recovery or animation height.</summary>
internal sealed class FenceStateProjector(Win32DesktopHost host)
{
    private readonly Dictionary<Guid, (Fence Source, Fence Display, IconGridMetrics Metrics, double Scale, bool Clip)> _layout = [];
    private long _revision;

    internal void Invalidate()
    {
        ++_revision;
        _layout.Clear();
    }

    internal Fence Display(Fence fence, bool expanded, IconGridMetrics metrics)
    {
        if (fence.IsCollapsed && expanded) fence = fence.ToggleCollapsed();
        if (host.Handles is null) return fence;
        var scale = host.GetScale(fence);
        if (host.WorkAreas.Count > 0)
        {
            fence = FenceInteractionGeometry.Project(fence, scale, host.WorkAreas);
            scale = host.GetScale(fence);
        }
        if (fence.Icons.IsEmpty) return fence;
        var clip = host.CanClip;
        if (_layout.TryGetValue(fence.Id, out var cached) && cached.Source == fence &&
            cached.Metrics == metrics && cached.Scale == scale && cached.Clip == clip) return cached.Display;
        var arranged = FenceIconLayout.Arrange(fence, metrics, scale, clip);
        arranged = FenceInteractionGeometry.KeepHeaderAccessible(arranged, scale, host.WorkAreas);
        _layout[fence.Id] = (fence, arranged, metrics, scale, clip);
        return arranged;
    }

    internal FenceFrame Frame(Fence fence, FenceSurfaceLayout layout, double scale, double height, FenceHit hover,
        DesktopIconCoordinator? icons, bool animating)
    {
        var offset = icons?.GetScrollOffset(fence.Id) ?? 0;
        var thumb = !animating && host.CanClip && icons != null
            ? FenceScrollGeometry.Thumb(fence, offset, icons.Metrics, scale) : null;
        return new(fence, layout, scale, hover, thumb, height, offset, _revision, host.ExplorerGeneration, host.TopologyGeneration);
    }
}
