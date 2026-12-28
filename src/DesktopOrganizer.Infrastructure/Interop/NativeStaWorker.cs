using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace DesktopOrganizer.Infrastructure.Interop;

[SupportedOSPlatform("windows")]
internal sealed class NativeStaWorker : IDisposable
{
    private sealed record Work(Action Execute, Action Cancel);
    private readonly LinkedList<Work> _queue = [];
    private readonly AutoResetEvent _signal = new(false);
    private readonly Thread _thread;
    private readonly Lock _gate = new();
    private LinkedListNode<Work>? _selection;
    private bool _stopped;
    private long _started;
    internal TimeSpan RunningTime => Interlocked.Read(ref _started) is var start && start != 0
        ? Stopwatch.GetElapsedTime(start) : TimeSpan.Zero;

    public NativeStaWorker(Action cleanup)
    {
        _thread = new Thread(() =>
        {
            try { Consume(); }
            finally
            {
                Stop();
                try { cleanup(); }
                finally { _signal.Dispose(); }
            }
        }) { Name = "DesktopOrganizer Shell STA", IsBackground = true };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    private void Consume()
    {
        // Dispatch messages between jobs only. A nested COM call cannot dequeue another mutation.
        var signal = _signal.SafeWaitHandle.DangerousGetHandle();
        while (true)
        {
            for (var i = 0; i < 32 && PeekMessageW(out var msg, 0, 0, 0, 1); i++)
            {
                if (msg.Id == 0x12) return;
                TranslateMessage(ref msg);
                DispatchMessageW(ref msg);
            }
            Work? work;
            lock (_gate)
            {
                if (_stopped) return;
                var node = _queue.First;
                work = node?.Value;
                if (node == _selection) _selection = null;
                if (node is not null) _queue.RemoveFirst();
            }
            if (work is null)
            {
                if (MsgWaitForMultipleObjectsEx(1, ref signal, uint.MaxValue, 0x04FF, 4) == uint.MaxValue) return;
                continue;
            }
            Interlocked.Exchange(ref _started, Stopwatch.GetTimestamp());
            try { work.Execute(); }
            finally { Interlocked.Exchange(ref _started, 0); }
        }
    }

    public Task<T> Run<T>(Func<T> action, CancellationToken cancellationToken = default, bool selection = false)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Cancel() => completion.TrySetCanceled(cancellationToken);
        var work = new Work(() =>
        {
            if (cancellationToken.IsCancellationRequested) { Cancel(); return; }
            try { completion.TrySetResult(action()); }
            catch (OperationCanceledException e) { completion.TrySetCanceled(e.CancellationToken); }
            catch (Exception error) { completion.TrySetException(error); }
        }, Cancel);
        lock (_gate)
        {
            if (_stopped || cancellationToken.IsCancellationRequested) Cancel();
            else
            {
                if (selection)
                {
                    if (_selection is not null) { _selection.Value.Cancel(); _queue.Remove(_selection); }
                    _selection = _queue.AddLast(work);
                }
                else if (_queue.Count < (_selection is null ? 64 : 65)) _queue.AddLast(work);
                else return Task.FromException<T>(new InvalidOperationException("Shell queue is full."));
                _signal.Set();
            }
        }
        return completion.Task;
    }

    internal void Stop()
    {
        lock (_gate)
        {
            if (_stopped) return;
            _stopped = true;
            foreach (var work in _queue) work.Cancel();
            _queue.Clear();
            _selection = null;
            _signal.Set();
        }
    }

    public void Dispose()
    {
        Stop();
        // An executing call retains its buffers. Only the STA performs cleanup on actual return.
        if (Thread.CurrentThread != _thread) _thread.Join(TimeSpan.FromSeconds(2));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message { public nint Window; public uint Id; public nuint WParam; public nint LParam; public uint Time; public NativeMethods.Point Point; public uint Private; }
    [DllImport("user32.dll")] private static extern bool PeekMessageW(out Message msg, nint hwnd, uint first, uint last, uint remove);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref Message msg);
    [DllImport("user32.dll")] private static extern nint DispatchMessageW(ref Message msg);
    [DllImport("user32.dll")] private static extern uint MsgWaitForMultipleObjectsEx(uint count, ref nint handle, uint timeout, uint wakeMask, uint flags);
}
