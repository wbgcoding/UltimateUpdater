using System.Globalization;
using System.Text.RegularExpressions;

namespace UltimateUpdater.Services.Scan;

/// <summary>Tells a jump to a new main version number ("3.9.1" to "4.0.0") from an ordinary update.</summary>
internal static partial class VersionJump
{
    /// <summary>A first number from this on is a year ("2024.1"), which says nothing about a big change.</summary>
    private const int FirstYearLikeNumber = 1900;

    [GeneratedRegex(@"^\d+(\.\d+)+")]
    private static partial Regex DottedVersion();

    /// <summary>
    /// True when the first number of <paramref name="available"/> is higher than the one of <paramref name="installed"/>.
    /// Both must be dotted numbers (a leading "v" is ignored): a lone number ("117") or text never counts, and
    /// neither does a year-style first number ("2025.1").
    /// </summary>
    public static bool IsMajorJump(string? installed, string? available)
    {
        if (!TryReadFirstNumber(installed, out var from) || !TryReadFirstNumber(available, out var to))
            return false;

        return to > from && from < FirstYearLikeNumber && to < FirstYearLikeNumber;
    }

    private static bool TryReadFirstNumber(string? version, out int first)
    {
        first = 0;
        var text = version?.Trim();
        if (string.IsNullOrEmpty(text))
            return false;

        if (text[0] is 'v' or 'V')
            text = text[1..];

        if (!DottedVersion().IsMatch(text))
            return false;

        var dot = text.IndexOf('.');
        return int.TryParse(text.AsSpan(0, dot), NumberStyles.None, CultureInfo.InvariantCulture, out first);
    }
}
