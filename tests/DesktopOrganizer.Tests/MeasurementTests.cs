using DesktopOrganizer.App.Desktop;
using DesktopOrganizer.Infrastructure.Interop;

namespace DesktopOrganizer.Tests;

public sealed class MeasurementTests
{
    [Fact]
    public void MissingAndLostPositionSamplesAreNotReportedAsZero()
    {
        var first = NativeMethods.PositionCalls;
        Assert.Equal(NativeMethods.SampleState.NotMeasured, first.Since(default).State);
        Assert.Null(first.Since(default).Count);
        var idle = first.Since(first);
        Assert.Equal(NativeMethods.SampleState.Measured, idle.State);
        Assert.Equal(0L, idle.Count);
        Assert.Equal(0d, idle.Milliseconds);
        foreach (var invalid in new[] { first with { ThreadId = first.ThreadId + 1 },
            first with { Count = first.Count - 1 }, first with { Ticks = first.Ticks - 1 } })
        {
            var lost = invalid.Since(first);
            Assert.Equal(NativeMethods.SampleState.Lost, lost.State);
            Assert.Null(lost.Count);
            Assert.Null(lost.Milliseconds);
        }
        var measured = (first with { Count = first.Count + 2, Ticks = first.Ticks + System.Diagnostics.Stopwatch.Frequency }).Since(first);
        Assert.Equal(2L, measured.Count);
        Assert.Equal(1000d, measured.Milliseconds);
        Assert.Null(default(AnimationFrameMetrics).EstimatedMissedCadenceFrames);
    }
}
