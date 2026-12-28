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

    private bool Refresh()
    {
        if (!GetFileInformationByHandle(_handle, out var info) || info.Links != 1 ||
            (info.Attributes & (FileAttributes.System | FileAttributes.ReparsePoint)) != 0 ||
            DesktopIconService.GetCloudRoots() is not { } roots ||
            DesktopIconService.IsCloudSyncedPath(PathName, info.Attributes, roots)) return false;
        var name = new char[PathName.Length + 5];
        var length = GetFinalPathNameByHandleW(_handle, name, (uint)name.Length, 0);
        if (length != name.Length - 1 || !name.AsSpan(0, (int)length).Equals(
            (@"\\?\" + PathName).AsSpan(), StringComparison.OrdinalIgnoreCase)) return false;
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
    [DllImport("kernel32.dll")] private static extern bool SetFileInformationByHandle(SafeFileHandle file, int type, ref BasicInfo info, int size);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("cldapi.dll")] private static extern int CfGetSyncRootInfoByHandle(SafeFileHandle file, int type, out long info, int size, out int returned);
}
