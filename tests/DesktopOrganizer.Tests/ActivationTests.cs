using DesktopOrganizer.Infrastructure.Interop;
using Product = DesktopOrganizer.App.App;

namespace DesktopOrganizer.Tests;

public sealed class ActivationTests
{
    [Fact]
    public void OnlyOrdinaryLaunchCanActivate()
    {
        for (var flags = 0; flags < 16; flags++)
            Assert.Equal(flags == 0, Product.ShouldActivate((flags & 1) != 0, (flags & 2) != 0,
                (flags & 4) != 0, (flags & 8) != 0));
    }

    [Fact]
    public async Task OnlyTheMatchingProfileAndModeReceivesRequestsAndAcknowledgesAfterShow()
    {
        var key = Guid.NewGuid().ToString("N");
        var name = ProfileActivation.Name(key, true);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var calls = 0;
        var listen = ProfileActivation.ListenAsync(name, _ => Task.FromResult(Interlocked.Increment(ref calls) != 1), stop.Token);
        try
        {
            Assert.False(await ProfileActivation.RequestAsync(ProfileActivation.Name(key, false), 75));
            Assert.False(await ProfileActivation.RequestAsync(ProfileActivation.Name(key + "b", true), 75));
            Assert.Equal(0, calls);
            Assert.False(await ProfileActivation.RequestAsync(name));
            for (var i = 0; i < 10; i++) Assert.True(await ProfileActivation.RequestAsync(name));
            Assert.Equal(11, calls);
        }
        finally
        {
            await stop.CancelAsync();
            try { await listen.WaitAsync(TimeSpan.FromSeconds(4), TestContext.Current.CancellationToken); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
        Assert.False(await ProfileActivation.RequestAsync(name, 75));
    }
}
