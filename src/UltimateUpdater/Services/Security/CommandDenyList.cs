using System.IO;
using System.Text.RegularExpressions;

namespace UltimateUpdater.Services.Security;

/// <summary>
/// Hard defense-in-depth for <see cref="ProcessRunner"/>: this app must never issue a command that
/// deletes Windows system files, full stop. Every current caller already only
/// issues package-manager-style commands, so this should never actually trigger; it exists for the
/// hypothetical future caller or a bug that hands it something it should not. Checked regardless of
/// caller or elevation.
/// Deliberately NOT a general malware/command scanner: only a specific named list (format/
/// partition a drive, touch boot config, disable Defender, delete inside the Windows system directory)
/// plus a shadow-copy wipe (ransomware's own opening move). Pattern-matching arbitrary command lines is
/// inherently incomplete; this is a backstop on top of the argument-array/no-shell design, not a
/// replacement for it.
/// </summary>
public static class CommandDenyList
{
    /// <summary>Executables this app has no legitimate reason to ever launch, denied regardless of arguments.</summary>
    private static readonly HashSet<string> AlwaysDeniedStems = new(StringComparer.OrdinalIgnoreCase)
    {
        "format", "diskpart", "bcdedit", "bootrec", "bootcfg", "vssadmin",
    };

    private static readonly string[] PowerShellHosts = ["powershell", "pwsh"];

    /// <summary>Extensions Windows resolves for a bare command name, stripped before matching.</summary>
    private static readonly string[] LaunchableExtensions = [".exe", ".com", ".bat", ".cmd"];

    private static readonly string[] DefenderDisableMarkers =
    [
        "disablerealtimemonitoring", "disableioavprotection", "disableantispyware",
        "disableantivirus", "disablebehaviormonitoring", "disablescriptscanning",
        "windows defender", "windefend",
    ];

    /// <summary>
    /// True when this command must be refused. <paramref name="reason"/> is English, safe to log or show
    /// raw (SECURITY.md: no user paths or secrets in it beyond the executable name itself).
    /// </summary>
    public static bool IsDenied(string fileName, IReadOnlyList<string> arguments, out string reason)
    {
        var baseName = SafeFileName(fileName);
        var stem = NormalizedStem(fileName);

        if (AlwaysDeniedStems.Contains(stem))
        {
            reason = $"'{baseName}' has no legitimate use in this app and is refused outright.";
            return true;
        }

        var joinedArguments = string.Join(' ', arguments).ToLowerInvariant();

        var isPowerShell = IsPowerShellHost(stem);

        if (isPowerShell || string.Equals(stem, "sc", StringComparison.OrdinalIgnoreCase))
        {
            if (DefenderDisableMarkers.Any(joinedArguments.Contains)
                && (joinedArguments.Contains("disable") || joinedArguments.Contains("stop")
                    || joinedArguments.Contains("config") || joinedArguments.Contains("delete")))
            {
                reason = "the command line would disable, stop or delete Windows Defender.";
                return true;
            }
        }

        // cmd.exe: rd, rmdir, del and erase are its own verbs (no PowerShell host involved), so a command
        // line handed to "cmd /c" is judged the same way.
        var isCmd = string.Equals(stem, "cmd", StringComparison.OrdinalIgnoreCase);

        if ((isPowerShell && LooksLikeSystemDirectoryDeletion(joinedArguments))
            || (isCmd && LooksLikeSystemDirectoryDeletion(NormalizeCmdLine(joinedArguments))))
        {
            reason = "the command line deletes inside the Windows system directory.";
            return true;
        }

        reason = string.Empty;
        return false;
    }

