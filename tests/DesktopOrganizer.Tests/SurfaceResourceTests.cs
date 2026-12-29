using DesktopOrganizer.Core.Desktop;
using DesktopOrganizer.Core.Models;
using DesktopOrganizer.Infrastructure.Interop;

namespace DesktopOrganizer.Tests;

public sealed class SurfaceResourceTests
{
    [Fact]
    public void ChargesReplacementPeakAndReturnsCapacityExactlyOnce()
    {
        var budget = new DibBudget(100_000);
        using var a = new LayeredBitmap(budget);
        using var b = new LayeredBitmap(budget);
        a.Ensure(100, 100, 5);
        b.Ensure(100, 100, 0);
        Assert.Throws<InvalidOperationException>(() => a.Ensure(101, 100, 0));
        Assert.Equal(5u, a.Row(99, 100)[99]);
        Assert.Equal(80_000, budget.Bytes);
        b.Dispose();
        a.Ensure(101, 100, 0);
        Assert.Equal(60_000, budget.Bytes);
        a.Dispose();
        a.Dispose();
        Assert.Equal(0, budget.Bytes);
    }

    [Fact]
    public void ShrinkKeepsLiveRowsAndPlateausAcrossRepeatedLifetimes()
    {
        var budget = new DibBudget();
        using (var large = new LayeredBitmap(budget))
        {
            large.Ensure(1024, 1024, 0);
            large.Row(99, 100)[99] = 123;
            Assert.False(large.Trim(1000, 1000));
            Assert.True(large.Trim(100, 100));
            Assert.Equal(123u, large.Row(99, 100)[99]);
            Assert.Equal(40_000, budget.Bytes);
            Assert.False(large.Trim(100, 100));
        }
        for (int i = 0; i < 1000; i++)
        {
            using var small = new LayeredBitmap(budget);
            small.Ensure(48, 48, 0);
            Assert.Equal(48 * 48 * 4, budget.Bytes);
        }
        Assert.Equal(0, budget.Bytes);
    }

    [Fact]
    public void IncrementalResizeAndThumbMatchFreshRoundedPixels()
    {
        var fence = new Fence(Guid.NewGuid(), "Group", 0, 0, 540, 360);
        using var live = new NativeFenceSurface(0, 0);
        var random = new Random(42);
        for (int i = 0; i < 120; i++)
        {
            var w = i % 4 == 0 ? 540 : 360;
            var h = i % 5 == 0 ? 36 : i % 3 == 0 ? random.Next(100, 360) : 240;
            var layout = new FenceSurfaceLayout(0, 0, w, h);
            double scale = i < 60 ? 1 : 1.5;
            var header = new byte[w * (int)(36 * scale) * 4];
            Array.Fill(header, (byte)123);
            ScrollThumbMetrics? thumb = i % 7 == 0 ? null : new(random.NextDouble() * 0.6, 0.4);
            var hover = i % 9 == 0 ? FenceHit.Right : FenceHit.None;
            var change = w != live.Layout.Width || i == 60;
            live.Update(fence, layout, scale, change ? header : null, hover, default, true, thumb);
            using var reference = new NativeFenceSurface(0, 0);
            reference.Update(fence, layout, scale, header, hover, default, true, thumb);
            for (int y = 0; y < h; y++)
            {
                Assert.True(reference.Pixels(false, y).SequenceEqual(live.Pixels(false, y)));
                Assert.True(reference.Pixels(true, y).SequenceEqual(live.Pixels(true, y)));
            }
        }
    }
}
