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

        // The hive prefix is matched exactly as the registry store dispatches on it (ordinal, upper case), so the
        // path that is approved is the path that is opened; only the part below it is compared case-insensitively.
        if (!keyPath.StartsWith(@"HKLM\", StringComparison.Ordinal) && !keyPath.StartsWith(@"HKCU\", StringComparison.Ordinal))
            return "the key is not below an uninstall list";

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

        return ShapeRefusal(value.Type, value.Data);
    }

    /// <summary>
    /// The bytes must have the shape of their type: a DWORD is four and a QWORD eight bytes, a string is whole
    /// UTF-16 characters ending in its terminator, a multi-string ends in the double terminator. Binary is free.
    /// </summary>
    internal static string? ShapeRefusal(uint type, byte[] data)
    {
        switch (type)
        {
            case 4 when data.Length != 4:
                return "a DWORD value does not have four bytes";
            case 11 when data.Length != 8:
                return "a QWORD value does not have eight bytes";
            case 1 or 2 when data.Length < 2 || data.Length % 2 != 0 || !EndsWithZeros(data, 2):
                return "a text value is not a terminated string";
            case 7 when data.Length < 2 || data.Length % 2 != 0 || !EndsWithZeros(data, data.Length == 2 ? 2 : 4):
                return "a multi-string value is not terminated";
            default:
                return null;
        }
    }

    private static bool EndsWithZeros(byte[] data, int count)
    {
        if (data.Length < count)
            return false;

        for (var i = data.Length - count; i < data.Length; i++)
        {
            if (data[i] != 0)
                return false;
        }

        return true;
    }

    /// <summary>The parent key's path (the key without its last segment).</summary>
    public static string ParentOf(string keyPath) => keyPath[..keyPath.LastIndexOf('\\')];

    /// <summary>
    /// The Uninstall entry a key belongs to: the key itself when it sits directly below an Uninstall root, else its
    /// ancestor that does; null when the path is not below one of the roots. A key deeper than the entry may only be
    /// restored together with an entry that is created in the same run, never inside one that exists.
    /// </summary>
    public static string? EntryOf(string keyPath)
    {
        foreach (var root in WindowsRegistryRoots.Uninstall)
        {
            if (!keyPath.StartsWith(root + @"\", StringComparison.OrdinalIgnoreCase))
                continue;

            var next = keyPath.IndexOf('\\', root.Length + 1);
            return next < 0 ? keyPath : keyPath[..next];
        }

        return null;
    }

    public static int DepthOf(string keyPath) => keyPath.Count(c => c == '\\');
}
