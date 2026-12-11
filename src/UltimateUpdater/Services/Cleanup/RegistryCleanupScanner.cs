using System.IO;
using System.Security.AccessControl;
using Microsoft.Win32;

namespace UltimateUpdater.Services.Cleanup;

/// <summary>
/// The actual registry I/O behind <see cref="RegistryCleanupCategory"/>: enumerate, judge (via
/// <see cref="RegistryCleanupSafety"/>, which is what carries the unit tests), delete. This class is the
/// impure edge (same role as <c>CleanupService.TryWriteSagesetProfile</c>) so it is exercised through a
/// live run rather than a unit test; nothing in here decides "broken" on its own, it only reads what
/// <see cref="RegistryCleanupSafety"/> already judged pure.
/// </summary>
public static partial class RegistryCleanupScanner
{
    /// <summary>Every place a packed MSI product code is registered when the product is genuinely
    /// installed: per-machine (native and the WOW6432Node view for a 32-bit product) and per-user.</summary>
    private static readonly string[] MsiProductRoots =
    [
        @"HKLM\SOFTWARE\Classes\Installer\Products",
        @"HKLM\SOFTWARE\WOW6432Node\Classes\Installer\Products",
        @"HKCU\SOFTWARE\Microsoft\Installer\Products",
    ];

    /// <summary>Every root key a category's scan/delete could touch; exactly what gets backed up first.</summary>
    public static IReadOnlyList<string> RootKeys(RegistryCleanupCategory category) => category switch
    {
        RegistryCleanupCategory.UninstallEntries => WindowsRegistryRoots.Uninstall,
        _ => [],
    };

    /// <summary>
    /// Whether a key belongs to the category being cleaned right now. A finding carries its own category,
    /// but that says nothing about the target currently doing the deleting: the elevated worker gives every
    /// selected target the same flat finding list, so the key path itself is measured against the roots of
    /// the target at hand. A finding is always a whole SUBKEY below a root: the root itself ("delete this
    /// whole key") and any finding that names a value are refused here at the source, whatever produced them.
    /// </summary>
    public static bool IsUnderRoots(RegistryCleanupCategory category, string keyPath, string? valueName)
    {
        if (string.IsNullOrWhiteSpace(keyPath) || valueName is not null)
            return false;

        return RootKeys(category).Any(root => keyPath.StartsWith(root + '\\', StringComparison.OrdinalIgnoreCase));
    }

    public static IReadOnlyList<RegistryFinding> Scan(
        RegistryCleanupCategory category, CancellationToken cancellationToken, LoggingService? logging = null)
    {
        var findings = category == RegistryCleanupCategory.UninstallEntries
            ? ScanUninstallEntries(cancellationToken)
            : [];

        // A TrustedInstaller-owned key (a few stock entries) always fails to delete with "Attempted to perform an unauthorized
        // operation" once the user confirms. Never worth offering, and never worth taking ownership just
        // to make it deletable: dropped here, at scan time, so the row never shows up in the first place.
        // One summary line, not one per key: a normal machine has dozens of these and they buried the log.
        var result = new List<RegistryFinding>(findings.Count);
        var skipped = new List<string>();
        foreach (var finding in findings)
        {
            if (CanDelete(finding))
                result.Add(finding);
            else
                skipped.Add(finding.KeyPath);
        }

        if (skipped.Count > 0)
            logging?.Info(NotOfferedSummary(category, skipped));

        return result;
    }

    /// <summary>The log line for findings left out because they cannot be deleted: the count, then the first
    /// few key paths so a specific key can still be found in the log.</summary>
    internal static string NotOfferedSummary(RegistryCleanupCategory category, IReadOnlyList<string> keyPaths)
    {
        const int Shown = 3;
        var sample = string.Join(", ", keyPaths.Take(Shown));
        var more = keyPaths.Count > Shown ? $" and {keyPaths.Count - Shown} more" : string.Empty;
        return $"Registry cleanup ({category}): {keyPaths.Count} entr{(keyPaths.Count == 1 ? "y" : "ies")} cannot be deleted with the rights available and {(keyPaths.Count == 1 ? "is" : "are")} not offered: {sample}{more}.";
    }

    /// <summary>
    /// True when this finding could actually be removed: a whole key needs delete access on itself AND
    /// every subkey a real subtree delete would have to remove (a TrustedInstaller ACE commonly sits on
    /// one nested key, not the root of the entry). A finding that names a value is never deletable.
    /// Never changes anything, purely a probe: opening with a right does not use it.
    /// </summary>
    private static bool CanDelete(RegistryFinding finding) =>
        finding.ValueName is null && CanDeleteKeyTree(finding.KeyPath);

    /// <summary>Test-only seam for the gate above: never a real UAC prompt, never a real elevated worker,
    /// just the same permission probe run against a scratch key the test itself owns.</summary>
    internal static bool CanDeleteForTest(RegistryFinding finding) => CanDelete(finding);

