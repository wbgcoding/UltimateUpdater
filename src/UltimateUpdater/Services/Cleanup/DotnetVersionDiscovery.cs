using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using UltimateUpdater.Services.Uninstall;

namespace UltimateUpdater.Services.Cleanup;

/// <summary>The four kinds of .NET installation a machine-wide setup registers.</summary>
public enum DotnetComponent
{
    Sdk,
    Runtime,
    AspNetCoreRuntime,
    WindowsDesktopRuntime,
}

/// <summary>One dotnet installation folder: where the host lives and which processor architecture it is for.</summary>
public sealed record DotnetRoot(string Folder, string Architecture);

/// <summary>One installed SDK or runtime, as <c>dotnet --list-sdks</c> / <c>--list-runtimes</c> reports it.</summary>
/// <param name="Folder">The version's own folder under the dotnet folder, built here from the host folder and never taken from the tool's output.</param>
public sealed record DotnetInstall(DotnetComponent Component, string Version, string Architecture, string Folder);

/// <summary>A superseded installation paired with the one uninstall entry that removes it.</summary>
public sealed record DotnetCandidate(DotnetInstall Install, InstalledProgramEntry Entry);

/// <summary>
/// Finds the .NET SDKs and runtimes a newer patch of the same series has replaced. The tool is the dotnet host of the
/// machine-wide folder under Program Files, started by its absolute path (never found through PATH) and unelevated. What an
/// installation may be offered is decided here and nowhere else: an SDK only when a newer SDK of the same feature band is
/// installed, a runtime only when a newer patch of the same major.minor, runtime kind and architecture is installed. The
/// newest of each group is never offered, and an installation is only offered with exactly one machine-wide uninstall entry
/// of the expected name: whatever a product registered as a hidden component (Visual Studio) has no such entry and stays.
/// </summary>
public static partial class DotnetVersionDiscovery
{
    internal static readonly TimeSpan ListTimeout = TimeSpan.FromSeconds(30);

    [GeneratedRegex(@"^(?<major>\d+)\.(?<minor>\d+)\.(?<patch>\d+)(?:-(?<pre>[0-9A-Za-z][0-9A-Za-z.\-]*))?$", RegexOptions.CultureInvariant)]
    private static partial Regex VersionText();

    [GeneratedRegex(@"^(?<v>\S+) \[(?<p>.+)\]$", RegexOptions.CultureInvariant)]
    private static partial Regex SdkLine();

    [GeneratedRegex(@"^(?<n>\S+) (?<v>\S+) \[(?<p>.+)\]$", RegexOptions.CultureInvariant)]
    private static partial Regex RuntimeLine();

    /// <summary>The dotnet folders of this machine that can hold a machine-wide installation: the native one and, on a 64-bit
    /// system, the 32-bit one. Only folders whose host exists as a plain file are returned.</summary>
    internal static IReadOnlyList<DotnetRoot> MachineRoots()
    {
        var roots = new List<DotnetRoot>();
        var native = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var x86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var nativeArchitecture = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64"
            : RuntimeInformation.OSArchitecture == Architecture.X86 ? "x86" : "x64";

        if (native.Length > 0)
            roots.Add(new DotnetRoot(Path.Combine(native, "dotnet"), nativeArchitecture));

        if (x86.Length > 0 && !string.Equals(x86, native, StringComparison.OrdinalIgnoreCase))
            roots.Add(new DotnetRoot(Path.Combine(x86, "dotnet"), "x86"));

        return roots;
    }

    /// <summary>The host of a root when it is a plain file reached through no link; null otherwise.</summary>
    internal static string? HostOf(DotnetRoot root)
    {
        var host = Path.Combine(root.Folder, "dotnet.exe");
        return File.Exists(host) && CleanupSafety.IsLocalPathWithoutLinks(host) ? host : null;
    }

