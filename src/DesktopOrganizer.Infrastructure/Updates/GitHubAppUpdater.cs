using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using DesktopOrganizer.Core.Localization;
using DesktopOrganizer.Core.Updates;
using Microsoft.Extensions.Logging;

namespace DesktopOrganizer.Infrastructure.Updates;

/// <summary>
/// Checks GitHub Releases for newer stable versions, downloads verified release assets,
/// and prepares either an Inno Setup or portable ZIP handoff.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class GitHubAppUpdater : IAppUpdater, IDisposable
{
    internal const int MaxMetadataBytes = 1 * 1024 * 1024;
    internal const int MaxProvenanceBytes = 256 * 1024;
    internal const long MaxAssetBytes = 256L * 1024 * 1024;
    internal const long MaxExtractedBytes = 512L * 1024 * 1024;
    internal const int MaxArchiveEntries = 2048;
    private const int MaxRedirects = 5;

    private readonly string _updatesDirectory;
    private readonly string _applicationDirectory;
    private readonly ILogger<GitHubAppUpdater> _logger;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly Func<ProcessStartInfo, bool> _startProcess;
    private readonly Func<DateTimeOffset> _clock;
    private bool _disposed;

    public AppVersion CurrentVersion { get; }
    public InstallKind InstallKind { get; }
    public bool CanSelfUpdate { get; }

    public GitHubAppUpdater(
        string dataDirectory,
        string applicationDirectory,
        AppVersion currentVersion,
        InstallKind installKind,
        ILogger<GitHubAppUpdater> logger,
        bool canSelfUpdate = true,
        HttpMessageHandler? httpHandler = null,
        Func<ProcessStartInfo, bool>? startProcess = null,
        Func<DateTimeOffset>? clock = null)
    {
        _updatesDirectory = Path.Combine(Path.GetFullPath(dataDirectory), "Updates");
        _applicationDirectory = InstallKindDetector.NormalizeDirectory(applicationDirectory);
        CurrentVersion = currentVersion;
        InstallKind = installKind;
        CanSelfUpdate = canSelfUpdate;
        _logger = logger;
        _startProcess = startProcess ?? (info => Process.Start(info) is not null);
        _clock = clock ?? (() => DateTimeOffset.UtcNow);

        if (httpHandler is not null)
        {
            _http = new HttpClient(httpHandler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
            _ownsHttp = false;
        }
        else
        {
            var handler = new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
                ConnectTimeout = TimeSpan.FromSeconds(15)
            };
            _http = new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
            _ownsHttp = true;
        }
    }

    public async Task<UpdateCheckResult> CheckForUpdateAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));

        try
        {
            using var response = await SendValidatedAsync(new Uri(GitHubReleaseParser.LatestReleaseApiUrl), isApi: true, timeout.Token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                _logger.LogInformation("Update check completed StatusCode={StatusCode}", (int)response.StatusCode);
                return new UpdateCheckResult(CurrentVersion, null, _clock());
            }

            ThrowIfErrorResponse(response);
            var payload = await ReadBoundedBytesAsync(response.Content, MaxMetadataBytes, timeout.Token).ConfigureAwait(false);
            var release = GitHubReleaseParser.ParseLatestRelease(payload);
            if (release is null || release.Version <= CurrentVersion)
            {
                _logger.LogInformation("Update check up to date StatusCode={StatusCode}", (int)response.StatusCode);
                return new UpdateCheckResult(CurrentVersion, null, _clock());
            }

            if (release.ProvenanceUrl is not null)
            {
                using var provenanceResponse = await SendValidatedAsync(release.ProvenanceUrl, isApi: false, timeout.Token).ConfigureAwait(false);
                if (provenanceResponse.IsSuccessStatusCode)
                {
                    var provenanceBytes = await ReadBoundedBytesAsync(provenanceResponse.Content, MaxProvenanceBytes, timeout.Token).ConfigureAwait(false);
                    release = GitHubReleaseParser.ApplyProvenance(release, provenanceBytes);
                }
            }

            _logger.LogInformation("Update check found newer release StatusCode={StatusCode}", (int)response.StatusCode);
            return new UpdateCheckResult(CurrentVersion, release, _clock());
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException error)
        {
            _logger.LogWarning(error, "Update check timed out");
            throw new UpdateException(UpdateFailureKind.Network, "Update check timed out.", error);
        }
        catch (HttpRequestException error)
        {
            _logger.LogWarning(error, "Update check network failure");
            throw new UpdateException(UpdateFailureKind.Network, "Could not connect to GitHub.", error);
        }
    }

    public async Task<PreparedUpdate> DownloadAndPrepareAsync(
        UpdateRelease release,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!CanSelfUpdate)
            throw new UpdateException(UpdateFailureKind.UnsupportedMode, "Self-update is disabled in this mode.");

        if (release.Version <= CurrentVersion)
            throw new UpdateException(UpdateFailureKind.InvalidResponse, "Target version is not newer than the current version.");

        var asset = release.SelectAsset(InstallKind)
            ?? throw new UpdateException(UpdateFailureKind.MissingAsset, "No matching release package was found for this installation.");

        if (string.IsNullOrEmpty(asset.ExpectedSha256))
            throw new UpdateException(UpdateFailureKind.HashMismatch, "Release package has no verified SHA-256 checksum.");

        if (asset.SizeBytes > MaxAssetBytes)
            throw new UpdateException(UpdateFailureKind.InvalidResponse, "Release package exceeds maximum allowed size.");

        if (InstallKind == InstallKind.Portable && !InstallKindDetector.IsDirectoryWritable(_applicationDirectory))
            throw new UpdateException(UpdateFailureKind.InsufficientPermissions, "Application folder is not writable.");

        try { Directory.CreateDirectory(_updatesDirectory); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new UpdateException(UpdateFailureKind.DiskError, "Could not create update download folder.", error);
        }

        CleanupStaleDownloads();

        var verifiedFile = Path.Combine(_updatesDirectory, asset.Name);
        if (File.Exists(verifiedFile) && VerifyFileHash(verifiedFile, asset.ExpectedSha256))
        {
            var size = new FileInfo(verifiedFile).Length;
            progress?.Report(new UpdateDownloadProgress(size, size));
            _logger.LogInformation("Update download reused verified package BytesReceived={BytesReceived}", size);
        }
        else
        {
            await DownloadAndVerifyFileAsync(asset, verifiedFile, progress, cancellationToken).ConfigureAwait(false);
        }

        if (InstallKind == InstallKind.Installed)
            return new PreparedUpdate(release.Version, InstallKind.Installed, verifiedFile, asset.ExpectedSha256);

        var stageDir = ExtractPortableArchive(verifiedFile, release);
        var stagedExe = Path.Combine(stageDir, PortableUpdateApplier.AppExecutableName);
        return new PreparedUpdate(release.Version, InstallKind.Portable, stagedExe, asset.ExpectedSha256, stageDir);
    }

    public void LaunchPreparedUpdate(PreparedUpdate update)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!File.Exists(update.ExecutablePath))
            throw new UpdateException(UpdateFailureKind.DiskError, "Prepared update executable is missing.");

        var info = BuildLaunchStartInfo(update, _applicationDirectory, Environment.ProcessId, Texts.Language);
        _logger.LogInformation("Update install launching");
        if (!_startProcess(info))
            throw new UpdateException(UpdateFailureKind.DiskError, "Could not start the update process.");
    }

    internal static ProcessStartInfo BuildLaunchStartInfo(PreparedUpdate update, string applicationDirectory, int processId, string language)
    {
        var workingDirectory = Path.GetDirectoryName(update.ExecutablePath)
            ?? throw new UpdateException(UpdateFailureKind.DiskError, "Invalid executable path.");
        var info = new ProcessStartInfo(update.ExecutablePath)
        {
            UseShellExecute = false,
            WorkingDirectory = workingDirectory
        };

        if (update.Kind == InstallKind.Installed)
        {
            info.ArgumentList.Add("/SP-");
            info.ArgumentList.Add("/SILENT");
            info.ArgumentList.Add("/NORESTART");
            info.ArgumentList.Add($"/DIR={applicationDirectory}");
            info.ArgumentList.Add($"/WAITPID={processId}");
            info.ArgumentList.Add("/RELAUNCH=1");
            info.ArgumentList.Add($"/LANG={(language == Texts.Russian ? "russian" : "english")}");
        }
        else
        {
            if (string.IsNullOrWhiteSpace(update.StagingDirectory))
                throw new UpdateException(UpdateFailureKind.DiskError, "Missing staging directory for portable update.");
            info.ArgumentList.Add("--ApplyPortableUpdate=true");
            info.ArgumentList.Add($"--UpdateSource={update.StagingDirectory}");
            info.ArgumentList.Add($"--UpdateTarget={applicationDirectory}");
            info.ArgumentList.Add($"--WaitPid={processId}");
        }

        return info;
    }

    private async Task DownloadAndVerifyFileAsync(
        UpdateAsset asset,
        string targetPath,
        IProgress<UpdateDownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        var tempPath = Path.Combine(_updatesDirectory, $"{asset.Name}.{Guid.NewGuid():N}.downloading");
        try
        {
            using var response = await SendValidatedAsync(asset.DownloadUrl, isApi: false, cancellationToken).ConfigureAwait(false);
            ThrowIfErrorResponse(response);

            var contentLength = response.Content.Headers.ContentLength;
            if (contentLength is > MaxAssetBytes)
                throw new UpdateException(UpdateFailureKind.InvalidResponse, "Downloaded asset exceeds maximum allowed size.");

            var totalExpected = contentLength ?? (asset.SizeBytes > 0 ? asset.SizeBytes : null);
            await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

            await using (var destination = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                long received = 0;
                long lastReportedBytes = 0;
                var lastReportTick = Environment.TickCount64;
                progress?.Report(new UpdateDownloadProgress(0, totalExpected));

                while (true)
                {
                    var read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                    if (read == 0) break;

                    received += read;
                    if (received > MaxAssetBytes)
                        throw new UpdateException(UpdateFailureKind.InvalidResponse, "Download exceeded maximum allowed size.");

                    hasher.AppendData(buffer, 0, read);
                    await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);

                    var now = Environment.TickCount64;
                    if (received - lastReportedBytes >= 65536 || now - lastReportTick >= 50)
                    {
                        lastReportedBytes = received;
                        lastReportTick = now;
                        progress?.Report(new UpdateDownloadProgress(received, totalExpected));
                    }
                }

                await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
                progress?.Report(new UpdateDownloadProgress(received, totalExpected ?? received));
                _logger.LogInformation("Update download completed BytesReceived={BytesReceived}", received);
            }

            var actualHash = Convert.ToHexString(hasher.GetHashAndReset());
            if (!string.Equals(actualHash, asset.ExpectedSha256, StringComparison.Ordinal))
                throw new UpdateException(UpdateFailureKind.HashMismatch, "Downloaded file checksum did not match expected SHA-256.");

            File.Move(tempPath, targetPath, overwrite: true);
        }
        catch (OperationCanceledException)
        {
            TryDeleteFile(tempPath);
            throw;
        }
        catch (UpdateException)
        {
            TryDeleteFile(tempPath);
            throw;
        }
        catch (HttpRequestException error)
        {
            TryDeleteFile(tempPath);
            _logger.LogWarning(error, "Update download network error");
            throw new UpdateException(UpdateFailureKind.Network, "Network error while downloading update.", error);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            TryDeleteFile(tempPath);
            _logger.LogError(error, "Update download disk error");
            throw new UpdateException(UpdateFailureKind.DiskError, "Could not write update file to disk.", error);
        }
    }

    private string ExtractPortableArchive(string zipPath, UpdateRelease release)
    {
        var stageName = $"{PortableUpdateApplier.StageDirectoryPrefix}{release.Version}-{Guid.NewGuid().ToString("N")[..8]}";
        var stageDir = Path.Combine(_updatesDirectory, stageName);
        var fullStageRoot = InstallKindDetector.NormalizeDirectory(stageDir);
        var stagePrefix = fullStageRoot + Path.DirectorySeparatorChar;
        Directory.CreateDirectory(fullStageRoot);

        try
        {
            using var archive = ZipFile.OpenRead(zipPath);
            if (archive.Entries.Count == 0 || archive.Entries.Count > MaxArchiveEntries)
                throw new UpdateException(UpdateFailureKind.InvalidResponse, "Update archive has an invalid entry count.");

            long totalExtracted = 0;
            foreach (var entry in archive.Entries)
            {
                var entryName = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
                if (string.IsNullOrEmpty(entryName) || Path.IsPathRooted(entryName))
                    throw new UpdateException(UpdateFailureKind.InvalidResponse, "Update archive contains an invalid path.");

                var destination = Path.GetFullPath(Path.Combine(fullStageRoot, entryName));
                if (!destination.StartsWith(stagePrefix, StringComparison.OrdinalIgnoreCase))
                    throw new UpdateException(UpdateFailureKind.InvalidResponse, "Update archive contains a path traversal entry.");

                if (string.IsNullOrEmpty(entry.Name))
                {
                    Directory.CreateDirectory(destination);
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                using var input = entry.Open();
                using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                var buffer = new byte[81920];
                int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    totalExtracted += read;
                    if (totalExtracted > MaxExtractedBytes)
                        throw new UpdateException(UpdateFailureKind.InvalidResponse, "Extracted update archive exceeds size limit.");
                    output.Write(buffer, 0, read);
                }
            }

            var stagedExe = Path.Combine(fullStageRoot, PortableUpdateApplier.AppExecutableName);
            if (!File.Exists(stagedExe))
                throw new UpdateException(UpdateFailureKind.InvalidResponse, "Extracted update archive does not contain application executable.");

            if (release.ExpectedHookSha256 is not null)
            {
                var stagedHook = Path.Combine(fullStageRoot, PortableUpdateApplier.ShellHookDllName);
                if (!File.Exists(stagedHook) || !VerifyFileHash(stagedHook, release.ExpectedHookSha256))
                    throw new UpdateException(UpdateFailureKind.HashMismatch, "Extracted ShellHook binary failed SHA-256 verification.");
            }

            return fullStageRoot;
        }
        catch (UpdateException)
        {
            TryDeleteDirectory(fullStageRoot);
            throw;
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            TryDeleteDirectory(fullStageRoot);
            throw new UpdateException(UpdateFailureKind.DiskError, "Could not extract portable update archive.", error);
        }
    }

    private async Task<HttpResponseMessage> SendValidatedAsync(Uri uri, bool isApi, CancellationToken cancellationToken)
    {
        var current = uri;
        for (var hop = 0; hop <= MaxRedirects; hop++)
        {
            if (!GitHubReleaseParser.IsTrustedGitHubUri(current))
                throw new UpdateException(UpdateFailureKind.InvalidResponse, "Untrusted update URL.");

            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            request.Headers.UserAgent.ParseAdd($"DesktopOrganizer/{CurrentVersion}");
            if (isApi)
            {
                request.Headers.Accept.ParseAdd("application/vnd.github+json");
                request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
            }

            var completion = isApi ? HttpCompletionOption.ResponseContentRead : HttpCompletionOption.ResponseHeadersRead;
            var response = await _http.SendAsync(request, completion, cancellationToken).ConfigureAwait(false);
            if ((int)response.StatusCode is >= 300 and <= 399 && response.Headers.Location is { } location)
            {
                var next = location.IsAbsoluteUri ? location : new Uri(current, location);
                response.Dispose();
                current = next;
                isApi = false;
                continue;
            }

            return response;
        }

        throw new UpdateException(UpdateFailureKind.Network, "Too many redirects while contacting update server.");
    }

    private static void ThrowIfErrorResponse(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode) return;

        if (response.StatusCode == HttpStatusCode.TooManyRequests ||
            (response.StatusCode == HttpStatusCode.Forbidden &&
             response.Headers.TryGetValues("X-RateLimit-Remaining", out var values) &&
             values.Any(v => v == "0")))
        {
            throw new UpdateException(UpdateFailureKind.RateLimited, "GitHub API rate limit exceeded.");
        }

        throw new UpdateException(UpdateFailureKind.Network, $"Update server returned HTTP {(int)response.StatusCode}.");
    }

    private static async Task<byte[]> ReadBoundedBytesAsync(HttpContent content, int limit, CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength is { } declared && declared > limit)
            throw new UpdateException(UpdateFailureKind.InvalidResponse, "Update metadata response exceeded size limit.");

        await using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var memory = new MemoryStream();
        var buffer = new byte[16384];
        while (true)
        {
            var read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0) break;
            if (memory.Length + read > limit)
                throw new UpdateException(UpdateFailureKind.InvalidResponse, "Update metadata response exceeded size limit.");
            memory.Write(buffer, 0, read);
        }
        return memory.ToArray();
    }

    private static bool VerifyFileHash(string path, string expectedSha256)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var actual = Convert.ToHexString(SHA256.HashData(stream));
            return string.Equals(actual, expectedSha256, StringComparison.Ordinal);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private void CleanupStaleDownloads()
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(_updatesDirectory, "*.downloading"))
                TryDeleteFile(file);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_ownsHttp) _http.Dispose();
    }
}
