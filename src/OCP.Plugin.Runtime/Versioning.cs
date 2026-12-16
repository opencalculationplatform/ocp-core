using System.Globalization;
using System.Text.RegularExpressions;

namespace OCP.Plugin.Runtime;

/// <summary>A semantic version, <c>major.minor.patch</c> with an optional <c>-prerelease</c> (build metadata after + is ignored).</summary>
public sealed partial record SemanticVersion(int Major, int Minor, int Patch, string? Prerelease = null) : IComparable<SemanticVersion>
{
    [GeneratedRegex(@"^(0|[1-9]\d{0,8})\.(0|[1-9]\d{0,8})\.(0|[1-9]\d{0,8})(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+[0-9A-Za-z.-]+)?$")]
    private static partial Regex Pattern();

    /// <summary>Reads a version such as <c>1.2.0</c> or <c>2.0.0-beta.1</c>.</summary>
    public static bool TryParse(string? text, out SemanticVersion version)
    {
        version = new SemanticVersion(0, 0, 0);
        if (text is null || Pattern().Match(text) is not { Success: true } match)
            return false;
        version = new SemanticVersion(
            int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture),
            int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture),
            int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture),
            match.Groups[4].Success ? match.Groups[4].Value : null);
        return true;
    }

    /// <summary>Reads a version.</summary>
    /// <exception cref="FormatException">It is not a semantic version.</exception>
    public static SemanticVersion Parse(string text) =>
        TryParse(text, out var version) ? version : throw new FormatException($"\"{text}\" is not a semantic version such as 1.2.0.");

    /// <summary>Orders by major, minor and patch; a prerelease comes before its release (1.0.0-beta &lt; 1.0.0).</summary>
    public int CompareTo(SemanticVersion? other)
    {
        if (other is null)
            return 1;
        var compared = (Major, Minor, Patch).CompareTo((other.Major, other.Minor, other.Patch));
        if (compared != 0)
            return compared;
        return (Prerelease, other.Prerelease) switch
        {
            (null, null) => 0,
            (null, _) => 1,
            (_, null) => -1,
            _ => ComparePrerelease(Prerelease, other.Prerelease),
        };
    }

    // Identifiers compared one by one: numbers numerically and below words, words by ordinal.
    private static int ComparePrerelease(string a, string b)
    {
        var left = a.Split('.');
        var right = b.Split('.');
        for (var i = 0; i < Math.Min(left.Length, right.Length); i++)
        {
            var leftNumber = int.TryParse(left[i], NumberStyles.None, CultureInfo.InvariantCulture, out var l);
            var rightNumber = int.TryParse(right[i], NumberStyles.None, CultureInfo.InvariantCulture, out var r);
            var compared = (leftNumber, rightNumber) switch
            {
                (true, true) => l.CompareTo(r),
                (true, false) => -1,
                (false, true) => 1,
                _ => string.CompareOrdinal(left[i], right[i]),
            };
            if (compared != 0)
                return compared;
        }
        return left.Length.CompareTo(right.Length);
    }

    /// <summary>True when <paramref name="a"/> is a later version than <paramref name="b"/>.</summary>
    public static bool operator >(SemanticVersion a, SemanticVersion b) => a.CompareTo(b) > 0;

    /// <summary>True when <paramref name="a"/> is an earlier version than <paramref name="b"/>.</summary>
    public static bool operator <(SemanticVersion a, SemanticVersion b) => a.CompareTo(b) < 0;

    /// <summary>True when <paramref name="a"/> is the same as or later than <paramref name="b"/>.</summary>
    public static bool operator >=(SemanticVersion a, SemanticVersion b) => a.CompareTo(b) >= 0;

    /// <summary>True when <paramref name="a"/> is the same as or earlier than <paramref name="b"/>.</summary>
    public static bool operator <=(SemanticVersion a, SemanticVersion b) => a.CompareTo(b) <= 0;

    /// <inheritdoc />
    public override string ToString() => Prerelease is null ? $"{Major}.{Minor}.{Patch}" : $"{Major}.{Minor}.{Patch}-{Prerelease}";
}

/// <summary>
/// The versions a dependency accepts: <c>1.2.0</c> (exactly that), <c>&gt;=1.2.0</c> (that or later),
/// or <c>^1.2.0</c> (that or later within major version 1; <c>^0.3.0</c> stays within 0.3).
/// </summary>
public sealed record VersionRange(string Operator, SemanticVersion Version)
{
    /// <summary>Reads a range; null when it is not one of the forms above.</summary>
    public static VersionRange? TryParse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var trimmed = text.Trim();
        var (op, rest) = trimmed.StartsWith(">=", StringComparison.Ordinal) ? (">=", trimmed[2..])
            : trimmed.StartsWith('^') ? ("^", trimmed[1..])
            : ("=", trimmed);
        return SemanticVersion.TryParse(rest.Trim(), out var version) ? new VersionRange(op, version) : null;
    }

    /// <summary>Whether <paramref name="version"/> is in the range.</summary>
    public bool Includes(SemanticVersion version) => Operator switch
    {
        ">=" => version >= Version,
        "^" => version >= Version && (Version.Major > 0
            ? version.Major == Version.Major
            : version.Major == 0 && version.Minor == Version.Minor),
        _ => version.CompareTo(Version) == 0,
    };

    /// <inheritdoc />
    public override string ToString() => Operator == "=" ? Version.ToString() : Operator + Version;
}
