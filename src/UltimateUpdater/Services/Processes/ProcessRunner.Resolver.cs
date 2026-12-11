using System.IO;
using Microsoft.Win32.SafeHandles;

namespace UltimateUpdater.Services.Processes;

public static partial class ProcessRunner
{
    /// <summary>True if the executable resolves on PATH (or is an absolute path that exists).</summary>
    public static bool Exists(string fileName) => Resolve(fileName) is not null;

    /// <summary>What an elevated process may launch; accepted only if signed, since %PATH% is under the
    /// unelevated user's control.</summary>
    internal static ResolvedExecutable ResolveForPrivilege(
        string fileName, bool elevated, Func<string, FileStream, bool>? locationTrust = null)
    {
        if (!elevated)
            return new ResolvedExecutable(Resolve(fileName) ?? fileName, null);

        // A bare name that is not found must not fall back to itself: pinned relative, it would resolve
        // against the working directory.
        var resolved = ResolveTrusted(fileName);
        if (resolved is null)
        {
            if (!Path.IsPathFullyQualified(fileName))
                throw new UntrustedToolException(fileName, "not found in a trusted location");

            resolved = fileName;
        }

        // The ORDER here is the security property: the handle is pinned FIRST, the signature verified
        // against THAT handle.
        var pin = TryPin(resolved);
        FileStream? shimPin = null;
        if (pin is null)
        {
            // Nothing but the winget app-execution alias may be unpinnable, and only after its reparse data
            // has been read and checked.
            var alias = VerifyWingetAlias(resolved, out var aliasRefusal);
            if (alias is not null)
                return alias;

            throw new UntrustedToolException(resolved, aliasRefusal);
        }

        try
        {
            // Inside the user's own profile a signature proves nothing about what is being run: catalog signing
            // is over the file's hash, so a signed binary copied under another name keeps its signature (Windows'
            // own notepad.exe renamed to winget.exe verifies as Valid/Catalog), and a signed host next to an
            // attacker's DLL is code execution as admin. Nothing in the profile is accepted on a signature, and a
            // file there that could be opened at all is not the alias. Outside the profile a directory is not
            // admin-owned just because it is not under C:\Users: a folder created under the volume root inherits
            // Authenticated Users Modify. So the location must also be one only administrators can change
            // (ElevatedPathTrust), and then the signature of the pinned bytes is the right question. The
            // locationTrust parameter lets a test vary the location alone; production never passes it.
            var trustedLocation = locationTrust ?? ElevatedPathTrust.IsTrustedLocation;
            if (IsUnderUserProfile(resolved))
                throw new UntrustedToolException(resolved, "inside a user profile");

            if (!trustedLocation(resolved, pin))
                throw new UntrustedToolException(resolved, "location not admin-only");

            if (!TrustedBinary.IsSigned(resolved, pin, out var refusal))
                throw new UntrustedToolException(resolved, refusal);

            // A shim starts ANOTHER image that loads its own DLLs from its own directory, so the image it
            // starts is held to the same location and signature rules, pinned until the launch as well.
            if (KnownShimTarget(resolved) is { } shimTarget)
            {
                shimPin = TryPin(shimTarget);
                string? shimRefusal = null;
                if (shimPin is null
                    || IsUnderUserProfile(shimTarget)
                    || !trustedLocation(shimTarget, shimPin)
                    || !TrustedBinary.IsSigned(shimTarget, shimPin, out shimRefusal))
                    throw new UntrustedToolException(shimTarget, shimRefusal);
            }
        }
        catch
        {
            shimPin?.Dispose();
            pin.Dispose();
            throw;
        }

        return new ResolvedExecutable(resolved, pin, shimPin);
    }

