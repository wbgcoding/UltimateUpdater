using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;

namespace UltimateUpdater.Services.Branding;

public sealed partial class IconCacheService
{
    /// <summary>
    /// The app's own icon first: its Uninstall entry, then its Start-menu shortcut, then its main executable,
    /// then (for command-line tools) the executable on PATH, and the source's own store last. A file only
    /// counts when it really carries an icon: an executable without one would show Windows' generic program
    /// icon and hide the brand mark the row would otherwise get.
    /// </summary>
    private IconSource? FindIconSource(string sourceId, string itemId, string displayName, string? executableHint)
    {
        // A driver has no application of its own; the vendor's control program is what the user knows it by.
        if (DriverVendorTools.IsDriverSource(sourceId) && FindDriverToolIcon(sourceId, displayName) is { } driverIcon)
            return driverIcon;

        // A Store app is named exactly by its package, which is stricter than any name match below, and it has
        // neither an Uninstall entry nor a shortcut file for those to find.
        if (_packages.Find(displayName) is { } packaged)
            return new IconSource(packaged.Path, 0, IsImageFile: !packaged.IsExecutable, packaged.Plate);

        var app = MatchInstalledApp(displayName);

        if (app is not null && ParseIconValue(app.IconValue) is { } declared)
            return declared;

        if (FromStartMenu(displayName) is { } shortcutIcon)
            return shortcutIcon;

        if (app is not null && MainExecutableIn(app.InstallLocation, displayName) is { } executable
            && HasIconResource(executable, 0))
        {
            return new IconSource(executable, 0, IsImageFile: false);
        }

        // Games are not in the Uninstall registry under their own name. Steam keeps their icons.
        if (sourceId == "steam" && SteamGameIcon(itemId) is { } steamIcon)
            return steamIcon;

        if (CommandLineSources.Contains(sourceId) && FromPath(itemId, displayName) is { } toolIcon)
            return toolIcon;

        // A launcher row's open target is the client executable itself; its icon beats the flat brand-mark tile.
        return IconSourceFromExecutable(executableHint);
    }

    /// <summary>
    /// Runtimes and tool managers whose own executable is the product, so it may sit on PATH. Library
    /// sources (pip, npm, gem, ...) are not here: see <see cref="BrandIcons.IsLibrarySource"/>.
    /// </summary>
    private static readonly HashSet<string> CommandLineSources = new(StringComparer.Ordinal)
    {
        "uv", "rustup", "bun", "deno", "volta", "mise", "gcloud", "ollama", "flutter", "pyenv-win",
        "chocolatey", "scoop", "github-release",
    };

    /// <summary>
    /// An executable directly inside a folder named Scripts is a generated launcher stub (pip and setuptools
    /// write one per console script, all with the same Python icon), never the program.
    /// </summary>
    internal static bool IsScriptsLauncher(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        var folder = Path.GetFileName(Path.GetDirectoryName(path.Trim().Trim('"')));
        return string.Equals(folder, "Scripts", StringComparison.OrdinalIgnoreCase);
    }

    private IconSource? FindDriverToolIcon(string sourceId, string displayName)
    {
        var vendor = _driverTools.VendorFor(sourceId, displayName);
        if (vendor is null)
            return null;

        var executable = _driverTools.FindExecutable(vendor);
        if (executable is null && vendor.UninstallName is { } uninstallName)
        {
            // The Intel tool has no fixed install folder; its Uninstall entry is the only place it is named.
            var wanted = TextNormalization.AlphanumericLower(uninstallName);
            var app = _installedApps.Value.FirstOrDefault(a =>
                TextNormalization.AlphanumericLower(a.Name).Contains(wanted, StringComparison.Ordinal));

            if (app is not null && ParseIconValue(app.IconValue) is { } declared)
                return declared;

            executable = app is null ? null : MainExecutableIn(app.InstallLocation, app.Name);
        }

        return executable is not null && HasIconResource(executable, 0)
            ? new IconSource(executable, 0, IsImageFile: false)
            : null;
    }

    /// <summary>The shortcut's own icon location first, its target program second.</summary>
    private IconSource? FromStartMenu(string displayName)
    {
        if (_startMenu.Find(displayName) is not { } shortcut)
            return null;

        if (shortcut.IconPath is { } iconPath && IsLocalDrivePath(iconPath) && !IsScriptsLauncher(iconPath)
            && File.Exists(iconPath) && HasIconResource(iconPath, shortcut.IconIndex))
        {
            var isImage = IsImageExtension(iconPath);
            return new IconSource(iconPath, shortcut.IconIndex, isImage);
        }

        if (shortcut.TargetPath is { } target && IsLocalDrivePath(target) && !IsScriptsLauncher(target)
            && Path.GetExtension(target).Equals(".exe", StringComparison.OrdinalIgnoreCase)
            && File.Exists(target) && HasIconResource(target, 0))
        {
            return new IconSource(target, 0, IsImageFile: false);
        }

        return null;
    }

    /// <summary>
    /// A command-line tool's executable is named like the tool: the last part of its id ("astral-sh.uv" is
    /// uv) or the first word of its name. Only an executable that really carries an icon counts.
    /// </summary>
    private IconSource? FromPath(string itemId, string displayName)
    {
        foreach (var name in ExecutableNameCandidates(itemId, displayName))
        {
            foreach (var folder in _pathFolders.Value)
            {
                var candidate = Path.Combine(folder, name + ".exe");
                if (!IsScriptsLauncher(candidate) && File.Exists(candidate) && HasIconResource(candidate, 0))
                    return new IconSource(candidate, 0, IsImageFile: false);
            }
        }

        return null;
    }

