using Microsoft.Win32;
using System.Runtime.InteropServices;
using System.Text.Json;
using DesktopOrganizer.Core.Desktop;
using Microsoft.Extensions.Logging;

namespace DesktopOrganizer.Infrastructure.Interop;

public sealed partial class DesktopIconService
{
    private readonly string? _concealmentPath;
    private volatile HiddenEntry[] _hidden = [];
    private bool _hiddenReadFailed;
    internal string? FixtureRoot { get; init; }
    private string[] Roots => FileSystemOnly ? [FixtureRoot ?? Path.GetDirectoryName(_concealmentPath!)!] : HiddenItemsRecovery.DesktopRoots();

    public IReadOnlyCollection<string> Concealed => _hidden.Where(e => e.Applied).Select(e => e.Path).ToArray();
    public bool HasPendingRecovery => _hiddenReadFailed || _hidden.Length != 0;

    private void LoadConcealment()
    {
        if (_concealmentPath is null) return;
        try { _hidden = HiddenItemsRecovery.Read(_concealmentPath); }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _hiddenReadFailed = true;
            _logger.LogError("Cannot read hidden-items journal. Changes blocked");
        }
    }

    private void SaveConcealment(HiddenEntry[] entries)
    {
        HiddenItemsRecovery.Save(_concealmentPath!, _hidden, entries);
        _hidden = entries;
    }

    public Task<IReadOnlyList<string>> ConcealAsync(IReadOnlyList<string> ids, CancellationToken cancellationToken = default) =>
        _worker.Run<IReadOnlyList<string>>(() =>
        {
            if (_concealmentPath is null || (!FileSystemOnly && ShowsHiddenItems())) return [];
            if (_hiddenReadFailed) throw new InvalidDataException("Hidden journal is read-only.");
            var roots = Roots;
            var pending = new List<HiddenEntry>();
            foreach (var path in ids.Except(_hidden.Select(e => e.Path), FenceIconLayout.IdentityComparer))
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var file = HiddenItemFile.Open(path, roots);
                if (file is { Hidden: false }) pending.Add(new(path, Guid.NewGuid(), file.Identity, file.Attributes));
            }
            if (pending.Count == 0) return [];
            var previous = _hidden;
            SaveConcealment([.. previous, .. pending]);
            var applied = new List<HiddenEntry>();
            foreach (var entry in pending)
            {
                if (cancellationToken.IsCancellationRequested) break;
                using var file = HiddenItemFile.Open(entry.Path, roots, entry.Identity);
                if (file?.SetHidden(true) == true) applied.Add(entry.Confirm());
            }
            SaveConcealment([.. previous, .. applied]);
            var hidden = applied.Select(e => e.Path).ToArray();
            if (!FileSystemOnly)
                foreach (var folder in hidden.Select(Path.GetDirectoryName).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
                    NotifyItem(0x1000, folder);
            cancellationToken.ThrowIfCancellationRequested();
            return hidden;
        }, cancellationToken);

    // Restoration is not cancellable. Never drop an unresolved identity, including on rename or deletion.
    public Task RevealAsync(IReadOnlyList<(string Id, DesktopPoint? Position)> items, CancellationToken cancellationToken = default) =>
        _worker.Run(() =>
        {
            var positions = items.DistinctBy(i => i.Id, FenceIconLayout.IdentityComparer)
                .ToDictionary(i => i.Id, i => i.Position, FenceIconLayout.IdentityComparer);
            var mine = _hidden.Where(e => e.Applied && positions.ContainsKey(e.Path)).ToArray();
            if (mine.Length == 0) return true;
            var roots = Roots;
            var ready = new List<(string Id, DesktopPoint? Position)>();
            var restored = new HashSet<HiddenEntry>();
            foreach (var entry in mine)
            {
                try
                {
                    if (HiddenItemsRecovery.Restore(entry, roots) is not { } path) continue;
                    ready.Add((path, positions[entry.Path]));
                    restored.Add(entry);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                { /* Retain the identity for retry. */ }
            }
            if (ready.Count != 0) SaveConcealment(_hidden.Except(restored).ToArray());
            var verified = 0;
            if (!FileSystemOnly && ready.Count != 0)
            {
                try
                {
                    var session = GetSession();
                    session.Reveal(ready, CancellationToken.None);
                    var check = session.Read(CancellationToken.None);
                    if (check.Connected && check.Error is null)
                    {
                        var present = check.Icons.ToDictionary(i => i.StableId, FenceIconLayout.IdentityComparer);
                        verified = ready.Count(item => present.TryGetValue(item.Id, out var icon) &&
                            (item.Position is not { } p || (Math.Abs(p.X - icon.Position.X) <= 1 && Math.Abs(p.Y - icon.Position.Y) <= 1)));
                    }
                }
                catch (Exception)
                {
                    foreach (var item in ready) NotifyItem(0x2, item.Id);
                }
            }
            if (ready.Count != mine.Length || (!FileSystemOnly && verified != mine.Length))
                throw new IncompleteRevealException(mine.Length, ready.Count, verified);
            return true;
        });

    public Task<HiddenItemsRecoveryResult> RestoreForLogoffAsync() => RestoreForLogoffAsync(default);
    internal Task<HiddenItemsRecoveryResult> RestoreForLogoffAsync(CancellationToken token) => _worker.Run(() =>
    {
        if (_concealmentPath is null) return new HiddenItemsRecoveryResult(0, 0, []);
        var result = HiddenItemsRecovery.RestoreAll(Path.GetDirectoryName(_concealmentPath)!, !FileSystemOnly);
        LoadConcealment();
        return result;
    }, token);

    private const FileAttributes CloudAttributes = (FileAttributes)0x005C0000 | FileAttributes.Offline;
    internal static bool IsCloudSyncedPath(string path, FileAttributes attributes, IReadOnlyList<string> cloudRoots)
    {
        if ((attributes & CloudAttributes) != 0) return true;
        if (string.IsNullOrWhiteSpace(path)) return true;
        if (cloudRoots.Count == 0) return false;
        string normalized;
        try { normalized = Path.GetFullPath(path); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException) { return true; }
        foreach (var root in cloudRoots)
        {
            if (normalized.Equals(root, StringComparison.OrdinalIgnoreCase) ||
                (Path.EndsInDirectorySeparator(root) && normalized.StartsWith(root, StringComparison.OrdinalIgnoreCase))) return true;
            if (normalized.Length > root.Length && normalized.StartsWith(root, StringComparison.OrdinalIgnoreCase) &&
                (normalized[root.Length] == Path.DirectorySeparatorChar || normalized[root.Length] == Path.AltDirectorySeparatorChar))
                return true;
        }
        return false;
    }

    internal static string[]? GetCloudRoots()
    {
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var variable in new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" })
                Add(Environment.GetEnvironmentVariable(variable));
            foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
            {
                using var manager = hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\SyncRootManager");
                foreach (var provider in manager?.GetSubKeyNames() ?? [])
                {
                    using var users = manager!.OpenSubKey(provider + @"\UserSyncRoots");
                    foreach (var user in users?.GetValueNames() ?? []) Add(users!.GetValue(user) as string);
                }
            }
            return roots.ToArray();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        { return null; }

        void Add(string? value)
        {
            if (!string.IsNullOrWhiteSpace(value)) roots.Add(Path.TrimEndingDirectorySeparator(Path.GetFullPath(value)));
        }
    }

    private static bool ShowsHiddenItems()
    {
        var state = new ShellState();
        SHGetSetSettings(ref state, 0x1, false); // SSF_SHOWALLOBJECTS
        return (state.Flags & 1) != 0;
    }
    // PATHW | FLUSHNOWAIT: a synchronous FLUSH costs ~40 ms per item in Explorer and stalls the expand;
    // callers confirm the result by reading the view instead.
    private static void NotifyItem(int change, string path) => SHChangeNotify(change, 0x2005, path, null);

    [StructLayout(LayoutKind.Sequential)] private struct ShellState { public uint Flags; public uint Rest0, Rest1, Rest2, Rest3, Rest4, Rest5, Rest6, Rest7; }
    [DllImport("shell32.dll")] private static extern void SHGetSetSettings(ref ShellState state, uint mask, [MarshalAs(UnmanagedType.Bool)] bool set);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern void SHChangeNotify(int change, uint flags, string first, string? second);
}