    /// <summary>
    /// An uninstaller program named by a registry command, for a launch with or without administrator rights.
    /// It is not signed as a rule (most uninstallers are not), so the location carries the trust instead: for an
    /// elevated launch the file is pinned first, must lie outside every user profile, and must sit where only
    /// administrators can write (<see cref="ElevatedPathTrust"/>), judged against the pinned handle.
    /// An unelevated launch crosses no boundary and only needs an existing absolute path.
    /// </summary>
    internal static ResolvedExecutable ResolveUninstaller(
        string path, bool elevated, Func<string, FileStream, bool>? locationTrust = null)
    {
        if (!Path.IsPathFullyQualified(path) || !File.Exists(path))
            throw new UntrustedToolException(path, "not an existing absolute path");

        if (!elevated)
            return new ResolvedExecutable(path, null);

        var pin = TryPin(path) ?? throw new UntrustedToolException(path, "cannot be pinned");
        try
        {
            if (IsUnderUserProfile(path) || !(locationTrust ?? ElevatedPathTrust.IsTrustedLocation)(path, pin))
                throw new UntrustedToolException(path, "not in a location only administrators can change");
        }
        catch
        {
            pin.Dispose();
            throw;
        }

        return new ResolvedExecutable(path, pin);
    }

    /// <summary>True when <see cref="ResolveUninstaller"/> would accept the file for an elevated launch now.</summary>
    internal static bool IsTrustedUninstallerLocation(string path)
    {
        try
        {
            using var executable = ResolveUninstaller(path, elevated: true);
            return true;
        }
        catch (UntrustedToolException)
        {
            return false;
        }
    }