    /// <summary>
    /// Every SDK and runtime of the given roots. A root without a usable host, or a listing that fails or times out, gives
    /// nothing for that root. Nothing is installed or changed to read the list.
    /// </summary>
    internal static async Task<IReadOnlyList<DotnetInstall>> ListAsync(
        IReadOnlyList<DotnetRoot> roots,
        Func<string, IReadOnlyList<string>, TimeSpan, CancellationToken, Task<ProcessResult>> runner,
        Func<DotnetRoot, string?> hostOf, CancellationToken cancellationToken)
    {
        var found = new List<DotnetInstall>();
        foreach (var root in roots)
        {
            if (hostOf(root) is not { } host)
                continue;

            var sdks = await runner(host, ["--list-sdks"], ListTimeout, cancellationToken);
            if (!sdks.TimedOut && sdks.ExitCode == 0)
                found.AddRange(ParseSdks(sdks.StandardOutput, root));

            var runtimes = await runner(host, ["--list-runtimes"], ListTimeout, cancellationToken);
            if (!runtimes.TimedOut && runtimes.ExitCode == 0)
                found.AddRange(ParseRuntimes(runtimes.StandardOutput, root));
        }

        return found;
    }

    /// <summary>Lines like <c>8.0.100 [C:\Program Files\dotnet\sdk]</c>. A line whose folder is not the root's own sdk folder, or
    /// whose version is not a plain version number, is ignored.</summary>
    internal static IReadOnlyList<DotnetInstall> ParseSdks(string output, DotnetRoot root)
    {
        var result = new List<DotnetInstall>();
        var expected = Path.Combine(root.Folder, "sdk");
        foreach (var line in Lines(output))
        {
            if (SdkLine().Match(line) is not { Success: true } match
                || !IsOwnFolder(match.Groups["p"].Value, expected)
                || !VersionText().IsMatch(match.Groups["v"].Value))
                continue;

            var version = match.Groups["v"].Value;
            result.Add(new DotnetInstall(DotnetComponent.Sdk, version, root.Architecture, Path.Combine(expected, version)));
        }

        return result;
    }

    /// <summary>Lines like <c>Microsoft.NETCore.App 8.0.1 [C:\Program Files\dotnet\shared\Microsoft.NETCore.App]</c>.</summary>
    internal static IReadOnlyList<DotnetInstall> ParseRuntimes(string output, DotnetRoot root)
    {
        var result = new List<DotnetInstall>();
        foreach (var line in Lines(output))
        {
            if (RuntimeLine().Match(line) is not { Success: true } match)
                continue;

            var name = match.Groups["n"].Value;
            DotnetComponent? component = name switch
            {
                "Microsoft.NETCore.App" => DotnetComponent.Runtime,
                "Microsoft.AspNetCore.App" => DotnetComponent.AspNetCoreRuntime,
                "Microsoft.WindowsDesktop.App" => DotnetComponent.WindowsDesktopRuntime,
                _ => null,
            };

            var expected = Path.Combine(root.Folder, "shared", name);
            if (component is null || !IsOwnFolder(match.Groups["p"].Value, expected)
                || !VersionText().IsMatch(match.Groups["v"].Value))
                continue;

            var version = match.Groups["v"].Value;
            result.Add(new DotnetInstall(component.Value, version, root.Architecture, Path.Combine(expected, version)));
        }

        return result;
    }