    private static IEnumerable<string> ExecutableNameCandidates(string itemId, string displayName)
    {
        var fromId = itemId[(itemId.LastIndexOfAny(['.', '/', '\\']) + 1)..].Trim();
        if (IsFileNameWord(fromId))
            yield return fromId;

        var first = displayName.Split([' ', ':'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        if (IsFileNameWord(first) && !string.Equals(first, fromId, StringComparison.OrdinalIgnoreCase))
            yield return first;
    }

    private static bool IsFileNameWord(string value) =>
        value.Length > 0 && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    private static IReadOnlyList<string> ReadPathFolders() =>
        (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(f => f.Trim('"'))
            .Where(f => f.Length > 0 && f.IndexOfAny(Path.GetInvalidPathChars()) < 0 && IsLocalDrivePath(f))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>True for a plain image file by extension; file names are case-insensitive on Windows.</summary>
    private static bool IsImageExtension(string path)
    {
        var extension = Path.GetExtension(path);
        return extension.Equals(".png", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".bmp", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// False for an executable with no icon resource (Windows would draw its generic program icon) and
    /// for a file that is not there. Plain image files always count.
    /// </summary>
    internal static bool HasIconResource(string path, int index)
    {
        if (IsImageExtension(path))
            return File.Exists(path);

        try
        {
            // An index below zero is a resource id, which only exists when there is at least one icon.
            var count = ExtractIconEx(path, -1, null, null, 0);
            return index < 0 ? count > 0 : count > index;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or ExternalException)
        {
            return false;
        }
    }

    /// <summary>
    /// True only for a path on a local or mapped drive ("C:\..."). A network path (\\host\share) is refused
    /// before any file access: checking it opens a connection with the user's credentials on every scan, just
    /// to draw an icon.
    /// </summary>
    internal static bool IsLocalDrivePath([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? path) =>
        !string.IsNullOrWhiteSpace(path) && UriLauncher.IsDriveLetterPath(path.Trim());

    /// <summary>An icon straight from an executable (or image) path, when the path is real and on a local drive.</summary>
    internal static IconSource? IconSourceFromExecutable(string? path)
    {
        if (!IsLocalDrivePath(path) || IsScriptsLauncher(path) || !File.Exists(path) || !HasIconResource(path, 0))
        {
            return null;
        }

        var isImage = IsImageExtension(path);
        return new IconSource(path, 0, isImage);
    }

    /// <summary>
    /// Handles the "C:\path\app.exe,3" form that DisplayIcon commonly takes. A file with no icon at that
    /// index gives null like every other branch, so the caller moves on instead of caching Windows'
    /// generic program icon.
    /// </summary>
    internal static IconSource? ParseIconValue(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var text = value.Trim().Trim('"');
        var index = 0;

        var comma = text.LastIndexOf(',');
        if (comma > 0 && int.TryParse(text[(comma + 1)..].Trim(), out var parsed))
        {
            index = parsed;
            text = text[..comma].Trim().Trim('"');
        }

        if (!IsLocalDrivePath(text) || IsScriptsLauncher(text) || !File.Exists(text) || !HasIconResource(text, index))
            return null;

        var isImage = IsImageExtension(text);
        return new IconSource(text, index, isImage);
    }

    /// <summary>
    /// The main executable of an installed app, when its Uninstall entry names an install directory
    /// but no icon. Picks by name first, then by size: the main binary is reliably the largest.
    /// </summary>
    private static string? MainExecutableIn(string? installLocation, string displayName)
    {
        if (!IsLocalDrivePath(installLocation) || !Directory.Exists(installLocation))
            return null;

        try
        {
            var executables = new DirectoryInfo(installLocation)
                .EnumerateFiles("*.exe", SearchOption.TopDirectoryOnly)
                .Where(f => !NotTheApplication.Any(n =>
                    f.Name.StartsWith(n, StringComparison.OrdinalIgnoreCase)) && !IsScriptsLauncher(f.FullName))
                .ToList();

            if (executables.Count == 0)
                return null;

            var wanted = TextNormalization.AlphanumericLower(displayName);

            var byName = executables.FirstOrDefault(f =>
            {
                var stem = TextNormalization.AlphanumericLower(Path.GetFileNameWithoutExtension(f.Name));
                return stem.Length >= 3 && (wanted.Contains(stem) || stem.Contains(wanted));
            });

            return (byName ?? executables.MaxBy(f => f.Length))?.FullName;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Steam keeps a per-game icon in its own cache; nothing else on the machine knows about it.</summary>
    private static IconSource? SteamGameIcon(string appId)
    {
        var steamPath = SteamSource.FindSteamPath();
        if (steamPath is null || !appId.All(char.IsDigit))
            return null;

        var cache = Path.Combine(steamPath, "appcache", "librarycache");

        try
        {
            // Older layout: <appid>_icon.jpg; newer layout: a folder per app id.
            var flat = Path.Combine(cache, $"{appId}_icon.jpg");
            if (File.Exists(flat))
                return new IconSource(flat, 0, IsImageFile: true);

            var folder = Path.Combine(cache, appId);
            if (!Directory.Exists(folder))
                return null;

            var file = new DirectoryInfo(folder)
                .EnumerateFiles("*icon*")
                .FirstOrDefault(f => f.Extension is ".jpg" or ".png");

            return file is null ? null : new IconSource(file.FullName, 0, IsImageFile: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

}
