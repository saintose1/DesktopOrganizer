using DesktopOrganizer.Core.Desktop;
using DesktopOrganizer.Core.Models;
using Microsoft.Extensions.Logging;

namespace DesktopOrganizer.App.Desktop;

/// <summary>Auto-sort rules: new unassigned desktop items join the first Fence whose rule matches their name.</summary>
public sealed partial class DesktopIconCoordinator
{
    internal sealed class AutoSortBaseline
    {
        private HashSet<string>? _processed;
        public void Seed(IEnumerable<string> ids) => _processed ??= ids.ToHashSet(FenceIconLayout.IdentityComparer);
        public bool Pending(string id) => _processed?.Contains(id) == false;
        public void Accept(IEnumerable<string> ids) => _processed?.UnionWith(ids);
        public void Removed(string id) => _processed?.Remove(id);
    }
    private readonly AutoSortBaseline _baseline = new();

    internal readonly record struct AutoSortCounts(int Seen, int Matched, int Assigned)
    {
        public int Skipped => Seen - Assigned;
        internal static AutoSortCounts Compare(IEnumerable<DesktopIcon> newcomers, IReadOnlySet<string> before,
            IReadOnlyList<Fence> proposed, IReadOnlyList<Fence>? committed)
        {
            var seen = newcomers.Select(i => i.StableId).Where(id => !before.Contains(id))
                .ToHashSet(FenceIconLayout.IdentityComparer);
            int Added(IReadOnlyList<Fence> groups) => groups.SelectMany(f => f.Icons).Select(i => i.StableId)
                .Intersect(seen, FenceIconLayout.IdentityComparer).Count();
            return new(seen.Count, Added(proposed), committed is null ? 0 : Added(committed));
        }
    }

    private async Task AutoSortNewItemsAsync(DesktopIconSnapshot snapshot)
    {
        if (Busy()) return;
        // A missing view item can be Hidden. Only confirmed removal forgets an identity.
        if (!_fences.Any(f => !f.AutoSort.IsEmpty))
        {
            _baseline.Accept(snapshot.Icons.Select(i => i.StableId));
            return;
        }
        var assigned = _fences.SelectMany(f => f.Icons).Select(i => i.StableId).ToHashSet(FenceIconLayout.IdentityComparer);
        var renamed = _renames.Values.ToHashSet(FenceIconLayout.IdentityComparer); // renamed group items keep their group
        var newcomers = snapshot.Icons.Where(i => _baseline.Pending(i.StableId) && !assigned.Contains(i.StableId) && !renamed.Contains(i.StableId)).ToArray();
        if (newcomers.Length == 0) return;
        var allowScroll = _host.CanClip;
        var offsets = new Dictionary<Guid, double>(_scrollOffsets);
        var source = _fences.ToArray(); var revision = _revision; var sequence = _explorerGesture.Sequence;
        var scales = source.ToDictionary(f => f.Id, _host.GetScale);
        var monitors = _monitors.ToArray();
        IReadOnlyList<Fence> changed = FenceAutoSort.AssignNew(source, newcomers, snapshot.Metrics, f => scales[f.Id], allowScroll);
        var proposed = changed;
        void Report(bool completed)
        {
            var counts = AutoSortCounts.Compare(newcomers, assigned, proposed, completed ? changed : null);
            _logger.LogInformation("Auto-sort seen={Seen} matched={Matched} assigned={Assigned} skipped={Skipped} completed={Completed}",
                counts.Seen, counts.Matched, counts.Assigned, counts.Skipped, completed);
        }
        if (SameState(source, changed))
        {
            _baseline.Accept(newcomers.Select(i => i.StableId));
            Report(true);
            return;
        }
        var committed = false;
        _state = CoordinatorState.ApplyingLayout;
        try
        {
            var positioned = await _transaction.ApplyPlannedAsync(final =>
            {
                var present = FenceIconLayout.Match(final.Icons);
                changed = FenceAutoSort.AssignNew(source, newcomers.Where(n => present.ContainsKey(n.StableId)).ToArray(), final.Metrics, f => scales[f.Id], allowScroll);
                return FenceIconLayout.ChangedTargets(IconPlacement.ChangedFenceTargets(source, changed, monitors, final.Metrics, offsets, scales), final.Icons);
            }, verified =>
            {
                if (Busy() || _revision != revision || _explorerGesture.Sequence != sequence) return Task.FromResult(false);
                committed = SameState(source, changed) || _commit(changed);
                return Task.FromResult(committed);
            }, _shutdown.Token, prepare: basis => PrepareRecovery(IconPlacement.ReturnPositions(changed), basis),
                applied: MarkApplied, finalize: verified => CompleteRecovery(IconPlacement.ReturnPositions(changed), verified),
                canRollback: () => CanRollback(sequence, revision));
            _baseline.Accept(changed.SelectMany(f => f.Icons).Select(i => i.StableId));
            ApplySnapshot(positioned);
        }
        finally
        {
            if (_state == CoordinatorState.ApplyingLayout) _state = CoordinatorState.Observing;
            Report(committed);
        }
    }
}
