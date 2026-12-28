using DesktopOrganizer.Core.Desktop;

namespace DesktopOrganizer.App.Desktop;

/// <summary>The proposal remains private until Shell positioning is read back and the durable commit succeeds.</summary>
public sealed class IconLayoutTransaction(IDesktopIconService icons)
{
    /// <param name="keepOnRollback">
    /// Targets that repair state independent of the proposal (re-parking items Explorer pushed onto the desktop).
    /// A rejected commit must never move them back to the positions Explorer displaced them to.
    /// </param>
    public async Task<DesktopIconSnapshot> ApplyPlannedAsync(Func<DesktopIconSnapshot, IReadOnlyList<DesktopIconTarget>> layout,
        Func<DesktopIconSnapshot, Task<bool>> commit, CancellationToken cancellationToken = default,
        Func<string, bool>? keepOnRollback = null, IReadOnlySet<string>? positionScope = null,
        Action<DesktopIconSnapshot>? prepare = null, Action? applied = null, Action<DesktopIconSnapshot>? finalize = null,
        Func<bool>? canRollback = null)
    {
        IReadOnlyList<DesktopIconTarget> targets = [], rollback = [];
        DesktopIconSnapshot? basis = null;
        bool attempted = false;
        IReadOnlyList<DesktopIconTarget> Plan(DesktopIconSnapshot snapshot)
        {
            if (!snapshot.Connected || !snapshot.CanPosition || snapshot.Error is not null)
                throw new InvalidOperationException("Complete icon inventory required.");
            basis = snapshot;
            targets = layout(snapshot);
            var matched = FenceIconLayout.Match(snapshot.Icons);
            rollback = targets.Where(t => matched.ContainsKey(t.StableId) && keepOnRollback?.Invoke(t.StableId) != true)
                .Select(t => new DesktopIconTarget(t.StableId, matched[t.StableId].Position)).ToArray();
            attempted = prepare is null && targets.Count != 0;
            return prepare is null ? targets : [];
        }
        DesktopIconSnapshot snapshot;
        try
        {
            if (icons is IDesktopDropReconciler native)
            {
                await native.ReconcileDropAsync(Plan, cancellationToken, positionScope);
                if (prepare is not null)
                {
                    // The first pass requested no mutation. Do disk I/O outside the STA callback and redraw lease.
                    prepare(basis!);
                    if (targets.Count != 0)
                        await native.ReconcileDropAsync(current =>
                        {
                            if (current.Error is not null || !current.CanPosition || !current.Connected ||
                                current.Metrics != basis!.Metrics || !current.Icons.SequenceEqual(basis.Icons))
                                throw new InvalidOperationException("Desktop changed while preparing recovery.");
                            attempted = true;
                            return targets;
                        }, cancellationToken, positionScope);
                }
                snapshot = await ReadVerifiedAsync(targets, cancellationToken);
            }
            else
            {
                Plan(await icons.ReadAsync(cancellationToken));
                prepare?.Invoke(basis!);
                attempted = targets.Count != 0;
                snapshot = await PositionVerifiedAsync(targets, cancellationToken, drop: true);
            }
            applied?.Invoke();
            if (!await commit(snapshot)) throw new InvalidOperationException("Icon layout commit rejected.");
        }
        catch (Exception failure)
        {
            if (attempted && canRollback?.Invoke() != false) await RollbackAsync(rollback, failure);
            throw;
        }
        // The membership is durable. A journal failure must never roll back the Shell now.
        finalize?.Invoke(snapshot);
        return snapshot;
    }
    private async Task<DesktopIconSnapshot> ReadVerifiedAsync(IReadOnlyList<DesktopIconTarget> targets, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var snapshot = await icons.ReadAsync(cancellationToken);
            if (IconPlacement.AtTargets(snapshot, targets)) return snapshot;
            await Task.Delay(16, cancellationToken);
        }
        throw new InvalidOperationException("Explorer did not retain the requested icon positions; assignment was not saved.");
    }
    private async Task RollbackAsync(IReadOnlyList<DesktopIconTarget> rollback, Exception failure)
    {
        if (rollback.Count == 0) return;
        try { await PositionVerifiedAsync(rollback, CancellationToken.None); }
        catch (Exception recoveryFailure)
        { throw new AggregateException("Icon layout failed and original Explorer positions could not be restored.", failure, recoveryFailure); }
    }
    public Task<DesktopIconSnapshot> ApplyAsync(IReadOnlyList<DesktopIconTarget> targets, IReadOnlyList<DesktopIconTarget> rollback,
        Func<bool> commit, CancellationToken cancellationToken = default)
        => ApplyDeferredAsync(targets, rollback, () => Task.FromResult(commit()), cancellationToken);

    public async Task<DesktopIconSnapshot> ApplyDeferredAsync(IReadOnlyList<DesktopIconTarget> targets, IReadOnlyList<DesktopIconTarget> rollback,
        Func<Task<bool>> commit, CancellationToken cancellationToken = default)
    {
        try
        {
            var snapshot = await PositionVerifiedAsync(targets, cancellationToken, drop: true);
            if (!await commit()) throw new InvalidOperationException("Icon layout commit rejected; original positions restored.");
            return snapshot;
        }
        catch (Exception failure)
        {
            // Disposal only cancels observation; the return trip must still be attempted on the Shell worker.
            await RollbackAsync(rollback, failure);
            throw;
        }
    }
    public async Task<DesktopIconSnapshot> PositionVerifiedAsync(IReadOnlyList<DesktopIconTarget> targets, CancellationToken cancellationToken = default, bool drop = false)
    {
        DesktopIconSnapshot? snapshot = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (targets.Count != 0 && (!drop || attempt == 0))
            {
                if (drop && icons is IDesktopDropPositioner batch) await batch.PositionDropAsync(targets, cancellationToken);
                else await icons.PositionAsync(targets, cancellationToken);
            }
            snapshot = await icons.ReadAsync(cancellationToken);
            if (IconPlacement.AtTargets(snapshot, targets)) return snapshot;
            // Drop has one visual write. Retry readback only; a competing Explorer write rejects
            // the proposal and restores the original state instead of visibly positioning again.
            await Task.Delay(16, cancellationToken);
        }
        throw new InvalidOperationException("Explorer did not retain the requested icon positions; assignment was not saved.");
    }
}
