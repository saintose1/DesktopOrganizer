using System.Globalization;
using System.Text;
using System.Text.Json;

namespace DesktopOrganizer.Core.Updates;

/// <summary>
/// Pure parser and validator for GitHub Releases API payloads and DesktopOrganizer provenance manifests.
/// </summary>
public static class GitHubReleaseParser
{
    public const string RepositoryOwner = "saintose1";
    public const string RepositoryName = "DesktopOrganizer";
    public const string LatestReleaseApiUrl = $"https://api.github.com/repos/{RepositoryOwner}/{RepositoryName}/releases/latest";
    public const string ReleasesPageUrl = $"https://github.com/{RepositoryOwner}/{RepositoryName}/releases";

    private const int MaxNotesLength = 8_000;

    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        MaxDepth = 16,
        CommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false
    };

    private static readonly HashSet<string> TrustedHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "api.github.com",
        "github.com",
        "release-assets.githubusercontent.com",
        "objects.githubusercontent.com",
        "github-releases.githubusercontent.com"
    };

    public static bool IsTrustedGitHubUri(Uri? uri) =>
        uri is { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true, HostNameType: UriHostNameType.Dns } &&
        string.IsNullOrEmpty(uri.UserInfo) &&
        TrustedHosts.Contains(uri.Host);

    public static bool IsTrustedRepositoryPageUri(Uri? uri) =>
        IsTrustedGitHubUri(uri) &&
        string.Equals(uri!.Host, "github.com", StringComparison.OrdinalIgnoreCase) &&
        uri.AbsolutePath.StartsWith($"/{RepositoryOwner}/{RepositoryName}/", StringComparison.OrdinalIgnoreCase);

    /// <summary>Validates either a raw 64-char hex SHA-256 or a GitHub "sha256:..." digest.</summary>
    public static string? ParseSha256(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var span = raw.AsSpan().Trim();
        if (span.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
            span = span["sha256:".Length..];
        if (span.Length != 64) return null;
        Span<char> normalized = stackalloc char[64];
        for (var i = 0; i < 64; i++)
        {
            var ch = span[i];
            if (ch is >= '0' and <= '9') normalized[i] = ch;
            else if (ch is >= 'a' and <= 'f') normalized[i] = (char)(ch - 'a' + 'A');
            else if (ch is >= 'A' and <= 'F') normalized[i] = ch;
            else return null;
        }
        return new string(normalized);
    }

    public static UpdateRelease? ParseLatestRelease(ReadOnlySpan<byte> utf8Json)
    {
        if (utf8Json.IsEmpty)
            throw new UpdateException(UpdateFailureKind.InvalidResponse, "Empty release response.");

        try
        {
            using var document = JsonDocument.Parse(utf8Json.ToArray(), DocumentOptions);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new UpdateException(UpdateFailureKind.InvalidResponse, "Release payload must be an object.");

            if (TryGetBool(root, "draft") == true || TryGetBool(root, "prerelease") == true)
                return null;

            var tagName = TryGetString(root, "tag_name")?.Trim();
            if (string.IsNullOrEmpty(tagName) || !tagName.StartsWith('v') || !AppVersion.TryParse(tagName, out var version))
                throw new UpdateException(UpdateFailureKind.InvalidResponse, "Release tag is not a valid stable version.");

            if (!string.Equals(tagName, version.TagName, StringComparison.Ordinal))
                throw new UpdateException(UpdateFailureKind.InvalidResponse, "Release tag is not canonical.");

            var title = TryGetString(root, "name")?.Trim();
            if (string.IsNullOrEmpty(title)) title = tagName;

            var notes = TryGetString(root, "body")?.Trim() ?? "";
            if (notes.Length > MaxNotesLength) notes = notes[..MaxNotesLength];

            var htmlUrl = TryParseUri(TryGetString(root, "html_url"));
            if (!IsTrustedRepositoryPageUri(htmlUrl))
                htmlUrl = new Uri($"{ReleasesPageUrl}/tag/{version.TagName}");

            DateTimeOffset? publishedAt = null;
            if (TryGetString(root, "published_at") is { } publishedText &&
                DateTimeOffset.TryParse(publishedText, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsedDate))
                publishedAt = parsedDate;

            var expectedInstaller = $"DesktopOrganizer-{version}-setup.exe";
            var expectedPortable = $"DesktopOrganizer-{version}-win-x64.zip";
            var expectedProvenance = $"DesktopOrganizer-{version}-provenance.json";

            UpdateAsset? installer = null;
            UpdateAsset? portable = null;
            Uri? provenanceUrl = null;

            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    if (asset.ValueKind != JsonValueKind.Object) continue;
                    var name = TryGetString(asset, "name")?.Trim();
                    var downloadUrl = TryParseUri(TryGetString(asset, "browser_download_url"));
                    if (string.IsNullOrEmpty(name) || !IsTrustedGitHubUri(downloadUrl)) continue;

                    var size = TryGetLong(asset, "size") ?? 0;
                    if (size < 0) continue;

                    var digest = ParseSha256(TryGetString(asset, "digest"));

                    if (string.Equals(name, expectedInstaller, StringComparison.Ordinal))
                        installer = new UpdateAsset(name, downloadUrl!, size, digest);
                    else if (string.Equals(name, expectedPortable, StringComparison.Ordinal))
                        portable = new UpdateAsset(name, downloadUrl!, size, digest);
                    else if (string.Equals(name, expectedProvenance, StringComparison.Ordinal))
                        provenanceUrl = downloadUrl;
                }
            }

            return new UpdateRelease(version, tagName, title, notes, htmlUrl!, publishedAt, installer, portable, provenanceUrl);
        }
        catch (UpdateException) { throw; }
        catch (JsonException error)
        {
            throw new UpdateException(UpdateFailureKind.InvalidResponse, "Invalid release JSON.", error);
        }
    }

    /// <summary>
    /// Validates a release provenance JSON manifest and reconciles expected SHA-256 digests.
    /// Throws <see cref="UpdateException"/> with <see cref="UpdateFailureKind.HashMismatch"/> on conflicting hashes.
    /// </summary>
    public static UpdateRelease ApplyProvenance(UpdateRelease release, ReadOnlySpan<byte> utf8Json)
    {
        if (utf8Json.IsEmpty)
            throw new UpdateException(UpdateFailureKind.InvalidResponse, "Empty provenance manifest.");

        try
        {
            using var document = JsonDocument.Parse(utf8Json.ToArray(), DocumentOptions);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new UpdateException(UpdateFailureKind.InvalidResponse, "Provenance payload must be an object.");

            var versionText = TryGetString(root, "version")?.Trim();
            if (!AppVersion.TryParse(versionText, out var manifestVersion) || manifestVersion != release.Version)
                throw new UpdateException(UpdateFailureKind.InvalidResponse, "Provenance version does not match release.");

            var hookSha256 = ParseSha256(TryGetString(root, "hook"));
            var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
            if (root.TryGetProperty("files", out var files) && files.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in files.EnumerateArray())
                {
                    if (entry.ValueKind != JsonValueKind.Object) continue;
                    var name = TryGetString(entry, "name")?.Trim();
                    var sha = ParseSha256(TryGetString(entry, "sha256"));
                    if (!string.IsNullOrEmpty(name) && sha is not null)
                        hashes[name] = sha;
                }
            }

            var installer = ReconcileAsset(release.InstallerAsset, hashes);
            var portable = ReconcileAsset(release.PortableAsset, hashes);

            return release with
            {
                InstallerAsset = installer,
                PortableAsset = portable,
                ExpectedHookSha256 = hookSha256
            };
        }
        catch (UpdateException) { throw; }
        catch (JsonException error)
        {
            throw new UpdateException(UpdateFailureKind.InvalidResponse, "Invalid provenance JSON.", error);
        }
    }

    public static string SummarizeReleaseNotes(string? notes, int maxLength = 360)
    {
        if (string.IsNullOrWhiteSpace(notes) || maxLength <= 0) return "";
        var builder = new StringBuilder();
        using var reader = new StringReader(notes);
        var lineCount = 0;
        while (reader.ReadLine() is { } rawLine)
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith("<!--", StringComparison.Ordinal) || line.StartsWith("---", StringComparison.Ordinal))
                continue;

            while (line.StartsWith('#')) line = line[1..].TrimStart();
            line = line.Replace("**", "", StringComparison.Ordinal).Replace("__", "", StringComparison.Ordinal).Trim();
            if (line.Length == 0) continue;

            if (builder.Length > 0) builder.Append('\n');
            builder.Append(line);
            if (++lineCount >= 5 || builder.Length >= maxLength) break;
        }

        var result = builder.ToString().Trim();
        if (result.Length > maxLength)
            result = result[..(maxLength - 1)].TrimEnd() + "…";
        return result;
    }

    private static UpdateAsset? ReconcileAsset(UpdateAsset? asset, Dictionary<string, string> hashes)
    {
        if (asset is null) return null;
        if (!hashes.TryGetValue(asset.Name, out var provenanceHash)) return asset;
        if (asset.ExpectedSha256 is not null && !string.Equals(asset.ExpectedSha256, provenanceHash, StringComparison.Ordinal))
            throw new UpdateException(UpdateFailureKind.HashMismatch, "Release asset hash conflicts with provenance manifest.");
        return asset with { ExpectedSha256 = provenanceHash };
    }

    private static string? TryGetString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool? TryGetBool(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : null;

    private static long? TryGetLong(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number)
            ? number
            : null;

    private static Uri? TryParseUri(string? raw) =>
        !string.IsNullOrWhiteSpace(raw) && Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var uri) ? uri : null;
}
