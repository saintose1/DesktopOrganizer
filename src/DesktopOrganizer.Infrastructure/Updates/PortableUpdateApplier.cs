using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;

namespace DesktopOrganizer.Infrastructure.Updates;

/// <summary>
/// Replaces files of a portable installation from a verified staging directory with transactional rollback
/// and safe renaming of a mapped ShellHook DLL.
/// </summary>
[SupportedOSPlatform("windows")]
public static class PortableUpdateApplier
{
    public const string AppExecutableName = "DesktopOrganizer.App.exe";
    public const string ShellHookDllName = "DesktopOrganizer.ShellHook.dll";
    public const string RetiredHookPrefix = "DesktopOrganizer.ShellHook.old-";
    public const string StageDirectoryPrefix = "stage-";
    private const string RollbackFolderName = ".rollback";

    private static readonly string[] CriticalBinaries =
    [
        AppExecutableName,
        "DesktopOrganizer.App.dll",
        "DesktopOrganizer.Core.dll",
        "DesktopOrganizer.Infrastructure.dll",
        ShellHookDllName
    ];

    public static async Task<string> ApplyAsync(
        string sourceDirectory,
        string targetDirectory,
        int waitPid,
        string? expectedSourceDirectory = null,
        ILogger? logger = null,
        CancellationToken cancellationToken = default)
    {
        var source = ValidateDirectory(sourceDirectory, nameof(sourceDirectory));
        var target = ValidateDirectory(targetDirectory, nameof(targetDirectory));

        if (expectedSourceDirectory is not null)
        {
            var expected = ValidateDirectory(expectedSourceDirectory, nameof(expectedSourceDirectory));
            if (!string.Equals(source, expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Portable update source must match the staged executable directory.");
        }

        if (string.Equals(source, target, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Portable update source and target directories must differ.");

        var sourceExe = Path.Combine(source, AppExecutableName);
        var targetExe = Path.Combine(target, AppExecutableName);
        if (!File.Exists(sourceExe) || !File.Exists(targetExe))
            throw new FileNotFoundException("Application executable is missing in source or target directory.");

        await WaitForProcessExitAsync(waitPid, cancellationToken).ConfigureAwait(false);
        await WaitForWritableFileAsync(targetExe, cancellationToken).ConfigureAwait(false);

        var sourceFiles = Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories)
            .Select(full => Path.GetRelativePath(source, full))
            .Where(rel => !rel.StartsWith(RollbackFolderName + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                          && !string.Equals(rel, RollbackFolderName, StringComparison.OrdinalIgnoreCase))
            .OrderBy(rel => rel, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (sourceFiles.Length == 0)
            throw new InvalidDataException("Staged update directory is empty.");

        var rollbackDir = Path.Combine(source, RollbackFolderName);
        if (Directory.Exists(rollbackDir)) Directory.Delete(rollbackDir, recursive: true);
        Directory.CreateDirectory(rollbackDir);

        var backedUp = new List<string>();
        var createdNew = new List<string>();
        var retiredHooks = new List<(string RetiredPath, string OriginalPath)>();

        try
        {
            foreach (var relative in sourceFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var srcPath = Path.Combine(source, relative);
                var dstPath = Path.Combine(target, relative);
                var dstParent = Path.GetDirectoryName(dstPath)!;
                Directory.CreateDirectory(dstParent);

                if (File.Exists(dstPath))
                {
                    var backupPath = Path.Combine(rollbackDir, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(backupPath)!);
                    File.Copy(dstPath, backupPath, overwrite: true);
                    backedUp.Add(relative);
                }
                else
                {
                    createdNew.Add(relative);
                }

                CopyWithHookFallback(srcPath, dstPath, relative, retiredHooks);
            }

            foreach (var binary in CriticalBinaries)
            {
                var srcPath = Path.Combine(source, binary);
                if (!File.Exists(srcPath)) continue;
                var dstPath = Path.Combine(target, binary);
                if (!File.Exists(dstPath) || !HashesEqual(srcPath, dstPath))
                    throw new IOException("Copied binary failed integrity verification.");
            }

            CleanupRetiredHooks(target);
            logger?.LogInformation("Update portable apply completed Count={Count}", sourceFiles.Length);
            return targetExe;
        }
        catch (Exception error)
        {
            logger?.LogError(error, "Update portable apply failed; rolling back");
            Rollback(target, rollbackDir, backedUp, createdNew, retiredHooks);
            throw;
        }
    }

    public static async Task CleanupStagedDirectoryAsync(string dataDirectory, string? candidateDirectory, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(candidateDirectory)) return;
        var updatesRoot = InstallKindDetector.NormalizeDirectory(Path.Combine(dataDirectory, "Updates"));
        string fullCandidate;
        try { fullCandidate = InstallKindDetector.NormalizeDirectory(candidateDirectory); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException) { return; }

        var parent = Path.GetDirectoryName(fullCandidate);
        var leaf = Path.GetFileName(fullCandidate);
        if (parent is null ||
            !string.Equals(InstallKindDetector.NormalizeDirectory(parent), updatesRoot, StringComparison.OrdinalIgnoreCase) ||
            !leaf.StartsWith(StageDirectoryPrefix, StringComparison.OrdinalIgnoreCase))
            return;

        for (var attempt = 0; attempt < 10 && Directory.Exists(fullCandidate); attempt++)
        {
            try
            {
                Directory.Delete(fullCandidate, recursive: true);
                return;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(300, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    public static void CleanupRetiredHooks(string applicationDirectory)
    {
        try
        {
            if (!Directory.Exists(applicationDirectory)) return;
            foreach (var file in Directory.EnumerateFiles(applicationDirectory, RetiredHookPrefix + "*.dll"))
            {
                try { File.Delete(file); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private static void CopyWithHookFallback(
        string srcPath,
        string dstPath,
        string relative,
        List<(string RetiredPath, string OriginalPath)> retiredHooks)
    {
        try
        {
            File.Copy(srcPath, dstPath, overwrite: true);
        }
        catch (Exception error) when ((error is IOException or UnauthorizedAccessException) &&
            string.Equals(relative, ShellHookDllName, StringComparison.OrdinalIgnoreCase) &&
            File.Exists(dstPath))
        {
            // Explorer may still keep an unconfirmed ShellHook DLL mapped; NTFS allows renaming a loaded DLL in place.
            var retired = Path.Combine(Path.GetDirectoryName(dstPath)!, RetiredHookPrefix + Guid.NewGuid().ToString("N")[..8] + ".dll");
            File.Move(dstPath, retired);
            retiredHooks.Add((retired, dstPath));
            File.Copy(srcPath, dstPath, overwrite: true);
        }
    }

    private static void Rollback(
        string target,
        string rollbackDir,
        List<string> backedUp,
        List<string> createdNew,
        List<(string RetiredPath, string OriginalPath)> retiredHooks)
    {
        foreach (var relative in createdNew)
        {
            try
            {
                var path = Path.Combine(target, relative);
                if (File.Exists(path)) File.Delete(path);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }

        foreach (var (retired, original) in retiredHooks)
        {
            try
            {
                if (File.Exists(original)) File.Delete(original);
                if (File.Exists(retired)) File.Move(retired, original);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }

        foreach (var relative in backedUp)
        {
            try
            {
                var backup = Path.Combine(rollbackDir, relative);
                var original = Path.Combine(target, relative);
                if (File.Exists(backup)) File.Copy(backup, original, overwrite: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private static async Task WaitForProcessExitAsync(int pid, CancellationToken cancellationToken)
    {
        if (pid <= 0 || pid == Environment.ProcessId) return;
        try
        {
            using var process = Process.GetProcessById(pid);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(15));
            await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (ArgumentException) { /* Process already exited. */ }
        catch (InvalidOperationException) { /* Process already exited. */ }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Previous application process did not exit in time.");
        }
    }

    private static async Task WaitForWritableFileAsync(string path, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 25; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                return;
            }
            catch (IOException)
            {
                await Task.Delay(200, cancellationToken).ConfigureAwait(false);
            }
        }
        throw new IOException("Target application executable is still in use.");
    }

    private static bool HashesEqual(string leftPath, string rightPath)
    {
        using var left = File.OpenRead(leftPath);
        using var right = File.OpenRead(rightPath);
        var leftHash = SHA256.HashData(left);
        var rightHash = SHA256.HashData(right);
        return leftHash.AsSpan().SequenceEqual(rightHash);
    }

    private static string ValidateDirectory(string path, string paramName)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path))
            throw new ArgumentException("An absolute directory path is required.", paramName);
        var full = InstallKindDetector.NormalizeDirectory(path);
        var root = Path.GetPathRoot(full);
        if (string.IsNullOrEmpty(root) || string.Equals(full, InstallKindDetector.NormalizeDirectory(root), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("A drive root cannot be used as an update directory.", paramName);
        if (!Directory.Exists(full))
            throw new DirectoryNotFoundException("Update directory does not exist.");
        return full;
    }
}
