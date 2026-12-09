using System.IO;

namespace UltimateUpdater.Services.Startup;

/// <summary>
/// The spelling rules for what the startup folder editor accepts, shared by the app (which checks before it acts) and
/// the elevated worker (which checks again and never trusts the app's check).
/// </summary>
internal static class StartupFolderRules
{
    /// <summary>The longest shortcut name without its extension.</summary>
    internal const int MaxBaseNameLength = 120;

    internal const int MaxArgumentsLength = 1024;
    internal const int MaxTargetLength = 520;

    /// <summary>The file types <see cref="StartupAppReader"/> lists from a startup folder.</summary>
    internal static readonly string[] Extensions = [".lnk", ".url", ".exe", ".bat", ".cmd"];

    /// <summary>True for a name that is a direct child of a folder: no separator, no relative part, no reserved character.</summary>
    internal static bool IsPlainName(string? name) =>
        name is { Length: > 0 } && StartupChanger.IsPlainFileName(name)
        && !name.Any(char.IsControl) && !name.Contains(':') && !name.Contains('/');

    /// <summary>The extension of a startup folder file when it is one the editor handles; otherwise null.</summary>
    internal static string? ExtensionOf(string name) =>
        Extensions.FirstOrDefault(e => name.EndsWith(e, StringComparison.OrdinalIgnoreCase));

    /// <summary>A new name without its extension: plain, at most 120 characters, not made of blanks.</summary>
    internal static bool IsValidBaseName(string? baseName) =>
        baseName is { Length: > 0 and <= MaxBaseNameLength } && !string.IsNullOrWhiteSpace(baseName) && IsPlainName(baseName)
        && !baseName.EndsWith('.') && !baseName.EndsWith(' ');

    /// <summary>The file name a rename may reach: the old extension stays and the base name follows the name rules.</summary>
    internal static bool IsValidRename(string oldName, string? newName)
    {
        if (newName is null || ExtensionOf(oldName) is not { } extension
            || !newName.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // The extension is the old one, spelled as the old name spells it, so a rename never changes the file type.
        var oldExtension = oldName[^extension.Length..];
        return newName.EndsWith(oldExtension, StringComparison.Ordinal)
            && IsValidBaseName(newName[..^extension.Length]);
    }

    /// <summary>An absolute path of a local drive ("C:\..."), at most 520 characters, no control character; never a UNC path.</summary>
    internal static bool IsValidTargetSpelling(string? target) =>
        target is { Length: > 3 and <= MaxTargetLength } && !target.Any(char.IsControl) && !target.Contains('"')
        && !target.StartsWith(@"\\", StringComparison.Ordinal) && !target.StartsWith("//", StringComparison.Ordinal)
        && Path.IsPathFullyQualified(target) && char.IsAsciiLetter(target[0]) && target[1] == ':' && target[2] == '\\'
        && target[^1] is not ('\\' or ' ' or '.') && target.Split('\\').All(part => part is not ("." or ".."));

    internal static bool IsValidArguments(string? arguments) =>
        arguments is null || (arguments.Length <= MaxArgumentsLength && !arguments.Any(char.IsControl));
}
