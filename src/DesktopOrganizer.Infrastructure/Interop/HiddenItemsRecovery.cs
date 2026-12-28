using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;

namespace DesktopOrganizer.Infrastructure.Interop;

public sealed record HiddenItemsRecoveryResult(int Restored, int Missing, IReadOnlyList<string> Failed);

internal sealed record HiddenEntry(string Path, Guid OperationId = default, HiddenIdentity? Identity = null,
    FileAttributes OriginalAttributes = default, string? Receipt = null)
{
    // Path alone is legacy. An identity without a receipt is only a prepared intent.
    internal bool Applied => Receipt is not null;

    internal HiddenEntry Confirm() => this with { Receipt = Convert.ToBase64String(Protect(true, JsonSerializer.SerializeToUtf8Bytes(this))) };

    internal bool Valid()
    {
        if (Identity is null) return OperationId == default && OriginalAttributes == 0 && !Applied;
        if (OperationId == default || (Identity.Low | Identity.High) == 0 ||
            (OriginalAttributes & (FileAttributes.System | FileAttributes.Hidden | FileAttributes.ReparsePoint)) != 0) return false;
        if (Receipt is null) return true;
        try
        {
            return Receipt.Length <= 256 * 1024 && Protect(false, Convert.FromBase64String(Receipt))
                .AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(this with { Receipt = null }));
        }
        catch (FormatException) { return false; }
    }

    // DPAPI binds the applied record to this Windows user. It cannot defend against code running as that user.
    private static unsafe byte[] Protect(bool encrypt, byte[] bytes)
    {
        fixed (byte* pointer = bytes)
        {
            var input = new Blob { Size = bytes.Length, Data = (nint)pointer };
            var success = encrypt
                ? CryptProtectData(ref input, 0, 0, 0, 0, 1, out var output)
                : CryptUnprotectData(ref input, 0, 0, 0, 0, 1, out output);
            if (!success) throw new InvalidDataException("Cannot verify hidden item ownership.");
            try { return new ReadOnlySpan<byte>((void*)output.Data, output.Size).ToArray(); }
            finally { LocalFree(output.Data); }
        }
    }

    [StructLayout(LayoutKind.Sequential)] private struct Blob { public int Size; public nint Data; }
    [DllImport("crypt32.dll")] private static extern bool CryptProtectData(ref Blob data, nint description, nint entropy, nint reserved, nint prompt, int flags, out Blob output);
    [DllImport("crypt32.dll")] private static extern bool CryptUnprotectData(ref Blob data, nint description, nint entropy, nint reserved, nint prompt, int flags, out Blob output);
    [DllImport("kernel32.dll")] private static extern nint LocalFree(nint data);
}

[SupportedOSPlatform("windows")]
public static class HiddenItemsRecovery
{
    public const string JournalName = "hidden-icons.json";
    private const int MaxBytes = 16 * 1024 * 1024;
    private sealed record Journal(int Version, HiddenEntry[] Entries);

    internal static string[] DesktopRoots() =>
        [Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
         Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)];

    internal static HiddenEntry[] Read(string journal)
    {
        try
        {
            using var file = File.OpenRead(journal);
            if (file.Length > MaxBytes) throw new InvalidDataException("Oversized hidden journal.");
            using var json = JsonDocument.Parse(file);
            var root = json.RootElement;
            var entries = root.ValueKind == JsonValueKind.Array
                ? root.Deserialize<string[]>()?.Select(path => new HiddenEntry(path)).ToArray()
                : root.Deserialize<Journal>() is { Version: 2 } data ? data.Entries : null;
            if (entries is null || entries.Length > 10000 || entries.Any(e => e is null ||
                string.IsNullOrWhiteSpace(e.Path) || e.Path.Length > 32767 || !Path.IsPathFullyQualified(e.Path) ||
                e.Path.Contains('\0') || !e.Valid()) ||
                entries.DistinctBy(e => e.Path, StringComparer.OrdinalIgnoreCase).Count() != entries.Length)
                throw new InvalidDataException("Invalid hidden item journal.");
            return entries;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return []; }
    }

    internal static void Save(string journal, HiddenEntry[] previous, HiddenEntry[] entries)
    {
        if (entries.Length > 10000 || !Read(journal).SequenceEqual(previous))
            throw new InvalidDataException("Hidden journal changed or full.");
        var temporary = journal + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(journal)!);
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(file, new Journal(2, entries));
                if (file.Length > MaxBytes) throw new InvalidDataException("Oversized hidden journal.");
                file.Flush(flushToDisk: true);
            }
            File.Move(temporary, journal, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    internal static string? Restore(HiddenEntry entry, string[] roots, Func<string, bool>? confirm = null)
    {
        if (!HiddenItemFile.Allowed(entry.Path, roots)) return null;
        using var file = HiddenItemFile.Open(entry.Path, roots, entry.Identity) ?? FindRenamed(entry, roots);
        if (file is null) return null;
        if (!file.Hidden) return file.PathName;
        if (!entry.Applied && confirm?.Invoke(file.PathName) != true) return null;
        return file.SetHidden(false) ? file.PathName : null;
    }

    private static HiddenItemFile? FindRenamed(HiddenEntry entry, string[] roots)
    {
        if (entry.Identity is null) return null;
        foreach (var path in Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(entry.Path)!))
            if (HiddenItemFile.Open(path, roots, entry.Identity) is { } file) return file;
        return null;
    }

    public static HiddenItemsRecoveryResult RestoreAll(string storageDirectory) => RestoreAll(storageDirectory, confirm: null);

    public static HiddenItemsRecoveryResult RestoreAll(string storageDirectory, Func<string, bool>? confirm) =>
        RestoreAll(storageDirectory, notifyShell: true, confirm);

    internal static HiddenItemsRecoveryResult RestoreAll(string storageDirectory, bool notifyShell, Func<string, bool>? confirm = null)
    {
        var root = Path.GetFullPath(storageDirectory);
        var roots = notifyShell ? DesktopRoots() : [root];
        var journal = Path.Combine(root, JournalName);
        var entries = Read(journal);
        int restored = 0, missing = 0;
        var failed = new List<HiddenEntry>();
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            try
            {
                if (Restore(entry, roots, confirm) is { } path)
                {
                    restored++;
                    if (notifyShell) folders.Add(Path.GetDirectoryName(path)!);
                    continue;
                }
                if (HiddenItemFile.Allowed(entry.Path, roots) && !Path.Exists(entry.Path)) missing++;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
            failed.Add(entry);
        }
        if (restored != 0) Save(journal, entries, failed.ToArray());
        foreach (var folder in folders) SHChangeNotify(0x1000, 0x2005, folder, null);
        return new(restored, missing, failed.Select(e => e.Path).ToArray());
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern void SHChangeNotify(int change, uint flags, string first, string? second);
}
