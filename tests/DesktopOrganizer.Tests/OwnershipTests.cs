using DesktopOrganizer.App.Desktop;
using DesktopOrganizer.Core.Desktop;
using DesktopOrganizer.Core.Models;
using DesktopOrganizer.Core.Storage;
using DesktopOrganizer.Infrastructure.Interop;
using Microsoft.Extensions.Logging.Abstractions;

namespace DesktopOrganizer.Tests;

public sealed class OwnershipTests
{
    private static readonly DesktopArea[] Monitors = [new(-1920, -180, 1920, 1040), new(0, 0, 2560, 1400)];
    private static readonly DesktopIcon Icon = new(0, "Item", "Item", default, new(-200, 30), new(-200, 30, 80, 90));

    private sealed class Journal : IIconRecoveryStore
    {
        public List<IconRecoveryJournal> Writes { get; } = [];
        public RecoveryPhase? Fail { get; set; }
        public IReadOnlyList<DesktopIconTarget> Load() => [];
        public void Save(IReadOnlyList<DesktopIconTarget> targets) => throw new InvalidOperationException();
        public void SaveJournal(IconRecoveryJournal journal)
        {
            if (Fail == journal.Phase) throw new IOException();
            Writes.Add(journal);
        }
    }

    [Fact]
    public void RecoveryMaintainsOrderExistingDebtAndStableOperationAcrossRetry()
    {
        var journal = new Journal();
        var changes = 0;
        var plan = new IconRecoveryPlan(journal, () => changes++);
        DesktopIconTarget[] next = [new("Item", new(120, 300))];
        var matched = FenceIconLayout.Match([Icon]);
        journal.Fail = RecoveryPhase.Prepared;
        Assert.Throws<IOException>(() => plan.Prepare(next, matched, Monitors));
        Assert.False(plan.IsArmed("Item"));
        Assert.True(plan.Failed);
        journal.Fail = null;
        plan.Prepare(next, matched, Monitors);
        Assert.True(plan.IsArmed("item"));
        var exit = plan.CaptureForExit();
        Assert.Equal(Icon.Position, Assert.Single(plan.Pending).Position);
        plan.MarkApplied();
        journal.Fail = RecoveryPhase.Committed;
        var verified = new DesktopIconSnapshot(true, true, [Icon], default);
        Assert.Throws<IOException>(() => plan.Complete(next, verified, Monitors, new HashSet<string>()));
        Assert.True(plan.Applied);
        Assert.Equal(Icon.Position, Assert.Single(plan.Pending).Position);
        journal.Fail = null;
        plan.Complete(next, verified, Monitors, new HashSet<string>());
        plan.Write(next);
        Assert.Equal(next, plan.Pending);
        Assert.Equal(Icon.Position, Assert.Single(exit()).Position);
        Assert.False(plan.Failed);
        Assert.Equal(4, changes);
        Assert.Single(journal.Writes.Select(j => j.OperationId).Distinct());
        Assert.Equal([RecoveryPhase.Prepared, RecoveryPhase.Applied, RecoveryPhase.Committed], journal.Writes.Select(j => j.Phase));
    }

    [Fact]
    public void FailedAppliedWriteKeepsGuardUntilVerification()
    {
        var journal = new Journal { Fail = RecoveryPhase.Applied };
        var plan = new IconRecoveryPlan(journal, () => { });
        plan.Prepare([new("Item", default)], FenceIconLayout.Match([Icon]), Monitors);
        Assert.Throws<IOException>(plan.MarkApplied);
        Assert.True(plan.Applied);
        Assert.True(plan.Failed);
        var verified = new DesktopIconSnapshot(true, true, [Icon], default);
        plan.Complete([], verified, Monitors, new HashSet<string> { "Item" }, released: ["Item"]);
        Assert.True(plan.IsArmed("Item"));
        plan.Complete([], verified, Monitors, new HashSet<string>(), released: ["Item"]);
        Assert.Empty(plan.Pending);
    }

    [Fact]
    public void SessionFailuresDoNotMasqueradeAsEmptyInventory()
    {
        var transient = DesktopIconService.FailedInventory(true, new IOException());
        Assert.True(transient.Retryable);
        Assert.False(transient.CanPosition);
        Assert.False(DesktopDiagnostics.Complete(transient));
        Assert.False(DesktopIconService.FailedInventory(false, new IOException()).Retryable);
        Assert.False(DesktopIconService.FailedInventory(true, new UnauthorizedAccessException()).Retryable);
    }

    [Fact]
    public void PhysicalFrameUsesSingleHeightAcrossProjectionHitAndClientClip()
    {
        var fence = new Fence(Guid.NewGuid(), "Group", -820.25, -50.5, 400, 300);
        var layout = new FenceHeightAnimationGeometry(fence, Monitors[0]).At(120.75)!.Value;
        var frame = new FenceFrame(fence, layout, 1.5, FenceHit.None, null, 120.75, 12, 1, 2, 3);
        Assert.Equal(new FenceSurfaceLayout(-821, -51, 401, 122), layout);
        Assert.Equal((1108, 183, 1491, 242), frame.ShellClip(Monitors[0]));
        Assert.Equal(new DesktopBounds(-812, 4, 383, 58), frame.Content);
        Assert.Equal(FenceHit.Bottom, frame.Hit(new(-600, 69)));
        Assert.False(frame.Contains(new(-600, 71)));
        Assert.Equal(300, fence.Height);
    }

    [Fact]
    public Task FailedTransitionNotificationDoesNotLockTheNextGesture() => ThemeResourceTests.OnSta(() =>
    {
        using var host = new Win32DesktopHost(new(NullLogger<DesktopDiscovery>.Instance),
            NullLogger<Win32DesktopHost>.Instance) { Offline = true };
        using var desktop = new DesktopIntegrationService(host, new(), NullLogger<DesktopIntegrationService>.Instance);
        var original = new Fence(Guid.NewGuid(), "Group", 0, 0, 300, 240);
        desktop.SetFences([original]);
        var calls = 0;
        var inTransition = false;
        desktop.ConnectionChanged += (_, _) =>
        {
            if (!desktop.IsPresentingTransition) { inTransition = false; return; }
            if (inTransition) return; // Error publication is part of the same attempt.
            inTransition = true;
            calls++;
            throw new InvalidOperationException("Test notification");
        };
        host.NotifyCollapse(original);
        Assert.False(desktop.IsPresentingTransition);
        Assert.True(host.InteractionEnabled);
        host.NotifyCollapse(original);
        Assert.Equal(2, calls);
        Assert.False(desktop.IsPresentingTransition);
        Assert.True(host.InteractionEnabled);
    });
}