    private static IEnumerable<string> Lines(string output) =>
        output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static bool IsOwnFolder(string reported, string expected) =>
        string.Equals(
            reported.TrimEnd(Path.DirectorySeparatorChar), expected.TrimEnd(Path.DirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The installations a newer one of the same series has replaced, each with its one uninstall entry. The newest of every
    /// series is never in the result, whatever else is installed.
    /// </summary>
    public static IReadOnlyList<DotnetCandidate> FindSuperseded(
        IReadOnlyList<DotnetInstall> installed, IReadOnlyList<InstalledProgramEntry> programs)
    {
        var result = new List<DotnetCandidate>();
        foreach (var group in installed
                     .Where(i => TryParse(i.Version, out _))
                     .GroupBy(SeriesKey, StringComparer.OrdinalIgnoreCase))
        {
            var ordered = group.OrderByDescending(i => i.Version, VersionComparer.Instance).ToList();
            foreach (var older in ordered.Skip(1))
            {
                if (EntryFor(older, programs) is { } entry)
                    result.Add(new DotnetCandidate(older, entry));
            }
        }

        return [.. result
            .OrderBy(c => c.Install.Component)
            .ThenByDescending(c => c.Install.Version, VersionComparer.Instance)];
    }

    /// <summary>What decides "the same series": for an SDK the feature band (8.0.1xx), for a runtime the major.minor; always the
    /// component and the architecture too.</summary>
    internal static string SeriesKey(DotnetInstall install)
    {
        TryParse(install.Version, out var version);
        var series = install.Component == DotnetComponent.Sdk
            ? $"{version.Major}.{version.Minor}.{version.Patch / 100}xx"
            : $"{version.Major}.{version.Minor}";
        return $"{install.Component}|{series}|{install.Architecture}";
    }

    /// <summary>The one machine-wide uninstall entry of an installation, or null when there is none or more than one.</summary>
    internal static InstalledProgramEntry? EntryFor(DotnetInstall install, IReadOnlyList<InstalledProgramEntry> programs)
    {
        var name = NamePattern(install);
        var matches = programs
            .Where(p => p.Kind == UninstallEntryKind.Program
                        && p.Scope == UninstallScope.Machine
                        && (p.UninstallString.Length > 0 || p.QuietUninstallString.Length > 0)
                        && name.IsMatch(p.Name))
            .Take(2)
            .ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    /// <summary>The display name the setup of this installation registers (see the product's own naming), with its version and
    /// architecture spelled exactly.</summary>
    internal static Regex NamePattern(DotnetInstall install)
    {
        var v = Regex.Escape(install.Version);
        var arch = Regex.Escape(install.Architecture);
        var pattern = install.Component switch
        {
            DotnetComponent.Sdk => $@"^Microsoft \.NET (?:Core )?SDK\s*-?\s*{v} \({arch}\)$",
            DotnetComponent.Runtime => $@"^Microsoft \.NET (?:Core )?Runtime\s*-\s*{v} \({arch}\)$",
            DotnetComponent.AspNetCoreRuntime => $@"^Microsoft ASP\.NET Core {v}\s*-\s*Shared Framework \({arch}\)$",
            _ => $@"^Microsoft Windows Desktop Runtime\s*-\s*{v} \({arch}\)$",
        };
        return new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    }

    internal readonly record struct ParsedVersion(int Major, int Minor, int Patch, string Pre);

    internal static bool TryParse(string text, out ParsedVersion version)
    {
        version = default;
        if (VersionText().Match(text) is not { Success: true } match
            || !int.TryParse(match.Groups["major"].Value, out var major)
            || !int.TryParse(match.Groups["minor"].Value, out var minor)
            || !int.TryParse(match.Groups["patch"].Value, out var patch))
            return false;

        version = new ParsedVersion(major, minor, patch, match.Groups["pre"].Value);
        return true;
    }

    /// <summary>Version order: the numbers first, then a release before any of its previews, previews by their dotted parts.</summary>
    internal sealed class VersionComparer : IComparer<string>
    {
        public static readonly VersionComparer Instance = new();

        public int Compare(string? x, string? y)
        {
            var okX = TryParse(x ?? string.Empty, out var a);
            var okY = TryParse(y ?? string.Empty, out var b);
            if (!okX || !okY)
                return okX == okY ? string.CompareOrdinal(x, y) : okX ? 1 : -1;

            var byNumber = a.Major != b.Major ? a.Major.CompareTo(b.Major)
                : a.Minor != b.Minor ? a.Minor.CompareTo(b.Minor)
                : a.Patch.CompareTo(b.Patch);
            if (byNumber != 0)
                return byNumber;

            if (a.Pre.Length == 0 || b.Pre.Length == 0)
                return a.Pre.Length == b.Pre.Length ? 0 : a.Pre.Length == 0 ? 1 : -1;

            var left = a.Pre.Split('.');
            var right = b.Pre.Split('.');
            for (var i = 0; i < Math.Min(left.Length, right.Length); i++)
            {
                var bothNumbers = long.TryParse(left[i], out var n) & long.TryParse(right[i], out var m);
                var part = bothNumbers ? n.CompareTo(m) : string.Compare(left[i], right[i], StringComparison.OrdinalIgnoreCase);
                if (part != 0)
                    return part;
            }

            return left.Length.CompareTo(right.Length);
        }
    }
}
