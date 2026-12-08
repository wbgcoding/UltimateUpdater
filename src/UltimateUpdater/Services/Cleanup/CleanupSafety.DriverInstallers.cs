using System.IO;

namespace UltimateUpdater.Services.Cleanup;

/// <summary>
/// The gate for the unpacked setup files graphics and chipset driver installers leave in the root of the
/// system drive (<c>C:\NVIDIA</c>, <c>C:\AMD</c>, <c>C:\Intel</c>). These folders are not temp or cache
/// locations by name, so <see cref="IsSafeToEmpty(string)"/> refuses them on purpose; this is the separate,
/// exact allow-list that takes their place for the one target that names them.
/// </summary>
public static partial class CleanupSafety
{
    /// <summary>Test seam: a fake system drive root (a temp folder holding fake vendor folders), so a test
    /// never touches the real drive root. Null in production.</summary>
    internal static readonly AsyncLocal<string?> SystemDriveRootForTest = new();

    /// <summary>The vendor folders in the system drive root that installers unpack into. The vendor folder
    /// itself is never a target, only the children below that match <see cref="IsDriverInstallerLeftover(string)"/>.</summary>
    internal static readonly IReadOnlyList<string> DriverInstallerVendorFolders = ["NVIDIA", "AMD", "Intel"];

    /// <summary>The system drive root, read from the Windows folder and not from the environment (a variable the
    /// caller could have changed before an elevated process started), without a trailing separator.</summary>
    internal static string SystemDriveRoot()
    {
        if (SystemDriveRootForTest.Value is { } overridden)
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(overridden));

        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return Path.TrimEndingDirectorySeparator(Path.GetPathRoot(windows) ?? @"C:\");
    }

    /// <summary>The vendor folders that exist as real, non-link folders right now.</summary>
    internal static IReadOnlyList<string> ExistingDriverInstallerVendorRoots()
    {
        var systemRoot = SystemDriveRoot();
        var roots = new List<string>();
        foreach (var vendor in DriverInstallerVendorFolders)
        {
            var root = Path.Combine(systemRoot, vendor);
            if (Directory.Exists(root) && IsLocalPathWithoutLinks(root))
                roots.Add(root);
        }

        return roots;
    }

    /// <summary>
    /// The children of the vendor folders that <see cref="IsDriverInstallerLeftover(string)"/> accepts: the
    /// folders the catalogue offers to empty. One level only, nothing is walked below a vendor folder here.
    /// </summary>
    internal static IReadOnlyList<string> FindDriverInstallerLeftovers()
    {
        var found = new List<string>();
        foreach (var root in ExistingDriverInstallerVendorRoots())
        {
            try
            {
                foreach (var child in Directory.EnumerateDirectories(root))
                {
                    if (IsDriverInstallerLeftover(child))
                        found.Add(child);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // an unreadable vendor folder offers nothing
            }
        }

        return found;
    }

    /// <summary>True only for an existing real folder that sits exactly one level below a vendor folder
    /// (<c>NVIDIA</c>, <c>AMD</c>, <c>Intel</c>) in the system drive root and matches that vendor's installer
    /// layout, with no link anywhere on the path. The vendor folder itself, a sibling such as
    /// <c>C:\NVIDIA\Shared</c> or <c>C:\Intel\Logs</c>, and anything deeper are refused.</summary>
    public static bool IsDriverInstallerLeftover(string fullPath) => IsDriverInstallerLeftover(fullPath, out _);

    /// <summary>The same gate, naming the first rule that refused the path (for the support log).</summary>
    internal static bool IsDriverInstallerLeftover(string fullPath, out string reason)
    {
        reason = string.Empty;
        if (string.IsNullOrWhiteSpace(fullPath) || !Path.IsPathFullyQualified(fullPath))
        {
            reason = "not a full local path";
            return false;
        }

        string full;
        try
        {
            full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(fullPath));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            reason = "unusable path";
            return false;
        }

        var vendorRoot = Path.GetDirectoryName(full);
        var systemRoot = vendorRoot is null ? null : Path.GetDirectoryName(vendorRoot);
        if (vendorRoot is null || systemRoot is null
            || !string.Equals(Path.TrimEndingDirectorySeparator(systemRoot), SystemDriveRoot(), StringComparison.OrdinalIgnoreCase))
        {
            reason = "not directly below a vendor folder in the system drive root";
            return false;
        }

        var vendor = DriverInstallerVendorFolders.FirstOrDefault(
            v => string.Equals(v, Path.GetFileName(vendorRoot), StringComparison.OrdinalIgnoreCase));
        var name = Path.GetFileName(full);
        if (vendor is null || !MatchesInstallerLayout(vendor, name, full))
        {
            reason = "not a known driver installer folder";
            return false;
        }

        if (IsOwnPath(full))
        {
            reason = "inside the program's own folder";
            return false;
        }

        // The cache-name rule of IsSafeToEmpty does not apply here, but a protected folder (or one that holds
        // one) and the user's own folders stay off limits for this gate as well.
        if (IsProtectedOrUserDataPath(full, out reason))
            return false;

        try
        {
            if (!Directory.Exists(full))
            {
                reason = "does not exist";
                return false;
            }

            // A real folder the whole way up: a junction at the vendor folder or at the child could aim anywhere.
            if (!IsLocalPathWithoutLinks(full))
            {
                reason = "the path leads through a link or is not on a local drive";
                return false;
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            reason = "could not be inspected";
            return false;
        }
    }

    /// <summary>The name and content rules per vendor. NVIDIA: the fixed <c>DisplayDriver</c> folder, or a
    /// <c>NVIDIA*</c> extract folder holding <c>setup.exe</c> and <c>ListDevices.txt</c> or <c>setup.cfg</c>.
    /// AMD: names starting <c>Radeon-</c>, <c>AMD-Software-</c>, <c>WU-</c>, <c>Chipset_Software</c> or
    /// <c>Packages</c>, holding <c>Setup.exe</c>, <c>ATISetup.exe</c> or <c>AMDInstallManager.exe</c>. Intel: <c>gfx*</c> or <c>Intel_*Graphics*</c>, holding <c>Installer.exe</c> or
    /// <c>igxpin.exe</c>.</summary>
    private static bool MatchesInstallerLayout(string vendor, string name, string full)
    {
        static bool StartsWith(string value, string prefix) => value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);

        static bool Has(string folder, string file) => File.Exists(Path.Combine(folder, file));

        switch (vendor)
        {
            case "NVIDIA":
                return string.Equals(name, "DisplayDriver", StringComparison.OrdinalIgnoreCase)
                    || (StartsWith(name, "NVIDIA") && Has(full, "setup.exe") && (Has(full, "ListDevices.txt") || Has(full, "setup.cfg")));

            case "AMD":
                var amdNamed = StartsWith(name, "Radeon-") || StartsWith(name, "AMD-Software-") || StartsWith(name, "WU-")
                    || StartsWith(name, "Chipset_Software") || StartsWith(name, "Packages");
                return amdNamed && (Has(full, "Setup.exe") || Has(full, @"Bin64\ATISetup.exe")
                    || Has(full, @"Bin32\ATISetup.exe") || Has(full, "AMDInstallManager.exe")
                    || Has(full, @"Bin64\AMDInstallManager.exe"));

            case "Intel":
                var named = StartsWith(name, "gfx")
                    || (StartsWith(name, "Intel_") && name.Contains("Graphics", StringComparison.OrdinalIgnoreCase));
                return named && (Has(full, "Installer.exe") || Has(full, "igxpin.exe"));

            default:
                return false;
        }
    }
}
