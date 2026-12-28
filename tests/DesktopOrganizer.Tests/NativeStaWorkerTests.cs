using DesktopOrganizer.App.Desktop;
using DesktopOrganizer.Infrastructure.Interop;

namespace DesktopOrganizer.Tests;

public sealed class NativeStaWorkerTests
{
    [Fact]
    public async Task StopCancelsWaitingWorkButRetainsExecutingJobUntilReturn()
    {
        var token = TestContext.Current.CancellationToken;
        using var release = new ManualResetEventSlim();
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cleaned = false;
        using var worker = new NativeStaWorker(() => cleaned = true);
        var running = worker.Run(() => { start.SetResult(); return release.Wait(TimeSpan.FromSeconds(8), token); }, token);
        await start.Task.WaitAsync(TestContext.Current.CancellationToken);
        var queued = worker.Run(() => false, token);
        var stop = Task.Run(worker.Dispose, TestContext.Current.CancellationToken);
        try
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued);
            Assert.False(cleaned);
            Assert.False(running.IsCompleted);
            Assert.True(worker.RunningTime > TimeSpan.Zero);
            Assert.True(worker.Run(() => false, token).IsCanceled);
        }
        finally { release.Set(); }
        await stop;
        Assert.True(await running);
        Assert.True(cleaned);
    }

    [Fact]
    public async Task SupersededReadAndOverloadDoNotBlockWriter()
    {
        var token = TestContext.Current.CancellationToken;
        using var release = new ManualResetEventSlim();
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var worker = new NativeStaWorker(() => { });
        var running = worker.Run(() => { start.SetResult(); return release.Wait(TimeSpan.FromSeconds(8), token); }, token);
        await start.Task.WaitAsync(TestContext.Current.CancellationToken);
        var old = worker.Run(() => 1, token, selection: true);
        var latest = worker.Run(() => 2, token, selection: true);
        var pending = Enumerable.Range(0, 64).Select(i => worker.Run(() => i, token)).ToArray();
        try
        {
            Assert.True(old.IsCanceled);
            await Assert.ThrowsAsync<InvalidOperationException>(() => worker.Run(() => 65, token));
        }
        finally { release.Set(); }
        Assert.True(await running);
        Assert.Equal(Enumerable.Range(0, 64), await Task.WhenAll(pending));
        Assert.Equal(2, await latest);
    }

    [Fact]
    public void AbandonedDequeuedBatchCompletes()
    {
        var completion = new TaskCompletionSource();
        new DesktopIconCoordinator.MoveBatch(1) { Completion = completion }.Dispose();
        Assert.True(completion.Task.IsCanceled);
    }

    [Fact]
    public void SlowDragAndSecureDesktopAreNotLostReleases()
    {
        var minute = TimeSpan.FromMinutes(1);
        Assert.False(DesktopIconEvents.LostRelease(true, true, true, false, false, minute));
        Assert.False(DesktopIconEvents.LostRelease(true, true, false, true, false, minute));
        Assert.False(DesktopIconEvents.LostRelease(true, true, false, false, true, minute));
        Assert.False(DesktopIconEvents.LostRelease(true, false, false, false, false, minute));
        Assert.False(DesktopIconEvents.LostRelease(true, true, false, false, false, TimeSpan.Zero));
        Assert.True(DesktopIconEvents.LostRelease(true, true, false, false, false, minute));
        Assert.True(DesktopIconEvents.LostRelease(false, false, true, true, true, TimeSpan.Zero));
    }
}