    private static bool CanDeleteKeyTree(string keyPath, int depth = 0)
    {
        // OpenSubKey follows a registry link, so a link cycle would otherwise recurse without end. The real
        // delete refuses a tree this deep as well, so such a finding could never be removed anyway.
        if (depth > RegistryBackupService.MaxKeyDepth)
            return false;

        // Delete alone is not enough to walk the subtree: DeleteSubKeyTree itself needs to enumerate every
        // child before it can delete them (.NET's GetSubKeyNames calls RegQueryInfoKey first, which itself
        // needs KEY_QUERY_VALUE), so this probe requests all three rights together.
        using var key = OpenForRights(keyPath, RegistryRights.Delete | RegistryRights.ReadKey);
        if (key is null)
            return false;

        string[] children;
        try
        {
            children = key.GetSubKeyNames();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }

        foreach (var child in children)
        {
            if (!CanDeleteKeyTree($@"{keyPath}\{child}", depth + 1))
                return false;
        }

        return true;
    }

    private static bool Dispose(RegistryKey key)
    {
        key.Dispose();
        return true;
    }

    private static RegistryKey? OpenForRights(string keyPath, RegistryRights rights)
    {
        var separator = keyPath.IndexOf('\\');
        if (separator <= 0)
            return null;

        var root = keyPath[..separator] switch
        {
            "HKLM" => Registry.LocalMachine,
            "HKCU" => Registry.CurrentUser,
            _ => null,
        };

        try
        {
            return root?.OpenSubKey(keyPath[(separator + 1)..], RegistryKeyPermissionCheck.Default, rights);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

    /// <summary>Test seam, run after the last check and right before a delete call, so a test can remove the
    /// entry in exactly that gap. Per async flow, so parallel tests never see each other's hook.</summary>
    internal static readonly AsyncLocal<Action?> BeforeDeleteForTest = new();

    /// <summary>
    /// Deletes exactly the findings given. Every finding is re-judged with the SAME category-specific logic
    /// the scan used, immediately before its delete call: the no-throw delete overloads only cover a value
    /// that went away ENTIRELY, so a value a program repaired in the meantime (present again, with
    /// different content) would otherwise be deleted anyway. Real time passes while the user reviews the
    /// confirmation dialog, so a finding is a snapshot, never a standing permission to delete.
    /// </summary>
    public static int Delete(
        IReadOnlyList<RegistryFinding> findings, LoggingService logging, CancellationToken cancellationToken = default)
    {
        var deleted = 0;
        foreach (var finding in findings)
        {
            // Cancellation ends the run between findings, never inside one, and reports what is already gone
            // instead of throwing, so the caller's count stays truthful.
            if (cancellationToken.IsCancellationRequested)
            {
                logging.Info($"Registry cleanup: cancelled after {deleted} deletion(s).");
                break;
            }

            if (finding.ValueName is not null)
            {
                logging.Warn($"Registry cleanup: '{finding.DisplayName}' ({finding.KeyPath}) names a value; only whole keys are removed, skipping.");
                continue;
            }

            if (!IsStillBroken(finding))
            {
                logging.Info($"Registry cleanup: '{finding.DisplayName}' ({finding.KeyPath}) no longer looks broken; skipping.");
                continue;
            }

            try
            {
                var (parent, name) = SplitParentAndName(finding.KeyPath);
                using var parentKey = OpenWritable(parent, logging);
                if (parentKey is null)
                    continue; // could not open it: nothing was actually deleted, do not count it

                // Handle-based tree delete: no name is resolved twice, so a link planted after the check
                // can never be followed into another hive (HKCU and HKLM alike).
                var status = RegistryBackupService.DeleteKeyTreeLinkSafe(
                    parentKey.Handle, name, out var ntStatus, BeforeDeleteForTest.Value);
                switch (status)
                {
                    case RegistryBackupService.KeyTreeDeleteStatus.Deleted:
                        deleted++;
                        break;
                    case RegistryBackupService.KeyTreeDeleteStatus.NotFound:
                        logging.Info($"Registry cleanup: '{finding.DisplayName}' ({finding.KeyPath}) was already gone; not counted.");
                        break;
                    case RegistryBackupService.KeyTreeDeleteStatus.RefusedLink:
                        logging.Warn($"Registry cleanup: '{finding.DisplayName}' ({finding.KeyPath}) contains a registry link; not deleting it.");
                        break;
                    case RegistryBackupService.KeyTreeDeleteStatus.OpenFailed:
                        logging.Warn($"Registry cleanup: could not open '{finding.DisplayName}' ({finding.KeyPath}) for a safe delete; not deleting it.");
                        break;
                    default:
                        logging.Warn($"Registry cleanup: could not remove '{finding.DisplayName}' ({finding.KeyPath}): status 0x{ntStatus:X8}; not counted.");
                        break;
                }
            }
            catch (ArgumentException)
            {
                // The throwing overloads report an entry that vanished since the last check as an
                // ArgumentException: it is gone, but not by this run, so it is not counted as deleted.
                logging.Info($"Registry cleanup: '{finding.DisplayName}' ({finding.KeyPath}) was already gone; not counted.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                           or System.Security.SecurityException)
            {
                logging.Warn($"Registry cleanup: could not remove '{finding.DisplayName}' ({finding.KeyPath}): {ex.Message}");
            }
        }

        return deleted;
    }

    private static List<RegistryFinding> ScanUninstallEntries(CancellationToken cancellationToken)
    {
        var findings = new List<RegistryFinding>();
        foreach (var root in WindowsRegistryRoots.Uninstall)
        {
            foreach (var subKeyName in SubKeyNames(root))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var keyPath = $@"{root}\{subKeyName}";

                // Windows itself never shows a SystemComponent=1 entry in "Apps & features" (shared
                // runtimes, update packages), never a target here, removing one can break whatever
                // still depends on it even though ITS OWN path looks gone.
                if (ReadDwordValue(keyPath, "SystemComponent") == 1)
                    continue;

                var displayName = ReadValue(keyPath, "DisplayName");
                if (string.IsNullOrWhiteSpace(displayName))
                    continue;

                if (TryJudgeUninstallEntryBroken(keyPath, out var claimedPath))
                    findings.Add(new RegistryFinding(RegistryCleanupCategory.UninstallEntries, keyPath, null, displayName!, claimedPath));
            }
        }

        return findings;
    }

    /// <summary>
    /// One entry's broken/kept judgment, shared between the scan and the re-check
    /// <see cref="IsStillBroken"/> does right before deleting. An MSI-based uninstall command
    /// (<c>MsiExec /X{GUID}</c>) is judged by whether that product code is still registered ANYWHERE a real
    /// install would leave it, not by file existence: the command never names a file. Broken only when the
    /// product code is registered nowhere AND there is no InstallLocation either; either present means
    /// keep, the same "existence anywhere proves keep" rule as the file-path side. Every other entry falls
    /// back to the DisplayIcon/UninstallString file-path judgment, which aborts (never broken) on a field
    /// it cannot confidently parse.
    /// </summary>
    internal static bool TryJudgeUninstallEntryBroken(string keyPath, out string claimedPath)
    {
        var uninstallString = ReadValue(keyPath, "UninstallString");
        var productCode = RegistryCleanupSafety.ExtractMsiProductCode(uninstallString);

        if (productCode is not null)
        {
            var packed = RegistryCleanupSafety.PackProductCode(productCode);
            var registered = packed is not null && MsiProductRoots.Any(root => KeyExists($@"{root}\{packed}"));
            var installLocation = ReadValue(keyPath, "InstallLocation");

            if (registered || !string.IsNullOrWhiteSpace(installLocation))
            {
                claimedPath = string.Empty;
                return false;
            }

            claimedPath = uninstallString!;
            return true;
        }

        if (RegistryCleanupSafety.TryGetAllBrokenPaths(
                [ReadValue(keyPath, "DisplayIcon"), uninstallString], ExistsInAnyView, out var brokenPaths))
        {
            // A moved uninstaller or icon does not make the program gone: while its install folder is still
            // there (in either registry view), the entry stays in Apps and Features.
            if (ReadValue(keyPath, "InstallLocation")?.Trim().Trim('"') is { Length: > 0 } location
                && ExistsInAnyView(location))
            {
                claimedPath = string.Empty;
                return false;
            }

            claimedPath = brokenPaths[0];
            return true;
        }

        claimedPath = string.Empty;
        return false;
    }

    /// <summary>
    /// Splits an HKLM key path at the longest cleanup root it equals or lies below (matched on a segment
    /// boundary, so <c>...\Run</c> never claims <c>...\RunOnce</c>). Remainder is empty when the path is
    /// the root itself. Null when no root covers the path: nothing outside the roots is ever opened for
    /// writing.
    /// </summary>
    internal static (string Root, string Remainder)? SplitAtHklmRoot(string keyPath)
    {
        string? best = null;
        foreach (var category in Enum.GetValues<RegistryCleanupCategory>())
        {
            foreach (var root in RootKeys(category))
            {
                if (!root.StartsWith(@"HKLM\", StringComparison.OrdinalIgnoreCase)
                    || (best is not null && root.Length <= best.Length))
                {
                    continue;
                }

                if (keyPath.Equals(root, StringComparison.OrdinalIgnoreCase)
                    || keyPath.StartsWith(root + '\\', StringComparison.OrdinalIgnoreCase))
                {
                    best = root;
                }
            }
        }

        return best is null ? null : (best, keyPath.Length == best.Length ? string.Empty : keyPath[(best.Length + 1)..]);
    }

    private static (string Parent, string Name) SplitParentAndName(string keyPath)
    {
        var lastSeparator = keyPath.LastIndexOf('\\');
        return (keyPath[..lastSeparator], keyPath[(lastSeparator + 1)..]);
    }
}
