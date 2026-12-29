using System.Windows;
using System.Windows.Shapes;

namespace DesktopOrganizer.App.Views;

public static class IconResource
{
    public static readonly DependencyProperty KeyProperty = DependencyProperty.RegisterAttached(
        "Key", typeof(string), typeof(IconResource), new PropertyMetadata(null, (obj, args) =>
        {
            if (obj is not Path path) return;
            if (args.NewValue is string key) path.SetResourceReference(Path.DataProperty, key);
            else path.ClearValue(Path.DataProperty);
        }));
    public static string? GetKey(DependencyObject target) => (string?)target.GetValue(KeyProperty);
    public static void SetKey(DependencyObject target, string? value) => target.SetValue(KeyProperty, value);
}
