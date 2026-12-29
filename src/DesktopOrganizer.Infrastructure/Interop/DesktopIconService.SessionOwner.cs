using System.Diagnostics;
using DesktopOrganizer.Core.Desktop;
using Microsoft.Extensions.Logging;

namespace DesktopOrganizer.Infrastructure.Interop;

public sealed partial class DesktopIconService
{
    /// <summary>Used exclusively by NativeStaWorker. Animations borrow a validated session, never its ownership.</summary>
    private sealed class SessionOwner(DesktopDiscovery discovery, ILogger logger, string? journalPath,
        ExplorerInteractionTrace? trace, Action positioned, Action redrawn) : IDisposable
    {
        private Session? _current;
        private int? _thread;
        private bool _rebind;
        internal int Failures { get; private set; }

        private void VerifyAccess()
        {
            _thread ??= Environment.CurrentManagedThreadId;
            if (_thread != Environment.CurrentManagedThreadId || Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
                throw new InvalidOperationException("Shell session requires its owning STA.");
        }

        internal bool IsCurrent(Session session)
        {
            VerifyAccess();
            return ReferenceEquals(_current, session) && discovery.Validate(session.Handles);
        }

        internal Session Acquire(bool inventory, bool animationActive)
        {
            VerifyAccess();
            if (_current != null && discovery.Validate(_current.Handles))
            {
                if (_rebind && !inventory) throw new InvalidOperationException("Shell inventory refresh required before reuse.");
                if (_rebind && !animationActive)
                {
                    _current.Rebind();
                    _rebind = false;
                    Failures = 0;
                }
                return _current;
            }

            Release();
            var handles = discovery.Find() ?? throw new InvalidOperationException("Validated desktop icon ListView unavailable.");
            var leasePath = journalPath is null ? null : Path.Combine(Path.GetDirectoryName(journalPath)!, "shell-view.json");
            using var process = Process.GetProcessById((int)handles.ProcessId);
            var started = process.StartTime.ToUniversalTime().Ticks;
            var lease = new ShellViewLease(leasePath, new(handles.ProcessId, started, handles.DefView, handles.IconList),
                prior => (prior.Process == handles.ProcessId && prior.Started != started) ||
                    ExplorerIconLayer.TargetGone((nint)prior.List, prior.Process));
            _current = new Session(handles, logger, positioned, redrawn, trace, lease, discovery);
            Failures = 0;
            _rebind = false;
            return _current;
        }

        internal void Observe(int? bindingError)
        {
            VerifyAccess();
            if (bindingError is { } hr) _rebind |= ShellViewLease.Rebind(hr, ++Failures);
            else Failures = 0;
        }

        internal DesktopIconSnapshot Failure(Exception error)
        {
            Observe(error.HResult);
            // Keep grid ownership on transient failures so a drag cannot trigger a grid reset.
            var connected = _current != null && discovery.Validate(_current.Handles);
            if (!connected) Release();
            return FailedInventory(connected, error);
        }

        private void Release()
        {
            _current?.Dispose();
            _current = null;
        }

        public void Dispose()
        {
            VerifyAccess();
            Release();
        }
    }

    internal static DesktopIconSnapshot FailedInventory(bool connected, Exception error) =>
        new(connected, false, [], IconGridMetrics.Default, error.Message)
        {
            Retryable = connected && error is not UnauthorizedAccessException
        };
}
