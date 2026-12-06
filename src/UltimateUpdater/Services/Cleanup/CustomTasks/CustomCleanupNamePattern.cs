using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace UltimateUpdater.Services.Cleanup.CustomTasks;

public static class CustomCleanupNamePattern
{
    private const int MaxNameLength = 120;
    private static readonly char[] InvalidChars = Path.GetInvalidFileNameChars();
    private static readonly Regex TokenPattern = new(@"\{(?:name|ext|dd|MM|yyyy|yy|HH|mm|task)\}", RegexOptions.CultureInvariant);

    public static IReadOnlyList<string> Tokens { get; } = Array.AsReadOnly(
        new[] { "{name}", "{ext}", "{dd}", "{MM}", "{yyyy}", "{yy}", "{HH}", "{mm}", "{task}" });

    public static string Render(string pattern, string baseName, DateTime now) =>
        Render(pattern, baseName, now, string.Empty, zip: false, wholeTask: false);

    internal static string Render(string pattern, string baseName, DateTime now, string taskName, bool zip, bool wholeTask)
    {
        var name = wholeTask ? baseName : Path.GetFileNameWithoutExtension(baseName);
        var extension = wholeTask ? string.Empty : Path.GetExtension(baseName);
        var rendered = TokenPattern.Replace(pattern, match => match.Value switch
        {
            "{name}" => name,
            "{ext}" => extension,
            "{task}" => taskName,
            _ => now.ToString(match.Value[1..^1], CultureInfo.InvariantCulture)
        });

        var safe = new string(rendered.Select(c => Array.IndexOf(InvalidChars, c) >= 0 ? '_' : c).ToArray()).TrimEnd(' ', '.');
        if (safe.Length == 0)
            safe = "_";
        if (IsDeviceName(safe))
            safe = "_" + safe;

        if (!zip)
            return Truncate(safe, MaxNameLength);

        if (safe.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            return Truncate(safe[..^4], MaxNameLength-4) + safe[^4..];
        return Truncate(safe, MaxNameLength-4) + ".zip";
    }

    internal static string WithCounter(string name, int count, int limit)
    {
        var extension = Path.GetExtension(name);
        var suffix = $" ({count.ToString(CultureInfo.InvariantCulture)})";
        // Plain moves can have extensions long enough to leave no space for a suffix.
        extension = extension[..Math.Min(extension.Length, limit-suffix.Length-1)].TrimEnd(' ', '.');
        return Truncate(Path.GetFileNameWithoutExtension(name), limit-suffix.Length-extension.Length) + suffix + extension;
    }

    private static string Truncate(string value, int limit)
    {
        var length = Math.Min(value.Length, limit);
        if (length > 0 && char.IsHighSurrogate(value[length-1]))
            length--;
        var result = value[..length].TrimEnd(' ', '.');
        return result.Length == 0 ? "_" : result;
    }

    private static bool IsDeviceName(string name)
    {
        var stem = name.Split('.', 2)[0].TrimEnd(' ').ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) &&
                "123456789¹²³".Contains(stem[3]));
    }
}
