using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;

namespace UltimateUpdater.Services.Branding;

public sealed partial class IconCacheService
{
    /// <summary>
    /// Exact name first, then prefix, then a plain substring. Registry names are usually
    /// vendor-prefixed ("Mozilla Firefox 130.0 (x64 de)") while package ids are the bare product.
    /// </summary>
    private InstalledApp? MatchInstalledApp(string displayName)
    {
        displayName = CleanName(displayName);
        if (displayName.Length == 0)
            return null;

        var apps = _installedApps.Value;

        var exact = apps.FirstOrDefault(a => string.Equals(a.Name, displayName, StringComparison.OrdinalIgnoreCase));
        if (exact is not null)
            return exact;

        return Best(apps, displayName, prefixOnly: true) ?? Best(apps, displayName, prefixOnly: false);
    }

    /// <summary>
    /// The name without trailing bracketed notes such as "(remove only)" or "(x64 de)": an uninstaller entry
    /// and the row for the same product rarely agree on them. Kept as is when nothing else would be left.
    /// </summary>
    internal static string CleanName(string name)
    {
        var text = name.Trim();
        while (text.EndsWith(')'))
        {
            var open = text.LastIndexOf('(');
            if (open <= 0)
                break;

            text = text[..open].TrimEnd();
        }

        return text.Length == 0 ? name.Trim() : text;
    }

    private static InstalledApp? Best(IReadOnlyList<InstalledApp> apps, string displayName, bool prefixOnly) =>
        apps.Where(a => IsPartialMatch(a.Name, displayName, prefixOnly))
            .OrderByDescending(a => a.Name.Length)
            .FirstOrDefault();

    internal static bool IsPartialMatch(string candidate, string displayName, bool prefixOnly)
    {
        if (Math.Min(candidate.Length, displayName.Length) < MinimumPartialMatchLength)
            return false;

        if (candidate.StartsWith(displayName, StringComparison.OrdinalIgnoreCase) ||
            displayName.StartsWith(candidate, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return !prefixOnly &&
               (candidate.Contains(displayName, StringComparison.OrdinalIgnoreCase) ||
                displayName.Contains(candidate, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Every entry is kept, with or without an icon: the install directory is a second chance.</summary>
    private static List<InstalledApp> ReadInstalledApps()
    {
        var apps = new List<InstalledApp>();
        var registry = WindowsRegistryView.Instance;

        // The shared list of uninstall roots, so the icon lookup sees the same programs as every other registry
        // walk in the app. An unreadable hive is one fewer source of icons, never an exception.
        foreach (var root in WindowsRegistryRoots.Uninstall)
        {
            foreach (var subKeyName in registry.SubKeyNames(root))
            {
                var entry = $@"{root}\{subKeyName}";
                if (registry.Value(entry, "DisplayName") is not { } name || string.IsNullOrWhiteSpace(name))
                    continue;

                apps.Add(new InstalledApp(
                    CleanName(name),
                    registry.Value(entry, "DisplayIcon"),
                    registry.Value(entry, "InstallLocation")));
            }
        }

        return apps;
    }

}