    /// <summary>
    /// The extra check for a command an elevated process is about to start: a PowerShell host handed an
    /// encoded command (-EncodedCommand or any prefix PowerShell accepts for it, also behind "cmd /c") is
    /// refused, because its base64 body hides the script from <see cref="IsDenied"/>. The app itself never
    /// passes one; only a third-party uninstall string could, and that one then fails with this reason.
    /// </summary>
    public static bool IsDeniedWhenElevated(string fileName, IReadOnlyList<string> arguments, out string reason)
    {
        var tokens = new List<string> { fileName };
        foreach (var argument in arguments)
            tokens.AddRange(argument.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        var afterPowerShell = false;
        foreach (var token in tokens)
        {
            if (!afterPowerShell)
            {
                afterPowerShell = IsPowerShellHost(NormalizedStem(token.Replace("^", string.Empty)));
                continue;
            }

            var name = SwitchName(token);
            if (name is null)
                continue;

            if (name == "ec" || "encodedcommand".StartsWith(name, StringComparison.Ordinal))
            {
                reason = "an elevated PowerShell command with an encoded script is refused.";
                return true;
            }

            // Everything after -Command / -File belongs to the script, whose own parameters (Select-String -e)
            // are not the host's.
            if ("command".StartsWith(name, StringComparison.Ordinal) || "file".StartsWith(name, StringComparison.Ordinal)
                || name is "cwa" or "commandwithargs")
                afterPowerShell = false;
        }

        reason = string.Empty;
        return false;
    }

    /// <summary>A host parameter's name, lower case, without its "-", "--" or "/" and a value glued on with
    /// ":"; null for a token that is no parameter. PowerShell binds any unambiguous prefix ("-e" alone
    /// already means -EncodedCommand, "-ec" is its alias), so the caller matches prefixes.</summary>
    private static string? SwitchName(string token)
    {
        var name = token.Trim('"', '\'').Replace("^", string.Empty);
        if (name.StartsWith("--", StringComparison.Ordinal))
            name = name[2..];
        else if (name.StartsWith('-') || name.StartsWith('/'))
            name = name[1..];
        else
            return null;

        var colon = name.IndexOf(':');
        if (colon >= 0)
            name = name[..colon];

        return name.Length == 0 ? null : name.ToLowerInvariant();
    }

    private static bool IsPowerShellHost(string stem) =>
        PowerShellHosts.Contains(stem, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The name Windows would end up launching, minus its launchable extension: the deny check runs on
    /// the caller's raw name before any PATH/PATHEXT resolution, so "diskpart", "diskpart.exe.",
    /// "diskpart.exe::$DATA" must all collapse to "diskpart".
    /// </summary>
    private static string NormalizedStem(string fileName)
    {
        var name = SafeFileName(fileName.Trim().Trim('"')).Trim().Trim('"');
        var colon = name.IndexOf(':');
        if (colon >= 0)
            name = name[..colon];
        name = name.TrimEnd('.', ' ');

        var extension = Path.GetExtension(name);
        if (extension.Length == 0)
            return name;

        return LaunchableExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase)
            ? Path.GetFileNameWithoutExtension(name)
            : name;
    }

    /// <summary>"cmd /cdel x" is valid (the switch needs no space before the command) and cmd drops a caret
    /// before any character, so "d^el" is "del": both are undone so the verb is seen as a whole word.</summary>
    private static string NormalizeCmdLine(string joinedArgumentsLower) =>
        CmdSwitchGluedToCommand.Replace(joinedArgumentsLower.Replace("^", string.Empty), "/$1 ");

    private static readonly Regex CmdSwitchGluedToCommand = new(
        @"(?<![^\s/])/([ck])(?=[^\s])",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>The short delete verbs (and aliases), matched only as whole words so "-rm" or "form" never count.</summary>
    private static readonly Regex ShortDeleteVerb = new(
        @"(?<![\w-])(?:rm|ri|del|erase|rd)(?![\w-])",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>Spellings of the Windows folder that are not its literal expanded path.</summary>
    private static readonly string[] WindowsFolderSpellings =
        [@"c:\windows", "$env:windir", "$env:systemroot", "${env:windir}", "${env:systemroot}", "%windir%", "%systemroot%", @"%systemdrive%\windows"];

    /// <summary>
    /// "remove-item"/"del"/"rd"/"rm"/"ri"/"erase" (or the long forms) together with a path that resolves
    /// under %WINDIR%, in backslash or forward-slash spelling or through the windir/systemroot variables.
    /// Both halves have to be present. "remove-item" alone matches any ordinary cleanup
    /// command this app legitimately never issues anyway, so this only fires on the combination.
    /// </summary>
    private static bool LooksLikeSystemDirectoryDeletion(string joinedArgumentsLower)
    {
        var hasDeleteVerb = joinedArgumentsLower.Contains("remove-item")
            || joinedArgumentsLower.Contains("remove-container") || joinedArgumentsLower.Contains("rmdir")
            || ShortDeleteVerb.IsMatch(joinedArgumentsLower);

        if (!hasDeleteVerb)
            return false;

        var normalized = joinedArgumentsLower.Replace('/', '\\');
        var windir = Environment.GetFolderPath(Environment.SpecialFolder.Windows).ToLowerInvariant();
        return normalized.Contains(windir) || WindowsFolderSpellings.Any(normalized.Contains);
    }

    private static string SafeFileName(string path)
    {
        try
        {
            return Path.GetFileName(path);
        }
        catch (ArgumentException)
        {
            return path;
        }
    }
}

/// <summary>Thrown when <see cref="CommandDenyList"/> refuses a command. Never caught to "route around" it.</summary>
public sealed class DeniedCommandException(string reason) : Exception($"Refusing to run this command: {reason}");
