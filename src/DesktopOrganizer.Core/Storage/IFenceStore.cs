using DesktopOrganizer.Core.Models;

namespace DesktopOrganizer.Core.Storage;

public interface IFenceStore
{
    FenceLoadResult Load();
    void Save(IReadOnlyCollection<Fence> fences);
}

public enum FenceLoadIssue { Unreadable, CorruptPreserved, BackupFailed }
public sealed record FenceLoadResult(IReadOnlyList<Fence> Fences, FenceLoadIssue? Warning = null, string? BackupPath = null)
{
    public bool CanWrite => Warning is null or FenceLoadIssue.CorruptPreserved;
}

public sealed class FenceStorageException(string message, Exception innerException) : Exception(message, innerException);
