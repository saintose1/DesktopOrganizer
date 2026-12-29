using DesktopOrganizer.Core.Localization;
using System.Buffers;
using System.Collections;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Threading;
using DesktopOrganizer.Core.Desktop;
using DesktopOrganizer.Core.Models;
using DesktopOrganizer.Core.Storage;
using DesktopOrganizer.Infrastructure.Interop;
using Microsoft.Extensions.Logging;

namespace DesktopOrganizer.App.Desktop;

/// <summary>Event-driven drop reconciliation and serialized/coalesced live positioning.</summary>
public sealed partial class DesktopIconCoordinator : IDisposable
{
    private readonly IDesktopIconService _icons;
    private readonly IconLayoutTransaction _transaction;
    private readonly Win32DesktopHost _host;
    private readonly ILogger<DesktopIconCoordinator> _logger;
    private readonly DispatcherTimer _timer, _releaseTimer, _followUp;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Func<IReadOnlyList<Fence>, bool> _commit;
    private readonly IIconRecoveryStore? _recoveryStore;
    private readonly IDesktopItemConcealment? _concealment;
    private IReadOnlyList<DesktopIconTarget> _recovery = [];
    private IReadOnlyList<Fence> _fences = [];
    private Dictionary<string, DesktopIcon> _matched = new(FenceIconLayout.IdentityComparer);
    private DesktopIcon[] _beforeExplorerDrag = [];
    private HashSet<string> _previousMissing = new(FenceIconLayout.IdentityComparer);
    private readonly Dictionary<string, string> _renames = new(FenceIconLayout.IdentityComparer);
    private readonly HashSet<string> _removed = new(FenceIconLayout.IdentityComparer);
    private readonly Dictionary<Guid, double> _scrollOffsets = [];
    private IReadOnlyList<DesktopArea> _monitors = [];
    private enum CoordinatorState { Idle, Observing, ApplyingLayout, Moving, Stopping }
    private MoveBatch? _pending;
    private CoordinatorState _state;
    private bool _initialized, _disposed, _positioningAvailable, _requested, _recoveryLoaded;
    private DispatcherOperation? _scheduled;
    private long _revision, _explorerGeneration, _topologyGeneration;
    private readonly ExplorerGesture _explorerGesture = new();
    private Task? _selectionRead;
    private CancellationTokenSource? _observationRead;
    private bool _layoutDeferred;
    private bool IsObserving => _state is CoordinatorState.Observing or CoordinatorState.ApplyingLayout;
    private bool IsApplyingLayout => _state == CoordinatorState.ApplyingLayout;
    private bool IsMoving => _state == CoordinatorState.Moving;
    private bool IsStopping => _state == CoordinatorState.Stopping;
    internal bool InventoryReady => _state == CoordinatorState.Idle && _initialized && _positioningAvailable;
    internal bool ContainsIcons(IEnumerable<string> ids) => ids.All(_matched.ContainsKey);
    public ExplorerGesturePhase ExplorerPhase => _explorerGesture.Phase;
    private TaskCompletionSource? _idle;
    internal event Action? LayoutChanged;
    public event Action<long, double>? FramePresented;
    public long LastPresentationAt { get; private set; }
    private bool _interactionActive;
    public bool InteractionActive
    {
        get => _interactionActive;
        set
        {
            if (_interactionActive == value) return;
            _interactionActive = value;
            if (!value && _timer.IsEnabled) RequestObservation(DispatcherPriority.Input);
        }
    }
    private string? _lastMoveError;
    public bool Enabled { get; set; } = true;
    private bool _concealWhenIdle;
    /// <summary>True also hides the just-collapsed group while the pointer is still over its header.</summary>
    public bool ConcealWhenIdle
    {
        get => _concealWhenIdle;
        set { if (_concealWhenIdle == value) return; _concealWhenIdle = value; if (value) UpdateConcealmentHeader(null); }
    }
    public IconGridMetrics Metrics { get; private set; } = IconGridMetrics.Default;
    private DesktopReadiness _readiness = DesktopReadiness.Reading;
    private bool _journalFailed;
    internal DesktopReadiness Readiness => _journalFailed ? DesktopReadiness.RecoveryFailed : _readiness;
    internal static DesktopReadiness Assess(DesktopIconSnapshot snapshot) =>
        !snapshot.Connected ? DesktopReadiness.Reading :
        snapshot.AutoArrange ? DesktopReadiness.AutoArrange :
        !snapshot.CanPosition || snapshot.Error is not null ? DesktopReadiness.Unavailable : DesktopReadiness.Ready;

