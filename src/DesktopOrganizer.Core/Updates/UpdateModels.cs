namespace DesktopOrganizer.Core.Updates;

public enum InstallKind
{
    Portable,
    Installed
}

public enum UpdateCheckStatus
{
    Idle,
    Checking,
    UpToDate,
    UpdateAvailable,
    Downloading,
    Verifying,
    ReadyToInstall,
    Installing,
    Failed
}

public enum UpdateFailureKind
{
    Network,
    RateLimited,
    InvalidResponse,
    MissingAsset,
    HashMismatch,
    InsufficientPermissions,
    DiskError,
    UnsupportedMode
}

public sealed class UpdateException(UpdateFailureKind kind, string message, Exception? innerException = null)
    : Exception(message, innerException)
{
    public UpdateFailureKind Kind { get; } = kind;
}

public sealed record UpdateAsset(
    string Name,
    Uri DownloadUrl,
    long SizeBytes,
    string? ExpectedSha256);

public sealed record UpdateRelease(
    AppVersion Version,
    string TagName,
    string Title,
    string ReleaseNotes,
    Uri HtmlUrl,
    DateTimeOffset? PublishedAt,
    UpdateAsset? InstallerAsset,
    UpdateAsset? PortableAsset,
    Uri? ProvenanceUrl,
    string? ExpectedHookSha256 = null)
{
    public UpdateAsset? SelectAsset(InstallKind kind) => kind switch
    {
        InstallKind.Installed => InstallerAsset,
        InstallKind.Portable => PortableAsset,
        _ => null
    };
}

public sealed record UpdateCheckResult(
    AppVersion CurrentVersion,
    UpdateRelease? AvailableUpdate,
    DateTimeOffset CheckedAt)
{
    public bool IsUpdateAvailable => AvailableUpdate is not null && AvailableUpdate.Version > CurrentVersion;
}

public sealed record UpdateDownloadProgress(long BytesReceived, long? TotalBytes)
{
    public double? Percent => TotalBytes is > 0
        ? Math.Clamp(BytesReceived * 100.0 / TotalBytes.Value, 0.0, 100.0)
        : null;
}

public sealed record PreparedUpdate(
    AppVersion Version,
    InstallKind Kind,
    string ExecutablePath,
    string VerifiedSha256,
    string? StagingDirectory = null);

public interface IAppUpdater
{
    AppVersion CurrentVersion { get; }
    InstallKind InstallKind { get; }
    bool CanSelfUpdate { get; }

    Task<UpdateCheckResult> CheckForUpdateAsync(CancellationToken cancellationToken = default);

    Task<PreparedUpdate> DownloadAndPrepareAsync(
        UpdateRelease release,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default);

    void LaunchPreparedUpdate(PreparedUpdate update);
}
