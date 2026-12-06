using System.Text;

namespace UltimateUpdater.Services.Uninstall;

/// <summary>
/// The Windows spelling of an install folder as an installer wrote it into the registry: some launchers store
/// "D:/Games/Name/", others a quoted path with a trailing backslash. Display, folder matching and leftover claims
/// all work on the one form.
/// </summary>
public static class InstallPath
{
    /// <summary>
    /// A local drive path or a UNC path with whitespace and quotes trimmed, every "/" turned into "\", doubled
    /// separators collapsed (a UNC path keeps its leading two) and the trailing separator dropped except on a drive
    /// root. Anything else (empty, a URI, a relative path) comes back unchanged.
    /// </summary>
    public static string Normalize(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return value ?? string.Empty;

        var text = value.Trim().Trim('"').Trim();
        var drive = text.Length >= 3 && char.IsAsciiLetter(text[0]) && text[1] == ':' && IsSeparator(text[2]);
        var unc = text.Length >= 2 && IsSeparator(text[0]) && IsSeparator(text[1]);
        if (!drive && !unc)
            return value;

        var builder = new StringBuilder(text.Length);
        var start = 0;
        if (unc)
        {
            builder.Append("\\\\");
            while (start < text.Length && IsSeparator(text[start]))
                start++;
        }

        var lastWasSeparator = false;
        for (var i = start; i < text.Length; i++)
        {
            var c = text[i];
            if (IsSeparator(c))
            {
                if (!lastWasSeparator)
                    builder.Append('\\');
                lastWasSeparator = true;
            }
            else
            {
                builder.Append(c);
                lastWasSeparator = false;
            }
        }

        var result = builder.ToString();
        var driveRoot = drive && result.Length == 3;
        var bare = result.Length > 2 && result[^1] == '\\';
        return bare && !driveRoot ? result[..^1] : result;
    }

    private static bool IsSeparator(char c) => c is '\\' or '/';
}
