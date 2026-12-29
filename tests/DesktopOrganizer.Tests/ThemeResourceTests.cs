using System.Windows;
using System.Windows.Media;
using DesktopOrganizer.App.Themes;
using DesktopOrganizer.App.Views;

namespace DesktopOrganizer.Tests;

public sealed class ThemeResourceTests
{
    internal static Task OnSta(Action test)
    {
        var result = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { test(); result.SetResult(); }
            catch (Exception error) { result.SetException(error); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return result.Task.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
    }

    [Fact]
    public Task PalettesHaveReadablePrimaryHoverAndAllVectorIcons() => OnSta(() =>
    {
        var icons = (ResourceDictionary)Application.LoadComponent(new Uri("/DesktopOrganizer.App;component/Themes/NeutralIcons.xaml", UriKind.Relative));
        Assert.Equal(30, icons.Keys.Cast<string>().Count(key => key.StartsWith("IconCategory", StringComparison.Ordinal)));
        foreach (var key in icons.Keys) Assert.IsType<StreamGeometry>(icons[key]);
        foreach (var light in new[] { true, false })
        {
            var palette = ThemeManager.Palette(light, false);
            double L(string key)
            {
                var c = ((SolidColorBrush)palette[key]).Color;
                return 0.2126 * c.ScR + 0.7152 * c.ScG + 0.0722 * c.ScB + 0.05;
            }
            var ratio = L("AccentFillHover") / L("OnAccent");
            Assert.True(Math.Max(ratio, 1 / ratio) >= 4.5);
            var hc = ThemeManager.Palette(light, true);
            Assert.Equal(SystemColors.HighlightColor, ((SolidColorBrush)hc["AccentFillHover"]).Color);
            Assert.Equal(SystemColors.HighlightTextColor, ((SolidColorBrush)hc["OnAccent"]).Color);
        }
        Assert.Equal(0, Motion.TransitionSeconds(0.5, false));
        Assert.Equal(0.5, Motion.TransitionSeconds(0.5, true));
    });
}
