using DesktopOrganizer.Core.Desktop;
using DesktopOrganizer.Core.Storage;

namespace DesktopOrganizer.App.Desktop;

/// <summary>One UI-thread owner for outstanding icon debt and the prepared/applied/committed journal.</summary>
internal sealed class IconRecoveryPlan(IIconRecoveryStore? store, Action availabilityChanged)
{
    private bool _loaded;
    private HashSet<string> _armed = new(FenceIconLayout.IdentityComparer);
    private IconRecoveryJournal? _operation;
    internal bool Failed { get; private set; }
    internal bool Applied => _operation?.Phase == RecoveryPhase.Applied;
    internal IReadOnlyList<DesktopIconTarget> Pending { get; private set; } = [];
    internal bool IsArmed(string id) => _armed.Contains(id);

    // Logoff can read storage on another thread. Never transfer mutable coordinator state.
    internal Func<IReadOnlyList<DesktopIconTarget>> CaptureForExit()
    {
        var captured = _loaded ? Pending : null;
        var source = store;
        return () => captured ?? source?.Load() ?? [];
    }

    internal void Load()
    {
        if (_loaded) return;
        try { Publish(store?.Load() ?? [], null); }
        catch { SetFailure(true); throw; }
    }

    internal void Prepare(IReadOnlyList<DesktopIconTarget> next, IReadOnlyDictionary<string, DesktopIcon> present,
        IReadOnlyList<DesktopArea> monitors)
    {
        Load();
        if (_operation is null && Pending.SequenceEqual(next)) return;
        var before = next.Where(t => present.ContainsKey(t.StableId))
            .Select(t => new DesktopIconTarget(t.StableId, present[t.StableId].Position)).ToArray();
        // Keep earlier debt. For a new assignment use its visible pre-move position until commit.
        var pending = Pending.Concat(before.Where(t => IconPlacement.Visible(present[t.StableId], monitors))).Concat(next)
            .DistinctBy(t => t.StableId, FenceIconLayout.IdentityComparer).ToArray();
        var operation = new IconRecoveryJournal(2, Guid.NewGuid(), RecoveryPhase.Prepared, pending, before, next);
        Save(operation);
        Publish(pending, operation);
    }

    internal void MarkApplied()
    {
        if (_operation is null) return;
        // The Shell operation already happened. Keep the retry obligation even if saving this phase fails.
        _operation = _operation with { Phase = RecoveryPhase.Applied };
        Save(_operation);
        SetFailure(false);
    }

    internal void Complete(IReadOnlyList<DesktopIconTarget> next, DesktopIconSnapshot verified,
        IReadOnlyList<DesktopArea> monitors, IReadOnlySet<string> hidden, IReadOnlySet<string>? deleted = null,
        IReadOnlyList<string>? released = null)
    {
        var present = FenceIconLayout.Match(verified.Icons);
        var retained = IconPlacement.Unresolved(Pending, verified, monitors, hidden)
            .Where(t => hidden.Contains(t.StableId) ||
                (!(deleted?.Contains(t.StableId) == true && !present.ContainsKey(t.StableId)) &&
                 !(released?.Contains(t.StableId, FenceIconLayout.IdentityComparer) == true &&
                   present.TryGetValue(t.StableId, out var item) && IconPlacement.Visible(item, monitors))));
        Write(next.Concat(retained).DistinctBy(t => t.StableId, FenceIconLayout.IdentityComparer).ToArray());
    }

    internal void Write(IReadOnlyList<DesktopIconTarget> next)
    {
        Load();
        if (_operation is null && Pending.SequenceEqual(next)) return;
        Save(new(2, _operation?.OperationId ?? Guid.NewGuid(), RecoveryPhase.Committed, next, [], next));
        Publish(next, null);
    }

    private void Save(IconRecoveryJournal journal)
    {
        try
        {
            if (store == null && journal.Pending.Count != 0) throw new InvalidOperationException("Missing recovery journal.");
            store?.SaveJournal(journal);
        }
        catch { SetFailure(true); throw; }
    }

    private void Publish(IReadOnlyList<DesktopIconTarget> pending, IconRecoveryJournal? operation)
    {
        var armed = pending.Select(t => t.StableId).ToHashSet(FenceIconLayout.IdentityComparer);
        _operation = operation;
        Pending = pending;
        _armed = armed;
        _loaded = true;
        SetFailure(false);
    }

    private void SetFailure(bool value)
    {
        if (Failed == value) return;
        Failed = value;
        availabilityChanged();
    }
}