    private void SetReadiness(DesktopReadiness value)
    {
        if (_readiness == value) return;
        _readiness = value;
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    public string Status { get; private set; } = "Desktop icons: discovery pending";
    public event EventHandler? StatusChanged;
    public event Action? GestureSettled;
    public DesktopIconCoordinator(IDesktopIconService icons, Win32DesktopHost host, ILogger<DesktopIconCoordinator> logger,
        Func<IReadOnlyList<Fence>, bool> commit, IIconRecoveryStore? recoveryStore = null)
    {
        _icons = icons; _transaction = new(icons); _host = host; _logger = logger; _commit = commit; _recoveryStore = recoveryStore;
        _concealment = icons as IDesktopItemConcealment;
        // Explorer item WinEvents, Shell change notifications, host environment changes and raw input drive observation.
        // A full inventory read costs hundreds of cross-process calls, so the idle poll is strictly a low-frequency safety net.
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(15) };
        _followUp = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
        _followUp.Tick += (_, _) => { _followUp.Stop(); RequestObservation(); };
        _releaseTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(16) };
        _timer.Tick += OnTick; _releaseTimer.Tick += OnReleaseTick;
        _host.IconPositionsChanged += OnExplorerChanged;
        _host.IconRenamed += OnIconRenamed;
        _host.IconRemoved += OnIconRemoved;
        _host.ExplorerPointer += OnExplorerPointer;
        _host.EnvironmentChanged += OnHostEnvironmentChanged;
        _host.SetSelectionReader(icons as IDesktopSelectionReader);
    }
    public void Start() { _timer.Start(); RequestObservation(); }
    public void SetFences(IReadOnlyList<Fence> fences)
    {
        // A title/style preview updates our snapshot without positioning or redrawing Explorer icons.
        var presentationOnly = fences.Count == _fences.Count && fences.Zip(_fences).All(pair =>
            pair.First.Id == pair.Second.Id && pair.First.X == pair.Second.X && pair.First.Y == pair.Second.Y &&
            pair.First.Width == pair.Second.Width && pair.First.Height == pair.Second.Height &&
            pair.First.IsCollapsed == pair.Second.IsCollapsed && pair.First.Icons.SequenceEqual(pair.Second.Icons));
        _fences = fences; _revision++;
        ClampScrollOffsets();
        SyncShellHook();
        if (presentationOnly) return;
        if (_initialized && _positioningAvailable && !IsApplyingLayout && !InteractionActive && !_host.HasActiveInteraction)
        {
            if (ExplorerBusy()) _layoutDeferred = true;
            else QueueAll();
        }
    }
    internal void OnExplorerPointer(ExplorerPointerEvent input)
    {
        if (_disposed || IsStopping) return;
        if (input.Phase == ExplorerPointerPhase.Pressed)
        {
            _observationRead?.Cancel(); // Do not make the real gesture wait behind a full idle inventory read.
            if (input.SelectionSnapshot is null) _host.Trace.Begin();
            _releaseTimer.Start();
            _previousMissing.Clear();
            _beforeExplorerDrag = _matched.Values.ToArray();
            _explorerGesture.Begin(input.Point, input.Background); _selectionRead = null;
            if (input.SelectionSnapshot is not null)
                _selectionRead = CaptureSelectionAsync(input.SelectionSnapshot, _explorerGesture.Sequence);
            else if (!input.Background && _icons is IDesktopSelectionReader reader)
                _selectionRead = CaptureSelectionAsync(reader.ReadSelectionAsync(input.Point, _shutdown.Token), _explorerGesture.Sequence);
            UpdateConcealmentHeader(null);
        }
        else if (input.Phase == ExplorerPointerPhase.DragStarted && _explorerGesture.StartDrag())
        {
            _host.Trace.Mark("DragStarted");
            if (_explorerGesture.Phase is ExplorerGesturePhase.SingleDrag or ExplorerGesturePhase.MultiDrag)
                _ = ConcealParkedNowAsync();
            if (_selectionRead is null && _icons is IDesktopSelectionReader reader)
                _selectionRead = CaptureSelectionAsync(reader.ReadSelectionAsync(_explorerGesture.PressPoint, _shutdown.Token), _explorerGesture.Sequence);
        }
        else if (input.Phase == ExplorerPointerPhase.Released)
        {
            _host.Trace.Mark("Gesture.release");
            _explorerGesture.Release(input.Point, input.DesktopTarget); _releaseTimer.Start(); RequestObservation(DispatcherPriority.Input);
        }
        else if (input.Phase == ExplorerPointerPhase.Cancelled)
        {
            _observationRead?.Cancel();
            _explorerGesture.Cancel(); _selectionRead = null; _beforeExplorerDrag = [];
            _releaseTimer.Start();
        }
    }
    private async Task CaptureSelectionAsync(Task<DesktopSelection> snapshot, long sequence)
    {
        try
        {
            if (_explorerGesture.Capture(sequence, await snapshot) &&
                _explorerGesture.Phase is ExplorerGesturePhase.SingleDrag or ExplorerGesturePhase.MultiDrag)
                _ = ConcealParkedNowAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { _logger.LogWarning(error, "Could not capture Explorer selection; this gesture will not reassign partial groups"); }
    }
    private void OnExplorerChanged()
    {
        if (_disposed || IsMoving || IsApplyingLayout || InteractionActive || _host.HasActiveInteraction) return;
        if (ExplorerBusy()) { _releaseTimer.Start(); return; }
        // Explorer's capture end follows its native drop (and its reflow of parked items):
        // re-park immediately instead of waiting for the next release timer tick.
        RequestObservation(_explorerGesture.Phase == ExplorerGesturePhase.PostDropReconciliation
            ? DispatcherPriority.Input : DispatcherPriority.Background);
    }
    private void OnHostEnvironmentChanged()
    {
        if (_disposed || IsStopping) return;
        if (_explorerGeneration != _host.ExplorerGeneration || _topologyGeneration != _host.TopologyGeneration)
        {
            _topologyGeneration = _host.TopologyGeneration;
            _explorerGeneration = _host.ExplorerGeneration;
            ++_revision;
            _observationRead?.Cancel();
            _initialized = _positioningAvailable = false;
            _pending?.Dispose(); _pending = null;
            _matched = new(FenceIconLayout.IdentityComparer);
            _host.SetIcons(_matched);
            _renames.Clear();
            _scrollOffsets.Clear();
        }
        if (_host.Handles is not null)
        {
            try { _monitors = _host.GetMonitorAreas(); }
            catch (Exception error) { _logger.LogDebug(error, "Monitor layout refresh deferred"); }
            SyncShellHook(repaint: true);
        }
        RequestObservation(DispatcherPriority.Input);
    }
    private void OnIconRenamed(string before, string after)
    {
        var comparer = FenceIconLayout.IdentityComparer;
        var assigned = _fences.SelectMany(f => f.Icons).Any(i => comparer.Equals(i.StableId, before));
        var sources = _renames.Where(p => comparer.Equals(p.Value, before)).Select(p => p.Key).ToArray();
        if (!assigned && sources.Length == 0) return;
        foreach (var original in sources)
        {
            _renames[original] = after;
        }
        if (assigned) _renames[before] = after;
        _revision++; // Invalidate a proposal computed before a newer native rename pair.
        RequestObservation();
    }
    private void OnIconRemoved(string identity)
    {
        _baseline.Removed(identity);
        if (_fences.SelectMany(f => f.Icons).Any(i => FenceIconLayout.IdentityComparer.Equals(i.StableId, identity)) && _removed.Add(identity)) _revision++;
        RequestObservation();
    }
    private int _inventoryFailures, _missingFailures;

    internal static TimeSpan RetryDelay(int failures) => TimeSpan.FromMilliseconds(failures switch
    {
        <= 1 => 250, 2 => 500, 3 => 1000, 4 => 2000, 5 => 5000, _ => 15000
    });

    private void RetryAfter(int failures)
    {
        _followUp.Stop();
        if (failures >= 6) return; // the 15 s safety poll and real events continue
        _followUp.Interval = RetryDelay(failures);
        _followUp.Start();
    }

    private void OnReleaseTick(object? sender, EventArgs args)
    {
        if (_disposed || IsStopping) { _releaseTimer.Stop(); return; }
        _host.CheckExplorerGesture();
        if (_pending is not null && _state == CoordinatorState.Idle && !ExplorerPositioningBusy())
            RunObserved(MoveLatestAsync(), nameof(MoveLatestAsync));
        if (ExplorerBusy() || _pending is not null) return;
        _releaseTimer.Stop(); RequestObservation(DispatcherPriority.Input);
    }
    private void RequestObservation(DispatcherPriority priority = DispatcherPriority.Background)
    {
        if (_disposed || IsStopping) return;
        _requested = true;
        if (_state != CoordinatorState.Idle) return;
        if (_scheduled is { } pending)
        {
            if (pending.Priority < priority) pending.Priority = priority;
            return;
        }
        _scheduled = _dispatcher.BeginInvoke(priority, new Action(() => { _scheduled = null; RunObserved(ObserveAsync(), nameof(ObserveAsync)); }));
    }
    private void RunObserved(Task task, string operation)
    {
        if (task.IsCompletedSuccessfully) return;
        _ = task.ContinueWith(faulted =>
        {
            if (faulted.Exception is { } error) _logger.LogError(error.GetBaseException(), "Unhandled error in {Operation}", operation);
        }, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
    private void OnTick(object? sender, EventArgs args) => RunObserved(ObserveAsync(), nameof(ObserveAsync));
    private async Task ObserveAsync()
    {
        if (_disposed || _state != CoordinatorState.Idle || InteractionActive || _host.HasActiveInteraction) return;
        if (ExplorerBusy()) { _releaseTimer.Start(); return; }
        _state = CoordinatorState.Observing; _requested = false;
        var sequence = _explorerGesture.Sequence;
        try
        {
            if (_selectionRead is not null)
            {
                _observationRead = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
                await _selectionRead.WaitAsync(_observationRead.Token);
                _observationRead.Dispose(); _observationRead = null;
            }
            if (Busy() || _explorerGesture.Sequence != sequence) { RequestObservation(DispatcherPriority.Input); return; }
            if (_initialized && _positioningAvailable && Enabled && _host.PresentationConnected &&
                _explorerGesture.Drop is { DesktopTarget: true } drop &&
                (DropAffectsFence(drop) || _fences.Any(f => f.IsCollapsed && !f.Icons.IsEmpty)))
            {
                // Explorer's reflow of parked items is on screen right now: no extra cross-process
                // presentation checks before the re-park batch (the next observation performs them).
                _host.Trace.Mark("Drop.tick");
                try { await ReconcileDropAsync(drop); }
                catch (Exception) when (!_disposed) { _retryDropRepair = true; throw; }
                return;
            }
            // Shell refresh can reset the ListView background before item enumeration becomes consistent.
            _host.ReconcileExplorerPresentation();
            _observationRead = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
            var generation = _host.InventoryGeneration;
            var snapshot = await _icons.ReadAsync(_observationRead.Token);
            if (_disposed || IsStopping) return;
            if (generation != _host.InventoryGeneration) { RequestObservation(); return; }
            // An idle read started before a complete fast drag must not consume that newer drop.
            if (Busy() || _explorerGesture.Sequence != sequence) { RequestObservation(DispatcherPriority.Input); return; }
            if (snapshot.Error is not null || !snapshot.Connected) SetReadiness(Assess(snapshot));
        SetStatus($"Desktop icons: {(snapshot.Connected ? snapshot.Icons.Count.ToString() : "Disconnected")}" +
                (snapshot.Error is null ? snapshot.Notice is null ? "" : " · " + snapshot.Notice : " · " + snapshot.Error));
            if (!snapshot.Connected) { _host.InvalidateInventory(); _previousMissing.Clear(); _initialized = false; _positioningAvailable = false; return; }
            // Retain the last complete snapshot and readiness through transient Explorer enumeration failures.
            // Shell membership changes often make one enumeration inconsistent; retry soon, not at the safety poll.
            if (snapshot.Error is not null)
            {
                _host.InvalidateInventory();
                _previousMissing.Clear();
                RetryAfter(snapshot.CanPosition || snapshot.Retryable ? ++_inventoryFailures : 6);
                return;
            }
            _inventoryFailures = 0;
            _followUp.Stop();
            _host.ReconcileExplorerPresentation();
            var republish = !_host.InventoryValid;
            var matched = FenceIconLayout.Match(snapshot.Icons);
            if ((_icons is DesktopIconService service && service.LastInventoryView != _host.Handles) ||
                !_host.AcceptInventory(generation, matched)) { RetryAfter(1); return; }
            SetReadiness(Assess(snapshot));
        _baseline.Seed(matched.Keys);
            _baseline.Accept(_fences.SelectMany(f => f.Icons).Select(i => i.StableId));
            var metricsChanged = Metrics != snapshot.Metrics;
            Metrics = snapshot.Metrics; _host.IconMetrics = Metrics;
            _matched = matched;
            _host.SetIcons(_matched);
            var count = matched.Count + ConcealedIds().Count(id => !matched.ContainsKey(id));
            if (_host.ConfigureLayout(_fences.Count, count) || metricsChanged) LayoutChanged?.Invoke();
            if (_host.CapacityExceeded)
                SetStatus(Texts.T("Превышен лимит прокрутки. Группы развёрнуты по высоте содержимого."));
            ClampScrollOffsets();
            SyncShellHook(repaint: republish);
            var available = Enabled && _host.PresentationConnected && snapshot.CanPosition && snapshot.Error is null;
            if (!_initialized || available && !_positioningAvailable)
            {
                _initialized = true; _positioningAvailable = available;
                if (available) { _monitors = _host.GetMonitorAreas(); QueueAll(); }
                return;
            }
            _positioningAvailable = available;
            // Polling observes Explorer, but must never infer a partial drop from individual bounds.
            _host.EnsureStacking(); ClampScrollOffsets(); CompleteGesture(sequence);
            if (available && _operation is { Phase: RecoveryPhase.Applied } && !Busy())
                CompleteRecovery(IconPlacement.ReturnPositions(_fences), snapshot);
            if (available && !Busy() && _recovery.Count != 0)
            {
                var assigned = _fences.SelectMany(f => f.Icons).Select(i => i.StableId).ToHashSet(FenceIconLayout.IdentityComparer);
                var stranded = _recovery.Where(t => !assigned.Contains(t.StableId) &&
                    _matched.TryGetValue(t.StableId, out var item) && !OnMonitors(item)).ToArray();
                if (IconPlacement.SafeReturns(stranded, snapshot, _monitors).Length != 0)
                {
                    QueueAll();
                    return;
                }
            }
            if (available) await ReparkStrandedAsync(snapshot);
            if (available) RepairExpandedDrift();
            if (available && !Busy() && _host.TakeExternalDrop() is { } external &&
            FenceIconLayout.DropTarget(_fences, external.Point, _host.GetScale) is not null)
        {
            var newItems = snapshot.Icons.Where(i => _baseline.Pending(i.StableId)).ToArray();
            if (ConfirmedExternal(external, newItems) && !external.DraggedIds.Any(id => _renames.Values.Contains(id, FenceIconLayout.IdentityComparer)))
            {
                await ReconcileDropAsync(external);
                return;
            }
            SetStatus(Texts.T("Для добавления перетащите значок с рабочего стола в группу."));
        }
        if (available) await AutoSortNewItemsAsync(snapshot);
            if (available) await SettleConcealmentAsync();
            if (available) await ReconcileMembershipAsync(snapshot);
        }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            SetReadiness(DesktopReadiness.Unavailable);
            _host.Trace.Mark("Reconciliation.failure");
            _logger.LogWarning(exception, "Desktop icon reconciliation failed; durable assignment was not advanced");
            SetStatus("Desktop icons: " + exception.Message);
            if (_explorerGesture.Phase == ExplorerGesturePhase.PostDropReconciliation) CompleteGesture(sequence);
        }
        finally
        {
            _observationRead?.Dispose(); _observationRead = null;
            if (_state != CoordinatorState.Stopping) _state = CoordinatorState.Idle;
            if (_pending is not null && _state == CoordinatorState.Idle && !_disposed) RunObserved(MoveLatestAsync(), nameof(MoveLatestAsync));
            else if (_retryDropRepair)
            {
                // A failed drop repair leaves Explorer's reflowed items visible; re-observe now (the ordinary
                // path re-parks stranded items) rather than at the slow safety poll.
                _retryDropRepair = false; RequestObservation(DispatcherPriority.Input);
            }
            else if (_requested) RequestObservation(_explorerGesture.Phase == ExplorerGesturePhase.PostDropReconciliation
                ? DispatcherPriority.Input : DispatcherPriority.Background);
        }
    }
    private bool _retryDropRepair;
    private bool ExplorerBusy() => _explorerGesture.InProgress || _host.HasExplorerGesture || _host.IsLeftButtonDown || _host.IsExplorerDragging;
    private async Task ReconcileMembershipAsync(DesktopIconSnapshot snapshot)
    {
        // ApplySnapshot just refreshed _matched from this snapshot; reuse it without re-hashing every icon.
        var present = _matched;
        // Items this application hid are absent from the view by design, not removed from the desktop.
        var concealed = ConcealedIds();
        var missing = _fences.SelectMany(f => f.Icons).Select(i => i.StableId).Where(id => !present.ContainsKey(id) && !concealed.Contains(id))
            .ToHashSet(FenceIconLayout.IdentityComparer);
        var confirmed = missing.Intersect(_previousMissing, FenceIconLayout.IdentityComparer).ToHashSet(FenceIconLayout.IdentityComparer);
        _removed.RemoveWhere(present.ContainsKey); // A restored item invalidates an earlier DELETE, even before the first missing read.
        // A Shell removal event or a confirmed missing filesystem item is required, even after two complete reads.
        var removed = _removed.ToHashSet(FenceIconLayout.IdentityComparer);
        if (confirmed.Count != 0)
            confirmed = await Task.Run(() => confirmed.Where(id => removed.Contains(id) || DesktopIconService.IsConfirmedMissingFile(id))
                .ToHashSet(FenceIconLayout.IdentityComparer), _shutdown.Token);
        if (Busy()) return;
        _previousMissing = missing;
        // A removal needs a second complete read; do not wait for the slow safety poll.
        if (missing.Count > confirmed.Count) RetryAfter(++_missingFailures);
        else _missingFailures = 0;
        if (confirmed.Count == 0 && _renames.Count == 0) return;
        var source = _fences.ToArray(); var revision = _revision; var sequence = _explorerGesture.Sequence;
        var allowScroll = _host.CanClip;
        var offsets = new Dictionary<Guid, double>(_scrollOffsets);
        var scales = source.ToDictionary(f => f.Id, _host.GetScale);
        var monitors = _monitors.ToArray(); var renames = new Dictionary<string, string>(_renames, FenceIconLayout.IdentityComparer);
        IReadOnlyList<Fence> changed = FenceIconLayout.ReconcileMembership(source, snapshot, confirmed, renames, f => scales[f.Id], allowScroll);
        if (SameState(source, changed))
        {
            foreach (var id in renames.Keys.Where(id => present.ContainsKey(id) || _previousMissing.Contains(id) && confirmed.Contains(id)))
                _renames.Remove(id);
            return;
        }
        _state = CoordinatorState.ApplyingLayout;
        try
        {
            var positioned = await _transaction.ApplyPlannedAsync(final =>
            {
                changed = FenceIconLayout.ReconcileMembership(source, final, confirmed, renames, f => scales[f.Id], allowScroll);
                return FenceIconLayout.ChangedTargets(IconPlacement.ChangedFenceTargets(source, changed, monitors, final.Metrics, offsets, scales), final.Icons);
            }, verified =>
            {
                if (Busy() || _revision != revision || _explorerGesture.Sequence != sequence) return Task.FromResult(false);
                return Task.FromResult(SameState(source, changed) || _commit(changed));
            }, _shutdown.Token, prepare: basis => PrepareRecovery(IconPlacement.ReturnPositions(changed), basis),
                applied: MarkApplied, finalize: verified => CompleteRecovery(IconPlacement.ReturnPositions(changed), verified, confirmed),
                canRollback: () => CanRollback(sequence, revision));
            ApplySnapshot(positioned);
            var assigned = _fences.SelectMany(f => f.Icons).Select(i => i.StableId).ToHashSet(FenceIconLayout.IdentityComparer);
            foreach (var alias in renames.Keys.Where(id => !assigned.Contains(id) || _matched.ContainsKey(id))) _renames.Remove(alias);
            _baseline.Accept(assigned);
            _removed.RemoveWhere(id => !assigned.Contains(id));
            _logger.LogInformation("Explorer membership reconciled: ConfirmedMissing={Missing}; RenamePairs={Renamed}; Assigned={Assigned}",
                confirmed.Count, renames.Count, assigned.Count);
        }
        finally { if (_state == CoordinatorState.ApplyingLayout) _state = CoordinatorState.Observing; }
    }
    private bool ExplorerPositioningBusy() => _host.HasExplorerGesture ||
        _explorerGesture.BlocksFencePresentation(InteractionActive || _host.HasActiveInteraction, _host.IsExplorerDragging);
    private bool Busy() => _disposed || InteractionActive || _host.HasActiveInteraction || ExplorerBusy();
    private bool CanRollback(long sequence, long revision) =>
        !IsStopping && !Busy() && _revision == revision && _explorerGesture.Sequence == sequence;

    private void CompleteGesture(long sequence)
    {
        var wasDrop = _explorerGesture.Drop is not null;
        if (!_explorerGesture.TryComplete(sequence)) return;
        _host.Trace.Complete(wasDrop ? "drop" : "selection/click/cancel");
        _selectionRead = null; _beforeExplorerDrag = [];
        if (_layoutDeferred) { _layoutDeferred = false; QueueAll(); }
        GestureSettled?.Invoke();
    }
    private static string IdentityHash(string identity) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity.ToUpperInvariant())))[..12];
    public double GetScrollOffset(Guid fenceId) => _scrollOffsets.TryGetValue(fenceId, out var offset) ? offset : 0;
    public bool ScrollFence(Guid fenceId, int wheelDelta, Action? present = null)
    {
        if (_disposed || !_host.CanClip || !_host.InventoryValid || !_initialized || !_positioningAvailable || !Enabled) return false;
        var fence = _fences.FirstOrDefault(f => f.Id == fenceId);
        if (fence is null || fence.IsCollapsed || fence.IsSearch || fence.Icons.IsEmpty) return false;
        var scale = _host.GetScale(fence);
        var current = GetScrollOffset(fenceId);
        var next = FenceScrollGeometry.ApplyWheel(current, wheelDelta, fence, Metrics, scale);
        if (next == current) return false;
        if (next == 0) _scrollOffsets.Remove(fenceId); else _scrollOffsets[fenceId] = next;
        if (Math.Round(next) == Math.Round(current)) return false;
        var batch = new MoveBatch(fence.Icons.Length) { Present = present, Preview = (fence, scale) };
        foreach (var assignment in fence.Icons)
        {
            if (!_matched.ContainsKey(assignment.StableId)) continue;
            batch.Add(new(assignment.StableId, IconPlacement.Normal(fence, assignment, next)));
        }
        Enqueue(batch);
        return true;
    }
    private void ClampScrollOffsets()
    {
        if (_scrollOffsets.Count == 0) return;
        foreach (var id in _scrollOffsets.Keys.ToArray())
        {
            var fence = _fences.FirstOrDefault(f => f.Id == id);
            if (fence is null || fence.IsCollapsed || !_host.CanClip) { _scrollOffsets.Remove(id); continue; }
            var clamped = FenceScrollGeometry.Clamp(_scrollOffsets[id], fence, Metrics, _host.GetScale(fence));
            if (clamped <= 0) _scrollOffsets.Remove(id); else _scrollOffsets[id] = clamped;
        }
    }
    internal void SyncShellHook((Guid Id, double Height)? animatedHeight = null, bool repaint = false,
        IReadOnlyList<Fence>? proposed = null, (Fence Fence, double Scale)? preview = null)
    {
        if (_host.ShellHookAttached) _host.PublishFrame(proposed ?? _fences, _matched, animatedHeight, null, repaint, preview);
    }
    private void ApplySnapshot(DesktopIconSnapshot snapshot)
    {
        _matched = FenceIconLayout.Match(snapshot.Icons);
        _host.SetIcons(_matched); _host.EnsureStacking();
        ClampScrollOffsets();
        SyncShellHook();
    }
    public void Preview(Fence fence, bool resize, double scale, Action? present = null)
    {
        if (_disposed) return;
        if (!_initialized || !Enabled || !_positioningAvailable || fence.Icons.IsEmpty)
        { present?.Invoke(); _host.FlushDamage(); return; }
        if (fence.IsCollapsed) { present?.Invoke(); _host.FlushDamage(); return; }
        var scroll = _host.CanClip ? FenceScrollGeometry.Clamp(GetScrollOffset(fence.Id), fence, Metrics, scale) : 0;
        var batch = new MoveBatch(fence.Icons.Length) { Present = present, Preview = (fence, scale) };
        for (var i = 0; i < fence.Icons.Length; i++)
        {
            var assignment = fence.Icons[i];
            if (!_matched.ContainsKey(assignment.StableId)) continue;
            var offset = resize ? FenceIconLayout.GridOffset(i, fence.Width, Metrics, scale) : new DesktopPoint(assignment.OffsetX, assignment.OffsetY);
            batch.Add(new(assignment.StableId, new(fence.X + offset.X, fence.Y + offset.Y - scroll)));
        }
        Enqueue(batch);
    }
    public Task WaitForPresentationAsync() => _idle?.Task ?? Task.CompletedTask;
    public async Task PresentTransitionAsync(Fence fence, Action present)
    {
        if (fence.Icons.IsEmpty) { present(); _host.FlushDamage(); LastPresentationAt = Stopwatch.GetTimestamp(); return; }
        if (!_initialized || !_positioningAvailable) throw new InvalidOperationException("Explorer icon positioning is not ready.");
        await WaitForPresentationAsync();
        if (!fence.IsCollapsed && ConcealedIds().Overlaps(fence.Icons.Select(i => i.StableId)))
        {
            await RevealGroupAsync(fence);
            var revealed = await _icons.ReadAsync(_shutdown.Token);
            if (revealed.Connected && revealed.Error is null) ApplySnapshot(revealed);
        }
        // Return positions are armed during startup/assignment/end-of-gesture, never written on the collapse visual path.
        if (fence.IsCollapsed && fence.Icons.Any(i => !_recovery.Any(r => FenceIconLayout.IdentityComparer.Equals(r.StableId, i.StableId))))
            throw new InvalidOperationException("Icon recovery must be armed before collapse.");
        var proposed = _fences.Select(f => f.Id == fence.Id ? fence : f).ToArray();
        var targets = IconPlacement.Targets(proposed, _monitors, Metrics, fence.Id, _scrollOffsets).Where(t => _matched.ContainsKey(t.StableId)).ToArray();
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var batch = new MoveBatch(Math.Max(1, targets.Length)) { Present = present, Completion = completion, Proposed = proposed };
        foreach (var target in targets) batch.Add(target);
        Enqueue(batch); await completion.Task;
        RequestObservation(); // settles the Hidden attribute layer for the new state
    }
    public async Task VerifyTransitionAsync(Fence fence)
    {
        if (fence.Icons.IsEmpty) return;
        var proposed = _fences.Select(f => f.Id == fence.Id ? fence : f).ToArray();
        var snapshot = _icons is IDesktopIconAnimationPositioner positioner
            ? await positioner.ReadAnimationItemsAsync(fence.Icons.Select(i => i.StableId)
                .ToHashSet(FenceIconLayout.IdentityComparer), _shutdown.Token)
            : await _icons.ReadAsync(_shutdown.Token);
        var present = FenceIconLayout.Match(snapshot.Icons);
        // Only this group's items that Explorer currently shows: items of other groups (or this one) may be
        // hidden by the attribute layer meanwhile, which is not a failed transition.
        var targets = IconPlacement.Targets(proposed, _monitors, Metrics, fence.Id, _scrollOffsets).Where(t => present.ContainsKey(t.StableId)).ToArray();
        if (IconPlacement.AtTargets(snapshot, targets)) return;
        // Items that Explorer re-added late (after a reveal) are placed once; only a second miss rolls the
        // transition back. Rolling back for a lagging item looked like "opens and closes again" on hover.
        var late = FenceIconLayout.ChangedTargets(targets, snapshot.Icons);
        _host.Trace.Mark("Verify.correct", late.Count);
        ApplySnapshot(await _transaction.PositionVerifiedAsync(late, _shutdown.Token));
    }
    public void ArmRecovery()
    {
        LoadRecovery();
        WriteRecovery(IconPlacement.ReturnPositions(_fences).Concat(_recovery)
            .DistinctBy(t => t.StableId, FenceIconLayout.IdentityComparer).ToArray());
    }
    private void QueueAll()
    {
        if (!Enabled || !_positioningAvailable || _disposed) return;
        if (ExplorerPositioningBusy()) { _layoutDeferred = true; return; }
        try
        {
            LoadRecovery(); _monitors = _host.GetMonitorAreas();
            var targets = IconPlacement.Targets(_fences, _monitors, Metrics, scrollOffsets: _scrollOffsets);
            var ids = targets.Select(t => t.StableId).ToHashSet(FenceIconLayout.IdentityComparer);
            var orphaned = IconPlacement.SafeReturns(_recovery.Where(t => !ids.Contains(t.StableId)).ToArray(),
                new(true, true, _matched.Values.ToArray(), Metrics), _monitors);
            if (orphaned.Length > 0)
                WriteRecovery(orphaned.Concat(_recovery).DistinctBy(t => t.StableId, FenceIconLayout.IdentityComparer).ToArray());
            var batch = new MoveBatch(Math.Max(1, targets.Count + orphaned.Length)) { Recovery = IconPlacement.ReturnPositions(_fences), Verified = true };
            foreach (var target in FenceIconLayout.ChangedTargets(targets.Concat(orphaned).ToArray(), _matched.Values.ToArray())) batch.Add(target);
            Enqueue(batch);
        }
        catch (Exception error) { _logger.LogWarning(error, "Could not prepare desktop icon restoration"); SetStatus("Desktop icons: " + error.Message); }
    }
    private void LoadRecovery()
    {
        if (_recoveryLoaded) return;
        try { _recovery = _recoveryStore?.Load() ?? []; }
        catch { JournalFailed(); throw; }
        _journalFailed = false;
        _armedIds = _recovery.Select(t => t.StableId).ToHashSet(FenceIconLayout.IdentityComparer);
        _recoveryLoaded = true;
    }
    private IconRecoveryJournal? _operation;
    private HashSet<string> _armedIds = new(FenceIconLayout.IdentityComparer);

    private void PrepareRecovery(IReadOnlyList<DesktopIconTarget> next, DesktopIconSnapshot? basis = null)
    {
        if (IsStopping || _disposed) throw new OperationCanceledException();
        LoadRecovery();
        if (next.Count != 0 && _recoveryStore is null) throw new InvalidOperationException("A recovery journal is required before parking real icons.");
        if (_operation is null && _recovery.SequenceEqual(next)) return; // already armed, e.g. ordinary parking repair
        var present = basis is null ? _matched : FenceIconLayout.Match(basis.Icons);
        var before = next.Where(t => present.ContainsKey(t.StableId))
            .Select(t => new DesktopIconTarget(t.StableId, present[t.StableId].Position)).ToArray();
        // Keep earlier debt. For a new assignment use its actual visible pre-move position until commit.
        var pending = _recovery.Concat(before.Where(t => OnMonitors(present[t.StableId]))).Concat(next)
            .DistinctBy(t => t.StableId, FenceIconLayout.IdentityComparer).ToArray();
        var operation = new IconRecoveryJournal(2, Guid.NewGuid(), RecoveryPhase.Prepared, pending, before, next);
        SaveJournal(operation);
        _operation = operation;
        _recovery = pending;
        _armedIds = pending.Select(t => t.StableId).ToHashSet(FenceIconLayout.IdentityComparer);
    }

    private void MarkApplied()
    {
        if (IsStopping || _disposed) throw new OperationCanceledException();
        if (_operation is not null)
        {
            _operation = _operation with { Phase = RecoveryPhase.Applied };
            _recoveryStore!.SaveJournal(_operation);
        }
    }

    private void CompleteRecovery(IReadOnlyList<DesktopIconTarget> next, DesktopIconSnapshot verified,
        IReadOnlySet<string>? deleted = null, IReadOnlyList<string>? released = null)
    {
        if (IsStopping || _disposed) return;
        var hidden = ConcealedIds();
        var present = FenceIconLayout.Match(verified.Icons);
        var retained = IconPlacement.Unresolved(_recovery, verified, _monitors, hidden)
            .Where(t => hidden.Contains(t.StableId) ||
                (!(deleted?.Contains(t.StableId) == true && !present.ContainsKey(t.StableId)) &&
                 !(released?.Contains(t.StableId, FenceIconLayout.IdentityComparer) == true &&
                   present.TryGetValue(t.StableId, out var item) && OnMonitors(item))));
        try { WriteRecovery(next.Concat(retained).DistinctBy(t => t.StableId, FenceIconLayout.IdentityComparer).ToArray()); }
        catch (Exception error)
        {
            _logger.LogError(error, "Committed layout retained its recovery plan; finalization will be retried");
            SetStatus("Desktop icons: " + error.Message);
        }
    }

    private void JournalFailed()
    {
        _journalFailed = true;
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SaveJournal(IconRecoveryJournal journal)
    {
        try { _recoveryStore?.SaveJournal(journal); }
        catch { JournalFailed(); throw; }
        if (!_journalFailed) return;
        _journalFailed = false;
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private void WriteRecovery(IReadOnlyList<DesktopIconTarget> next)
    {
        LoadRecovery();
        if (_operation is null && _recovery.SequenceEqual(next)) return;
        if (_recoveryStore is null && next.Count != 0) throw new InvalidOperationException("Missing recovery journal.");
        SaveJournal(new(2, _operation?.OperationId ?? Guid.NewGuid(), RecoveryPhase.Committed, next, [], next));
        _recovery = next;
        _armedIds = next.Select(t => t.StableId).ToHashSet(FenceIconLayout.IdentityComparer);
        _operation = null;
    }
    private void Enqueue(MoveBatch batch)
    {
        if (_disposed) { batch.Completion?.TrySetCanceled(); batch.Dispose(); return; }
        batch.Revision = _revision;
        if (batch.Count == 0 && !batch.Verified)
        {
            try
            {
                SyncShellHook(proposed: batch.Proposed, preview: batch.Preview);
                batch.Present?.Invoke(); _host.FlushDamage(); LastPresentationAt = Stopwatch.GetTimestamp();
                batch.Completion?.TrySetResult();
            }
            catch (Exception e) when (batch.Completion is not null) { batch.Completion.TrySetException(e); }
            finally { batch.Dispose(); }
            return;
        }
        if (_idle is null || _idle.Task.IsCompleted) _idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending?.Completion?.TrySetCanceled(); _pending?.Dispose(); _pending = batch;
        if (_state == CoordinatorState.Idle) RunObserved(MoveLatestAsync(), nameof(MoveLatestAsync));
    }
    private async Task MoveLatestAsync()
    {
        if (_state != CoordinatorState.Idle) return;
        _state = CoordinatorState.Moving;
        try
        {
            while (_pending is not null && !_disposed)
            {
                if (ExplorerPositioningBusy()) { _releaseTimer.Start(); return; }
                var batch = _pending; _pending = null;
                try
                {
                    if (!batch.Verified)
                    {
                        if (batch.Revision != _revision) continue;
                        SyncShellHook(proposed: batch.Proposed, preview: batch.Preview);
                    }
                    _host.SetIconTargets(batch);
                    var positionStart = Stopwatch.GetTimestamp();
                    if (batch.Verified)
                    {
                        PrepareRecovery(batch.Recovery!);
                        var verified = await _transaction.PositionVerifiedAsync(batch, _shutdown.Token);
                        if (_disposed || IsStopping) return;
                        MarkApplied();
                        CompleteRecovery(batch.Recovery!, verified);
                        ApplySnapshot(verified);
                        _requested = true; // settle the Hidden attribute layer for the restored layout
                    }
                    else
                    {
                        foreach (var target in batch)
                            if (!_armedIds.Contains(target.StableId))
                                throw new InvalidOperationException("Icon move has no recovery record.");
                        await _icons.PositionAsync(batch, _shutdown.Token);
                        if (_disposed || IsStopping) return;
                        foreach (var target in batch)
                        {
                            if (!_matched.TryGetValue(target.StableId, out var old)) continue;
                            var deltaX = target.Position.X - old.Position.X; var deltaY = target.Position.Y - old.Position.Y;
                            var updated = old with { Position = target.Position, Bounds = old.Bounds with { X = old.Bounds.X + deltaX, Y = old.Bounds.Y + deltaY } };
                            _matched[target.StableId] = updated;
                        }
                        if (_revision != batch.Revision) continue;
                        _host.EnsureStacking();
                        SyncShellHook(proposed: batch.Proposed, preview: batch.Preview);
                    }
                    _host.ReconcileExplorerPresentation();
                    var iconTime = Stopwatch.GetElapsedTime(positionStart).TotalMilliseconds;
                    batch.Present?.Invoke(); _host.FlushDamage();
                    LastPresentationAt = Stopwatch.GetTimestamp();
                    if (batch.Present is not null) FramePresented?.Invoke(batch.RequestedAt, iconTime);
                    batch.Completion?.TrySetResult();
                    _lastMoveError = null;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception error) { batch.Completion?.TrySetException(error); throw; }
                finally { batch.Dispose(); }
            }
        }
        catch (OperationCanceledException error)
        {
            if (_pending is null) _idle?.TrySetCanceled(error.CancellationToken);
            else _releaseTimer.Start();
        }
        catch (Exception exception)
        {
            if (_lastMoveError != exception.Message) _logger.LogWarning(exception, "Could not position desktop icons; recovery journal retained");
            _lastMoveError = exception.Message; SetStatus("Desktop icons: " + exception.Message);
            _idle?.TrySetException(exception); _pending?.Completion?.TrySetException(exception);
            _pending?.Dispose(); _pending = null; _initialized = false;
        }
        finally { if (_state == CoordinatorState.Moving) _state = CoordinatorState.Idle; if (_pending is null) _idle?.TrySetResult(); if (_requested) RequestObservation(); }
    }
    private static bool SameState(IReadOnlyList<Fence> left, IReadOnlyList<Fence> right)
    {
        if (left.Count != right.Count) return false;
        for (var i = 0; i < left.Count; i++)
        {
            var a = left[i]; var b = right[i];
            if (a.Id != b.Id || a.Name != b.Name || a.X != b.X || a.Y != b.Y || a.Width != b.Width || a.Height != b.Height ||
                a.IsCollapsed != b.IsCollapsed || !a.Icons.SequenceEqual(b.Icons)) return false;
        }
        return true;
    }
    private void SetStatus(string status) { if (status == Status) return; Status = status; StatusChanged?.Invoke(this, EventArgs.Empty); }
    private bool _exitRevealIncomplete;
    public bool RecoveryPending => _exitRevealIncomplete || _concealment?.HasPendingRecovery == true || _recovery.Count != 0;

    public async Task PrepareExitAsync()
    {
        var started = Stopwatch.GetTimestamp();
        while (_state != CoordinatorState.Idle || _pending is not null || _scheduled is not null || ExplorerBusy())
        {
            if (Stopwatch.GetElapsedTime(started) > TimeSpan.FromSeconds(10))
                throw new InvalidOperationException(Texts.T("Дождитесь завершения перемещения значков и повторите выход."));
            await Task.Delay(20);
        }
        _state = CoordinatorState.Stopping; _timer.Stop(); _releaseTimer.Stop();
        try
        {
            _exitRevealIncomplete = false;
            LoadRecovery();
            var returns = _recovery.Concat(IconPlacement.ReturnPositions(_fences))
                .GroupBy(t => t.StableId, FenceIconLayout.IdentityComparer).Select(g => g.Last()).ToArray();
            WriteRecovery(returns);
            if (_concealment is not null && _concealment.Concealed.Count != 0)
            {
                // Every item this application hid is shown again before exit, directly at its return position.
                var positions = returns.ToDictionary(t => t.StableId, t => t.Position, FenceIconLayout.IdentityComparer);
                try
                {
                    await _concealment.RevealAsync(_concealment.Concealed
                        .Select(id => (id, positions.TryGetValue(id, out var p) ? (DesktopPoint?)p : null)).ToArray());
                }
                catch (IncompleteRevealException e)
                {
                    _exitRevealIncomplete = true;
                    _logger.LogWarning("Exit reveal incomplete. Requested={Requested}, restored={Restored}, verified={Verified}",
                        e.Requested, e.AttributesRestored, e.PositionVerified);
                }
            }
            if (returns.Length == 0) return;
            var snapshot = await _icons.ReadAsync();
            if (!snapshot.Connected || !snapshot.CanPosition || snapshot.Error is not null)
            {
                _logger.LogWarning("Complete Shell inventory unavailable on exit; return journal retained");
                return;
            }
            var areas = _icons is DesktopIconService ? Win32DesktopHost.EnumerateMonitorAreas() : _monitors;
            var destinations = IconPlacement.SafeReturns(returns, snapshot, areas);
            returns = destinations.Concat(returns).DistinctBy(t => t.StableId, FenceIconLayout.IdentityComparer).ToArray();
            WriteRecovery(returns);
            var targets = FenceIconLayout.ChangedTargets(destinations, snapshot.Icons);
            var verified = await _transaction.PositionVerifiedAsync(targets, drop: true);
            WriteRecovery(IconPlacement.Unresolved(returns, verified, _icons is DesktopIconService ? Win32DesktopHost.EnumerateMonitorAreas() : areas, ConcealedIds()));
            _logger.LogInformation("Exit recovery: {Pending} positions pending", _recovery.Count);
        }
        catch
        {
            _state = CoordinatorState.Idle; _timer.Start(); RequestObservation();
            throw;
        }
    }
    public void RestoreForSessionEnding()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        RestoreForSessionEnding(deadline.Token);
    }
    internal void RestoreForSessionEnding(CancellationToken deadline)
    {
        if (_disposed) return;
        _state = CoordinatorState.Stopping;
        _timer.Stop(); _releaseTimer.Stop(); _followUp.Stop();
        _observationRead?.Cancel();
        var fences = _fences;
        var recovery = _recoveryLoaded ? _recovery : null;
        var native = _icons as DesktopIconService;
        try
        {
            // The pre-move journals stay armed. No late continuation writes after the desktop lease is released.
            var task = Task.Run(async () =>
            {
                if (native is not null) await native.RestoreForLogoffAsync(deadline);
                deadline.ThrowIfCancellationRequested();
                var returns = (recovery ?? _recoveryStore?.Load() ?? []).Concat(IconPlacement.ReturnPositions(fences))
                    .GroupBy(t => t.StableId, FenceIconLayout.IdentityComparer).Select(g => g.Last()).ToArray();
                if (returns.Length == 0) return;
                var snapshot = await _icons.ReadAsync(deadline);
                if (!snapshot.Connected || !snapshot.CanPosition || snapshot.Error is not null) return;
                var monitors = native is null ? _monitors : Win32DesktopHost.EnumerateMonitorAreas();
                var destinations = IconPlacement.SafeReturns(returns, snapshot, monitors, deadline);
                var targets = FenceIconLayout.ChangedTargets(destinations, snapshot.Icons);
                if (targets.Count != 0) await _icons.PositionAsync(targets, deadline);
            }, deadline);
            task.Wait(deadline);
        }
        catch (Exception error) { _logger.LogWarning(error, "Session recovery incomplete. Journals retained"); }
        finally { native?.StopForLogoff(); }
    }
    public void Dispose()
    {
        if (_disposed) return; _disposed = true;
        _host.IconPositionsChanged -= OnExplorerChanged;
        _host.IconRenamed -= OnIconRenamed;
        _host.IconRemoved -= OnIconRemoved;
        _host.ExplorerPointer -= OnExplorerPointer;
        _host.EnvironmentChanged -= OnHostEnvironmentChanged;
        _timer.Stop(); _timer.Tick -= OnTick; _releaseTimer.Stop(); _releaseTimer.Tick -= OnReleaseTick;
        _followUp.Stop();
        _explorerGesture.Reset(); _selectionRead = null;
        _shutdown.Cancel(); _pending?.Completion?.TrySetCanceled(); _pending?.Dispose(); _pending = null;
        _shutdown.Dispose();
        _idle?.TrySetCanceled();
        // Parking survives restarts; parked-icons.json allows explicit recovery without the app.
    }
    internal sealed class MoveBatch : IReadOnlyList<DesktopIconTarget>, IDisposable
    {
        private DesktopIconTarget[] _items;
        public long Revision { get; set; }
        public (Fence Fence, double Scale)? Preview { get; init; }
        public IReadOnlyList<Fence>? Proposed { get; init; }
        public bool Verified { get; init; }
        public IReadOnlyList<DesktopIconTarget>? Recovery { get; init; }
        public Action? Present { get; init; }
        public TaskCompletionSource? Completion { get; init; }
        public long RequestedAt { get; } = Stopwatch.GetTimestamp();
        public int Count { get; private set; }
        public MoveBatch(int capacity) => _items = ArrayPool<DesktopIconTarget>.Shared.Rent(capacity);
        public DesktopIconTarget this[int index] => index >= 0 && index < Count ? _items[index] : throw new ArgumentOutOfRangeException(nameof(index));
        public void Add(DesktopIconTarget item) => _items[Count++] = item;
        public IEnumerator<DesktopIconTarget> GetEnumerator() { for (var i = 0; i < Count; i++) yield return _items[i]; }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        public void Dispose() { Completion?.TrySetCanceled(); ArrayPool<DesktopIconTarget>.Shared.Return(_items, clearArray: true); _items = []; Count = 0; }
    }
}