    /// <summary>
    /// The real image behind a shim this app knows launches another executable: chocolatey's
    /// <c>bin\choco.exe</c> starts <c>..\choco.exe</c> in the chocolatey root. Null for everything else.
    /// A shim of that shape whose target is missing yields the missing path, which then cannot be pinned and
    /// is refused.
    /// </summary>
    internal static string? KnownShimTarget(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            if (!string.Equals(Path.GetFileName(full), "choco.exe", StringComparison.OrdinalIgnoreCase))
                return null;

            var directory = Path.GetDirectoryName(full);
            if (!string.Equals(Path.GetFileName(directory), "bin", StringComparison.OrdinalIgnoreCase)
                || Path.GetDirectoryName(directory) is not { Length: > 0 } root)
                return null;

            return Path.Combine(root, "choco.exe");
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    /// <summary>
    /// The whole Users root, not only this account's own folder: C:\Users\Public is writable by every
    /// ordinary user, and so is any other profile's tree for its owner. Anything under Users has to be the
    /// genuine app-execution alias, whatever signature it carries.
    /// </summary>
    private static bool IsUnderUserProfile(string path)
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var usersRoot = Path.GetDirectoryName(profile);

        if (string.IsNullOrEmpty(profile))
            return true;   // cannot tell where we are: treat as untrusted

        try
        {
            var full = Path.GetFullPath(path);

            return full.StartsWith(profile + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || (!string.IsNullOrEmpty(usersRoot)
                    && full.StartsWith(usersRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return true;
        }
    }

    /// <summary>
    /// The winget stub in %LOCALAPPDATA%\Microsoft\WindowsApps, accepted only on what it says it starts. The
    /// stub is a reparse point any process of this user can create, with any target, so being unopenable
    /// proves nothing. The alias is opened as a reparse point (no following), its APPEXECLINK data is read
    /// through that handle and must name the App Installer package and a winget.exe inside the package store;
    /// that target is pinned and held to the same signature rule as any elevated tool, plus a Microsoft
    /// publisher. The alias handle stays open, but that does not freeze the link: a reparse point can be
    /// rewritten with write-attributes access, which share modes do not block. The check is a snapshot, and
    /// the launch (<see cref="StartChild"/>) compares the image the system really mapped with the pinned
    /// target before the process may run. Null with a reason on any failure.
    /// </summary>
    private static ResolvedExecutable? VerifyWingetAlias(string path, out string? refusal)
    {
        refusal = null;

        if (!string.Equals(Path.GetDirectoryName(path), AliasDirectory, StringComparison.OrdinalIgnoreCase))
        {
            refusal = "not in the app-execution alias folder";
            return null;
        }

        SafeFileHandle? aliasHandle = null;
        FileStream? targetPin = null;
        try
        {
            if (!File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            {
                refusal = "not a reparse point";
                return null;
            }

            aliasHandle = AppExecutionAlias.TryOpen(path, out var buffer);
            if (aliasHandle is null || buffer is null)
            {
                refusal = "the alias could not be read as a reparse point";
                return null;
            }

            if (!AppExecutionAlias.TryParse(buffer, out var link) || link is null)
            {
                refusal = "not an app-execution link";
                return null;
            }

            if (!AppExecutionAlias.IsWingetLink(link, AppExecutionAlias.PackageRoots()))
            {
                refusal = "the alias does not point to the App Installer's winget.exe";
                return null;
            }

            var target = Path.GetFullPath(link.Target);
            targetPin = TryPin(target);
            if (targetPin is null)
            {
                refusal = "the alias target could not be opened";
                return null;
            }

            if (!TrustedBinary.IsSigned(target, targetPin) || !WingetBootstrapService.IsMicrosoftPublisher(target))
            {
                refusal = "the alias target is not signed by Microsoft";
                return null;
            }

            var result = new ResolvedExecutable(path, null, targetPin, aliasHandle);
            aliasHandle = null;
            targetPin = null;
            return result;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            refusal = $"the alias could not be verified: {ex.GetType().Name}";
            return null;
        }
        finally
        {
            targetPin?.Dispose();
            aliasHandle?.Dispose();
        }
    }

    /// <summary>
    /// True when a value can be handed over as a positional argument. An argument array keeps the shell
    /// from seeing the value, but not the target tool from reading one that begins with '-' or '/' as an
    /// option, which can redirect a package manager's download source.
    /// cmd.exe's metacharacters (&amp; | &lt; &gt; ^ %) are refused too: many of these tools are .cmd or .bat
    /// wrappers (npm, pnpm, composer, gem, pyenv) that run through cmd.exe, and .NET does not escape those
    /// characters for a batch target, so "pkg&amp;calc" would run a second command. No package id or version of
    /// those ecosystems contains them. <paramref name="allowCmdMetacharacters"/> is only for a caller whose
    /// tool is a native executable (winget), whose ids may legally contain them.
    /// </summary>
    public static bool IsSafePositionalArgument(string? value, bool allowCmdMetacharacters = false)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Contains(".."))
            return false;

        if (value.Any(c => char.IsWhiteSpace(c) || c is '"' or '\'' or '`'))
            return false;

        if (!allowCmdMetacharacters && value.Any(c => c is '&' or '|' or '<' or '>' or '^' or '%' or '!' or '(' or ')'))
            return false;

        // An npm scope is the one legitimate leading '@'; "@angular/cli" is a real package name,
        // while a bare "@something" would be read as a response file by other tools.
        if (value[0] == '@')
        {
            var slash = value.IndexOf('/');
            return slash > 1 && slash < value.Length - 1 && !value.Contains('\\');
        }

        return value[0] is not ('-' or '/');
    }

    /// <summary>Full path of the executable including its extension, or null if it is not on PATH.</summary>
    public static string? Resolve(string fileName) =>
        Resolve(fileName, Environment.GetEnvironmentVariable("PATH"),
            Environment.GetEnvironmentVariable("PATHEXT"), AliasDirectory);

    internal static string? Resolve(string fileName, string? pathVariable, string? pathExtensions, string? aliasDirectory)
    {
        if (Path.IsPathRooted(fileName))
            return File.Exists(fileName) ? fileName : null;

        var extensions = (pathExtensions ?? ".EXE;.CMD;.BAT")
            .Split(';', StringSplitOptions.RemoveEmptyEntries);

        foreach (var directory in SearchDirectories(pathVariable, aliasDirectory, requireFullyQualified: false))
        {
            foreach (var extension in extensions)
            {
                if (ProbeCandidate(directory, fileName, extension) is { } found)
                    return found;
            }
        }

        return null;
    }

    /// <summary>
    /// The lookup an elevated launch uses. PATHEXT is never read: in the elevated worker it comes from the
    /// user's own registry hive, and an entry such as <c>\..\cmd.exe</c> turns any tool name into a
    /// different binary in a trusted folder, which would then pass the location and signature checks and run
    /// as admin with the tool's arguments. Relative PATH entries are skipped as well, since they would
    /// resolve against the working directory.
    /// </summary>
    internal static string? ResolveTrusted(string fileName) =>
        ResolveTrusted(fileName, Environment.GetEnvironmentVariable("PATH"), AliasDirectory);

    internal static string? ResolveTrusted(string fileName, string? pathVariable, string? aliasDirectory)
    {
        if (Path.IsPathRooted(fileName))
            return Path.IsPathFullyQualified(fileName) && File.Exists(fileName) ? fileName : null;

        // A name that already carries one of the launch extensions is probed as written ("tool.exe" must
        // not turn into "tool.exe.EXE"); anything else gets the fixed set appended.
        var extension = Path.GetExtension(fileName);
        var literal = TrustedExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase);

        foreach (var directory in SearchDirectories(pathVariable, aliasDirectory, requireFullyQualified: true))
        {
            if (literal)
            {
                if (ProbeCandidate(directory, fileName, string.Empty) is { } direct)
                    return direct;

                continue;
            }

            foreach (var suffix in TrustedExtensions)
            {
                if (ProbeCandidate(directory, fileName, suffix) is { } found)
                    return found;
            }
        }

        return null;
    }

    private static readonly string[] TrustedExtensions = [".exe", ".cmd", ".bat"];

    private static List<string> SearchDirectories(string? pathVariable, string? aliasDirectory, bool requireFullyQualified)
    {
        var directories = (pathVariable ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(directory => directory.Trim().Trim('"'))
            .Where(directory => directory.Length > 0)
            .ToList();
        if (aliasDirectory is { Length: > 0 })
            directories.Add(aliasDirectory);

        if (requireFullyQualified)
            directories.RemoveAll(directory => !Path.IsPathFullyQualified(directory));

        return directories;
    }

    /// <summary>
    /// The candidate path when it exists and is exactly <paramref name="directory"/> plus one file name. A
    /// name or extension carrying a separator or <c>..</c> would let the probe leave the directory it
    /// claims to search, so it is skipped.
    /// </summary>
    private static string? ProbeCandidate(string directory, string fileName, string extension)
    {
        try
        {
            var name = fileName + extension;
            var candidate = Path.Combine(directory, name);
            if (!string.Equals(Path.GetFileName(candidate), name, StringComparison.Ordinal))
                return null;

            return File.Exists(candidate) ? candidate : null;
        }
        catch (ArgumentException)
        {
            // malformed PATH entry; ignore and keep probing
            return null;
        }
    }

    /// <summary>
    /// Where Windows puts the app-execution aliases of packaged apps. Probed after %PATH%, because it
    /// normally is on %PATH% and a real entry there must keep winning. winget is reachable only through its
    /// alias, so without this a %PATH% that lost this directory would make the winget source report nothing,
    /// indistinguishable from "everything is up to date". A user can write this folder, so the elevated path
    /// never trusts a stub by its place: it goes through <see cref="ResolveForPrivilege"/>, which reads the
    /// alias's content (<see cref="VerifyWingetAlias"/>).
    /// </summary>
    private static string AliasDirectory =>
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) is { Length: > 0 } local
            ? Path.Combine(local, "Microsoft", "WindowsApps")
            : string.Empty;

    private static FileStream? TryPin(string path)
    {
        try
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}
