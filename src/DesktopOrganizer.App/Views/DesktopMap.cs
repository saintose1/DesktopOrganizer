using System.Windows;
using System.Windows.Media;
using DesktopOrganizer.App.ViewModels;

namespace DesktopOrganizer.App.Views;

public sealed class DesktopMap : FrameworkElement
{
    public static readonly DependencyProperty LayoutProperty = DependencyProperty.Register(nameof(Layout), typeof(DesktopMapData),
        typeof(DesktopMap), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public DesktopMapData? Layout { get => (DesktopMapData?)GetValue(LayoutProperty); set => SetValue(LayoutProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        if (Layout is not { } map || ActualWidth <= 0 || ActualHeight <= 0) return;
        var monitors = map.Monitors.Select(m => new Rect(m.X, m.Y, m.Width, m.Height)).ToArray();
        var groups = map.Groups.Select(f => new Rect(f.X, f.Y, f.Width, f.IsCollapsed ? Core.Desktop.FenceInteractionGeometry.HeaderHeight : f.Height)).ToArray();
        var bounds = Rect.Empty;
        foreach (var rect in monitors.Length > 0 ? monitors : groups) bounds.Union(rect);
        if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0) return;
        var scale = Math.Min(ActualWidth / bounds.Width, ActualHeight / bounds.Height);
        Rect Project(Rect r) => new((r.X - bounds.X) * scale + (ActualWidth - bounds.Width * scale) / 2,
            (r.Y - bounds.Y) * scale + (ActualHeight - bounds.Height * scale) / 2, r.Width * scale, r.Height * scale);
        foreach (var rect in monitors)
            dc.DrawRoundedRectangle((Brush)FindResource("Base"), new Pen((Brush)FindResource("LineStrong"), 1), Project(rect), 4, 4);
        var pen = new Pen((Brush)FindResource("Secondary"), 1);
        var fill = (Brush)FindResource("NavActive");
        foreach (var rect in groups) dc.DrawRoundedRectangle(fill, pen, Project(rect), 3, 3);
    }
}
