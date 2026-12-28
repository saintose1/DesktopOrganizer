using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using DesktopOrganizer.Infrastructure.Interop;

namespace DesktopOrganizer.Infrastructure;

/// <summary>Converts an assigned shared .lnk into a personal shortcut while keeping the original in the profile backup.</summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class SharedShortcutMigration
{
    private readonly string _shared;
    private readonly string _personal;
    private readonly string _backups;

    public SharedShortcutMigration(string dataDirectory) : this(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), dataDirectory) { }

    internal SharedShortcutMigration(string shared, string personal, string dataDirectory)
    {
        _shared = shared;
        _personal = personal;
        _backups = Path.Combine(dataDirectory, "shared-shortcut-backups");
    }

    internal sealed record Confirmation(string Source, HiddenIdentity Identity, string Digest);
    private sealed record Journal(Guid Operation, string User, Confirmation Original, string Destination, string Backup,
        string Phase, HiddenIdentity? Personal = null, HiddenIdentity? Archive = null);
    internal Action<string>? Checkpoint { get; init; }

    public bool IsSharedShortcut(string path) => !string.IsNullOrEmpty(_shared) &&
        HiddenItemFile.Allowed(path, [_shared]) && Path.GetExtension(path).Equals(".lnk", StringComparison.OrdinalIgnoreCase);

    internal string PersonalPath(string source) => Path.Combine(_personal, Path.GetFileName(source));
    private string JournalPath(string source) => Path.Combine(_backups,
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source.ToUpperInvariant()))) + ".pending.json");

    internal string? Candidate(string path)
    {
        if (IsSharedShortcut(path)) return path;
        if (!Path.GetExtension(path).Equals(".lnk", StringComparison.OrdinalIgnoreCase) ||
            !StringComparer.OrdinalIgnoreCase.Equals(Path.GetDirectoryName(path), _personal)) return null;
        var source = Path.Combine(_shared, Path.GetFileName(path));
        return File.Exists(JournalPath(source)) && File.Exists(source) ? source : null;
    }

    internal Confirmation Capture(string source)
    {
        if (!IsSharedShortcut(source) || !Directory.Exists(_personal) || StringComparer.OrdinalIgnoreCase.Equals(_shared, _personal))
            throw new IOException("Shortcut roots are unavailable.");
        using var pin = HiddenItemFile.Shortcut(source);
        return new(source, pin.Identity, pin.Digest());
    }

    public bool Move(string source, Func<string, bool> saveAssignment) => Move(Capture(source), saveAssignment);

    internal bool Move(Confirmation confirmed, Func<string, bool> saveAssignment)
    {
        var source = confirmed.Source;
        if (Capture(source) != confirmed) throw new IOException("The confirmed shortcut changed.");
        var destination = PersonalPath(source);
        var path = JournalPath(source);
        var user = HiddenItemFile.UserId();
        Directory.CreateDirectory(_backups);
        if (File.GetAttributes(_backups).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("Redirected backup directory.");
        string Backup(Guid id) => Path.Combine(_backups, id.ToString("N"), Path.GetFileName(source));
        void Save(Journal value)
        {
            var temp = path + "." + Guid.NewGuid().ToString("N");
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { JsonSerializer.Serialize(stream, value); stream.Flush(true); }
            File.Move(temp, path, true);
            Checkpoint?.Invoke(value.Phase);
        }
        Journal entry;
        if (File.Exists(path))
        {
            try
            {
                if (new FileInfo(path).Length > 262144) throw new IOException("Oversized shortcut journal.");
                entry = JsonSerializer.Deserialize<Journal>(File.ReadAllText(path)) ?? throw new IOException("Empty shortcut journal.");
            }
            catch (JsonException error) { throw new IOException("Unreadable shortcut journal.", error); }
            if (entry.User != user || entry.Original != confirmed || entry.Destination != destination ||
                entry.Backup != Backup(entry.Operation) || entry.Phase is not ("Prepared" or "Copied" or "Verified" or "Assigned"))
                throw new IOException("Shortcut recovery requires the original user, files and locations.");
        }
        else
        {
            if (File.Exists(destination)) throw new IOException("Personal shortcut already exists.");
            var id = Guid.NewGuid();
            entry = new(id, user, confirmed, destination, Backup(id), "Prepared");
            Save(entry);
        }

        // An interrupted unverified copy has no trusted file identity. Leave it alone and use a fresh operation.
        if (entry.Phase == "Prepared" && (File.Exists(entry.Backup) || File.Exists(Path.Combine(_personal, $".{entry.Operation:N}.tmp"))))
        {
            var id = Guid.NewGuid();
            entry = entry with { Operation = id, Backup = Backup(id) };
            Save(entry);
        }
        var archive = entry.Backup;
        var directory = Directory.CreateDirectory(Path.GetDirectoryName(archive)!);
        if (directory.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("Redirected archive directory.");
        var staging = Path.Combine(_personal, $".{entry.Operation:N}.tmp");
        if (entry.Phase == "Prepared")
        {
            using var pin = HiddenItemFile.Shortcut(source);
            Verify(pin, confirmed.Identity, confirmed.Digest);
            Copy(source, archive);
            using var backup = HiddenItemFile.Shortcut(archive);
            if (backup.Digest() != confirmed.Digest) throw new IOException("Backup verification failed.");
            Copy(source, staging);
            using var staged = HiddenItemFile.Shortcut(staging);
            if (staged.Digest() != confirmed.Digest) throw new IOException("Staged copy verification failed.");
            entry = entry with { Phase = "Copied", Personal = staged.Identity, Archive = backup.Identity };
            Save(entry);
        }

        using var retained = HiddenItemFile.Shortcut(archive);
        Verify(retained, entry.Archive, confirmed.Digest);
        using var original = HiddenItemFile.Shortcut(source, delete: true);
        Verify(original, confirmed.Identity, confirmed.Digest);
        if (entry.Phase == "Copied" && !File.Exists(destination))
        {
            using var staged = HiddenItemFile.Shortcut(staging, delete: true);
            Verify(staged, entry.Personal, confirmed.Digest);
            staged.RenameShortcut(destination);
        }
        using var personal = HiddenItemFile.Shortcut(destination, delete: true);
        Verify(personal, entry.Personal, confirmed.Digest);
        if (!NativeMethods.CanOpenFileFor(destination, 0x100)) throw new UnauthorizedAccessException();
        if (entry.Phase == "Copied") Save(entry = entry with { Phase = "Verified" });
        if (!saveAssignment(destination))
        {
            if (entry.Phase == "Verified")
            {
                personal.DeleteVerifiedShortcut();
                personal.Dispose();
                File.Delete(path);
            }
            return false;
        }
        // Never roll back durable membership after this point. Recovery rechecks the assigned personal file.
        Save(entry = entry with { Phase = "Assigned" });
        original.DeleteVerifiedShortcut();
        original.Dispose();
        File.Move(path, Path.Combine(directory.FullName, "completed.json"));
        Checkpoint?.Invoke("Archived");
        return true;
    }

    private static void Verify(HiddenItemFile file, HiddenIdentity? expected, string digest)
    {
        if (file.Identity != expected || file.Digest() != digest) throw new IOException("Shortcut changed during migration.");
    }

    private static void Copy(string source, string destination)
    {
        // CopyFile preserves alternate streams, including zone information. Require writable individual copies.
        File.Copy(source, destination);
        using var file = new FileStream(destination, FileMode.Open, FileAccess.Write, FileShare.Read);
        file.Flush(true);
    }
}
