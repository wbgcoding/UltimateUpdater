using UltimateUpdater.Services.Platform;

namespace UltimateUpdater.Services.Cleanup;

/// <summary>
/// What a registry restore may write, in one place so the app (which filters before the pipe) and the elevated
/// worker (which re-validates every record) apply the same rules. Only keys strictly below an Uninstall root, only
/// plain value types, only within the size caps; anything else is refused with its own reason.
/// </summary>
internal static class CleanupRestoreRules
{
    /// <summary>The most keys one restore job carries; the rest wait for the next restore (what exists is skipped then).</summary>
    public const int MaxKeys = 500;

    /// <summary>The most value bytes one job carries in total (the pipe line is limited to 2 MiB once encoded).</summary>
    public const int MaxTotalDataBytes = 768 * 1024;

    public const int MaxValueBytes = 128 * 1024;

    public const int MaxValuesPerKey = 256;

    public const int MaxNameChars = 255;

    public const int MaxDepthBelowRoot = 4;

    private static readonly uint[] AllowedTypes =
    [
        1, // REG_SZ
        2, // REG_EXPAND_SZ
        3, // REG_BINARY
        4, // REG_DWORD
        7, // REG_MULTI_SZ
        11, // REG_QWORD
    ];

    public static bool IsAllowedType(uint type) => Array.IndexOf(AllowedTypes, type) >= 0;

    /// <summary>
    /// Why a key path may not be written, or null when it lies strictly below an Uninstall root. The path must be
    /// in the short hive form, every segment non-empty, printable and short, and the key must not be the root itself.
    /// </summary>
    public static string? KeyPathRefusal(string? keyPath)
    {
        if (string.IsNullOrWhiteSpace(keyPath))
            return "the key path is empty";

        string? matched = null;
        foreach (var root in WindowsRegistryRoots.Uninstall)
        {
            if (keyPath.StartsWith(root + @"\", StringComparison.OrdinalIgnoreCase))
            {
                matched = root;
                break;
            }
        }

        if (matched is null)
            return "the key is not below an uninstall list";

        var segments = keyPath[(matched.Length + 1)..].Split('\\');
        if (segments.Length > MaxDepthBelowRoot)
            return "the key is nested too deeply";

        foreach (var segment in segments)
        {
            if (segment.Length == 0 || segment.Length > MaxNameChars)
                return "the key path has an empty or oversized part";

            if (segment is "." or "..")
                return "the key path has a relative part";

            foreach (var c in segment)
            {
                if (char.IsControl(c))
                    return "the key path has a control character";
            }
        }

        return null;
    }

    /// <summary>Why one value may not be written, or null.</summary>
    public static string? ValueRefusal(RestoreValueDto value)
    {
        if (!IsAllowedType(value.Type))
            return $"the value type {value.Type} is not restored";

        if (value.Name.Length > MaxNameChars || value.Name.Contains('\0'))
            return "a value name is not valid";

        if (value.Data.Length > MaxValueBytes)
            return "a value is too large";

        return null;
    }

    /// <summary>The parent key's path (the key without its last segment).</summary>
    public static string ParentOf(string keyPath) => keyPath[..keyPath.LastIndexOf('\\')];

    public static int DepthOf(string keyPath) => keyPath.Count(c => c == '\\');
}
