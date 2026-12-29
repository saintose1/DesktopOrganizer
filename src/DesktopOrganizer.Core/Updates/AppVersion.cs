using System.Globalization;

namespace DesktopOrganizer.Core.Updates;

/// <summary>Strict semantic version (Major.Minor.Patch) used to compare application releases.</summary>
public readonly record struct AppVersion : IComparable<AppVersion>
{
    public const int MaxComponent = 999_999;

    public int Major { get; }
    public int Minor { get; }
    public int Patch { get; }

    public AppVersion(int major, int minor, int patch)
    {
        if (major < 0 || major > MaxComponent) throw new ArgumentOutOfRangeException(nameof(major));
        if (minor < 0 || minor > MaxComponent) throw new ArgumentOutOfRangeException(nameof(minor));
        if (patch < 0 || patch > MaxComponent) throw new ArgumentOutOfRangeException(nameof(patch));
        Major = major;
        Minor = minor;
        Patch = patch;
    }

    public string TagName => $"v{Major}.{Minor}.{Patch}";

    public override string ToString() => $"{Major}.{Minor}.{Patch}";

    public int CompareTo(AppVersion other)
    {
        var cmp = Major.CompareTo(other.Major);
        if (cmp != 0) return cmp;
        cmp = Minor.CompareTo(other.Minor);
        return cmp != 0 ? cmp : Patch.CompareTo(other.Patch);
    }

    public static bool operator <(AppVersion left, AppVersion right) => left.CompareTo(right) < 0;
    public static bool operator >(AppVersion left, AppVersion right) => left.CompareTo(right) > 0;
    public static bool operator <=(AppVersion left, AppVersion right) => left.CompareTo(right) <= 0;
    public static bool operator >=(AppVersion left, AppVersion right) => left.CompareTo(right) >= 0;

    /// <summary>
    /// Parses a stable semantic version such as "0.8.0", "v0.8.0", or "0.8.0+commit".
    /// Prerelease tags (containing '-') are rejected.
    /// </summary>
    public static bool TryParse(string? raw, out AppVersion version, bool allowFourPart = false)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        var span = raw.AsSpan().Trim();
        if (span.Length > 0 && (span[0] == 'v' || span[0] == 'V'))
            span = span[1..];

        var plus = span.IndexOf('+');
        if (plus >= 0) span = span[..plus];

        if (span.IsEmpty || span.Contains('-')) return false;

        Span<Range> ranges = stackalloc Range[5];
        var count = span.Split(ranges, '.');
        if (count != 3 && !(allowFourPart && count == 4)) return false;

        if (!TryParseComponent(span[ranges[0]], out var major) ||
            !TryParseComponent(span[ranges[1]], out var minor) ||
            !TryParseComponent(span[ranges[2]], out var patch))
            return false;

        if (count == 4 && (!TryParseComponent(span[ranges[3]], out var revision) || revision != 0))
            return false;

        version = new AppVersion(major, minor, patch);
        return true;
    }

    public static AppVersion FromSystemVersion(Version? version) => version is null
        ? new AppVersion(0, 0, 0)
        : new AppVersion(
            Math.Clamp(version.Major, 0, MaxComponent),
            Math.Clamp(version.Minor, 0, MaxComponent),
            Math.Clamp(version.Build < 0 ? 0 : version.Build, 0, MaxComponent));

    private static bool TryParseComponent(ReadOnlySpan<char> part, out int value)
    {
        value = 0;
        if (part.IsEmpty || part.Length > 6) return false;
        if (part.Length > 1 && part[0] == '0') return false;
        foreach (var ch in part)
        {
            if (ch < '0' || ch > '9') return false;
        }
        return int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value <= MaxComponent;
    }
}
