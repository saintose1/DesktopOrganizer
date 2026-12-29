using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace DesktopOrganizer.Infrastructure.Interop;

[SupportedOSPlatform("windows")]
internal static class ProfileActivation
{
    private const PipeOptions Options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;
    private static readonly int Session = CurrentSession();
    private static int CurrentSession()
    {
        using var process = Process.GetCurrentProcess();
        return process.SessionId;
    }
    internal static string Name(string storageKey, bool isolated) =>
        $"DesktopOrganizer.Show.v1.{Session}.{(isolated ? "UI" : "Desktop")}.{storageKey}";

    // One byte in either direction. No paths, command lines or arbitrary window handles cross this endpoint.
    internal static async Task ListenAsync(string name, Func<CancellationToken, Task<bool>> show, CancellationToken stop)
    {
        using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, Options);
        var command = new byte[1];
        while (!stop.IsCancellationRequested)
        {
            await pipe.WaitForConnectionAsync(stop).ConfigureAwait(false);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            try
            {
                if (!GetNamedPipeClientSessionId(pipe.SafePipeHandle, out var session) || session != Session ||
                    await pipe.ReadAsync(command, timeout.Token).ConfigureAwait(false) != 1 || command[0] != 1) continue;
                command[0] = await show(timeout.Token).ConfigureAwait(false) ? (byte)1 : (byte)0;
                await pipe.WriteAsync(command, timeout.Token).ConfigureAwait(false);
                // Disconnect discards unread bytes. Let the client consume the answer and close first.
                await pipe.ReadAsync(command, timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested) { }
            catch (IOException) { } // The requesting process may already be gone.
            finally { pipe.Disconnect(); }
        }
    }

    internal static async Task<bool> RequestAsync(string name, int timeoutMilliseconds = 2500)
    {
        using var deadline = new CancellationTokenSource(timeoutMilliseconds);
        try
        {
            using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, Options, TokenImpersonationLevel.Identification);
            await pipe.ConnectAsync(deadline.Token).ConfigureAwait(false);
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var pid)) return false;
            using var server = Process.GetProcessById((int)pid);
            if (server.SessionId != Session) return false;
            // Windows can deny foreground transfer. Still let the owner restore its window.
            if (Path.GetFileName(Environment.ProcessPath) == "DesktopOrganizer.App.exe" &&
                string.Equals(server.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
                AllowSetForegroundWindow(pid);
            byte[] command = [1];
            await pipe.WriteAsync(command, deadline.Token).ConfigureAwait(false);
            return await pipe.ReadAsync(command, deadline.Token).ConfigureAwait(false) == 1 && command[0] == 1;
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or UnauthorizedAccessException or
            InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception) { return false; }
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetNamedPipeClientSessionId(SafePipeHandle pipe, out uint session);
    [DllImport("kernel32.dll")]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint pid);
    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(uint processId);
}
