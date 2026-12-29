using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DesktopOrganizer.Infrastructure.Interop;

internal sealed record HiddenIdentity(ulong Volume, ulong Low, ulong High, long Created);

// Hold the same file against deletion and rename across validation, confirmation and mutation.
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal sealed class HiddenItemFile : IDisposable
{
    private readonly SafeFileHandle _handle;
    internal string PathName { get; }
    internal HiddenIdentity Identity { get; }
    internal FileAttributes Attributes { get; private set; }

    private HiddenItemFile(SafeFileHandle handle, string path, HiddenIdentity identity, FileAttributes attributes)
    {
        _handle = handle;
        PathName = path;
        Identity = identity;
        Attributes = attributes;
    }

    internal static bool Allowed(string path, string[] roots) =>
        Path.IsPathFullyQualified(path) && char.IsAsciiLetter(path[0]) && path[1] == ':' &&
        !path.AsSpan(2).Contains(':') && path.Equals(Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase) &&
        roots.Contains(Path.GetDirectoryName(path), StringComparer.OrdinalIgnoreCase);

    internal static HiddenItemFile? Open(string path, string[] roots, HiddenIdentity? expected = null)
    {
        if (!Allowed(path, roots)) return null;
        var file = CreateFileW(path, 0x180, FileShare.Read | FileShare.Write, 0, 3,
            0x02200000, 0); // READ/WRITE_ATTRIBUTES, BACKUP_SEMANTICS | OPEN_REPARSE_POINT
        try
        {
            if (file.IsInvalid || !GetFileInformationByHandle(file, out var info) || info.Links != 1 ||
                !GetFileInformationByHandleEx(file, 18, out var id, 24) || (id.Low | id.High) == 0) return null;
            var identity = new HiddenIdentity(id.Volume, id.Low, id.High, (long)info.CreatedHigh << 32 | info.CreatedLow);
            if (expected is not null && identity != expected) return null;
            var item = new HiddenItemFile(file, path, identity, info.Attributes);
            if (!item.Refresh()) return null;
            file = null;
            return item;
        }
        finally { file?.Dispose(); }
    }

    internal static string UserId()
    {
        using var user = System.Security.Principal.WindowsIdentity.GetCurrent();
        return user.User?.Value ?? throw new UnauthorizedAccessException();
    }

    // Pin an ordinary single-link file. DELETE is requested only for the final disposition.
    internal static HiddenItemFile Shortcut(string path, bool delete = false)
    {
        var handle = CreateFileW(path, 0x80000000u | (delete ? 0x10000u : 0), FileShare.Read, 0, 3, 0x00200000, 0);
        try
        {
            if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var info) || info.Links != 1 ||
                (info.Attributes & (FileAttributes.Directory | FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) != 0 ||
                !GetFileInformationByHandleEx(handle, 18, out var id, 24) || (id.Low | id.High) == 0)
                throw new IOException("Cannot verify shortcut identity or sharing mode.");
            var identity = new HiddenIdentity(id.Volume, id.Low, id.High, (long)info.CreatedHigh << 32 | info.CreatedLow);
            var item = new HiddenItemFile(handle, path, identity, info.Attributes);
            if (!item.ExactPath()) throw new IOException("Shortcut path was redirected.");
            handle = null;
            return item;
        }
        finally { handle?.Dispose(); }
    }

    internal string Digest()
    {
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        Span<byte> data = stackalloc byte[8192];
        long offset = 0;
        int n;
        while ((n = RandomAccess.Read(_handle, data, offset)) > 0) { hash.AppendData(data[..n]); offset += n; }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    internal void RenameShortcut(string destination)
    {
        if (!ExactPath() || !StringComparer.OrdinalIgnoreCase.Equals(Path.GetDirectoryName(destination), Path.GetDirectoryName(PathName)))
            throw new IOException("Shortcut staging location changed.");
        // FILE_RENAME_INFO, no replace. Keep the very same staged file pinned through the rename.
        int lengthOffset = IntPtr.Size * 2;
        var name = System.Text.Encoding.Unicode.GetBytes(destination);
        var buffer = new byte[lengthOffset + sizeof(int) + name.Length + IntPtr.Size];
        BitConverter.TryWriteBytes(buffer.AsSpan(lengthOffset), name.Length);
        name.CopyTo(buffer, lengthOffset + sizeof(int));
        if (!SetFileInformationByHandle(_handle, 3, buffer, buffer.Length))
            throw new IOException("Cannot publish personal shortcut.");
    }

    internal void DeleteVerifiedShortcut()
    {
        var disposition = 1;
        if (!ExactPath() || !GetFileInformationByHandle(_handle, out var info) || info.Links != 1 ||
            !SetFileInformationByHandle(_handle, 4, ref disposition, sizeof(int)))
            throw new IOException("Shortcut disposition was refused.");
    }

    private bool ExactPath()
    {
        var name = new char[PathName.Length + 5];
        var length = GetFinalPathNameByHandleW(_handle, name, (uint)name.Length, 0);
        return length == name.Length - 1 && name.AsSpan(0, (int)length).Equals(
            (@"\\?\" + PathName).AsSpan(), StringComparison.OrdinalIgnoreCase);
    }

    private bool Refresh()
    {
        if (!GetFileInformationByHandle(_handle, out var info) || info.Links != 1 ||
            (info.Attributes & (FileAttributes.System | FileAttributes.ReparsePoint)) != 0 ||
            DesktopIconService.GetCloudRoots() is not { } roots ||
            DesktopIconService.IsCloudSyncedPath(PathName, info.Attributes, roots)) return false;
        if (!ExactPath()) return false;
        try
        {
            // Non-synced volumes can return ERROR_INVALID_FUNCTION. Also check registered roots above.
            var result = CfGetSyncRootInfoByHandle(_handle, 0, out _, 8, out _);
            if (result != unchecked((int)0x80070178) && result != unchecked((int)0x80070001)) return false;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return false; }
        Attributes = info.Attributes;
        return true;
    }

    internal bool Hidden => (Attributes & FileAttributes.Hidden) != 0;

    internal bool SetHidden(bool hide)
    {
        if (!Refresh()) return false;
        // Recheck the same handle after the journal write, immediately before changing attributes.
        if (Hidden == hide) return !hide; // Never adopt a concurrently hidden file.
        var next = Attributes & ~(FileAttributes.Normal | FileAttributes.Hidden);
        if (hide) next |= FileAttributes.Hidden;
        var update = new BasicInfo { Attributes = next == 0 ? FileAttributes.Normal : next };
        if (!SetFileInformationByHandle(_handle, 0, ref update, 40)) return false;
        if (!GetFileInformationByHandle(_handle, out var check) || check.Attributes.HasFlag(FileAttributes.Hidden) != hide)
            throw new IOException("Unable to confirm Hidden attribute.");
        Attributes = check.Attributes;
        return true;
    }

    public void Dispose() => _handle.Dispose();

    [StructLayout(LayoutKind.Sequential)] private struct FileId { public ulong Volume, Low, High; }
    [StructLayout(LayoutKind.Sequential)] private struct BasicInfo
    {
        public long Creation, Access, Write, Change;
        public FileAttributes Attributes;
    }
    [StructLayout(LayoutKind.Sequential)] private struct FileInfo
    {
        public FileAttributes Attributes;
        public uint CreatedLow, CreatedHigh, AccessLow, AccessHigh, WriteLow, WriteHigh,
            Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, nint security, uint creation, uint flags, nint template);
    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, [Out] char[] path, uint length, uint flags);
    [DllImport("kernel32.dll")] private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInfo info);
    [DllImport("kernel32.dll")] private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int type, out FileId id, int size);
    [DllImport("kernel32.dll")] private static extern bool SetFileInformationByHandle(SafeFileHandle file, int type, byte[] buffer, int size);
    [DllImport("kernel32.dll")] private static extern bool SetFileInformationByHandle(SafeFileHandle file, int type, ref int disposition, int size);
    [DllImport("kernel32.dll")] private static extern bool SetFileInformationByHandle(SafeFileHandle file, int type, ref BasicInfo info, int size);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("cldapi.dll")] private static extern int CfGetSyncRootInfoByHandle(SafeFileHandle file, int type, out long info, int size, out int returned);
}
