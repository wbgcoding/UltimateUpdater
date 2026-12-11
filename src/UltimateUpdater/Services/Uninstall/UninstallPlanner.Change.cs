using System.IO;
using System.Text.RegularExpressions;

namespace UltimateUpdater.Services.Uninstall;

/// <summary>
/// The plans for changing or repairing a program through its own setup window. They start from the same untrusted
/// registry text as a removal, so they go through the same parse and checks; they are started by
/// <see cref="UninstallChangeLauncher"/> as the user (the program asks for administrator rights itself when it needs
/// them), never by the elevated worker, so no plan here is ever <see cref="UninstallPlan.Elevated"/>.
/// </summary>
public static partial class UninstallPlanner
{
    /// <summary>
    /// The entry's ModifyPath as a plan. The command must be one absolute .exe plus arguments (no script host, no shell);
    /// for a machine entry the program must also sit where only administrators can change it, exactly as for a removal.
    /// A package's own <c>MsiExec /I{code}</c> command is taken as <c>msiexec /i code</c> built here from the product code.
    /// </summary>
    public static UninstallPlan PlanChange(InstalledProgramEntry entry, IUninstallFileProbe probe)
    {
        if (entry.Kind != UninstallEntryKind.Program || entry.NoModify || string.IsNullOrWhiteSpace(entry.ModifyPath))
            return Refuse(UninstallRefusal.NoCommand);

        if (UninstallRiskClassifier.IsOwnEntry(entry.Key))
            return Refuse(UninstallRefusal.OwnEntry);

        // Windows Installer's own command for this very package is rebuilt from the product code, never run as written.
        if (IsMsiOwnCommand(entry))
            return PlanMsiAction(UninstallMethod.Change, entry.MsiProductCode, ["/i"]);

        var plan = PlanCommand(
            UninstallMethod.Change, entry.ModifyPath, extraArguments: [], elevated: entry.Scope == UninstallScope.Machine,
            interactive: true, probe);

        if (!plan.IsRunnable)
            return plan;

        // A user-scope value can be written by any program running as the user, so a setup that sits in the places such
        // programs drop files (the temp folder, Downloads) is never started from here.
        if (entry.Scope != UninstallScope.Machine && IsInUserDropFolder(plan.Executable))
            return Refuse(UninstallRefusal.UntrustedLocation);

        return plan with { Elevated = false };
    }

    /// <summary>True for a file under the user's temp folder or Downloads folder.</summary>
    internal static bool IsInUserDropFolder(string executable)
    {
        var profile = System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile);
        string[] folders = [Path.GetTempPath(), string.IsNullOrEmpty(profile) ? string.Empty : Path.Combine(profile, "Downloads")];
        var full = Path.GetFullPath(executable);
        return folders.Any(folder => folder.Length > 0
            && full.StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Repair for an MSI package only: <c>msiexec /f {code}</c> with the product code and nothing taken from the
    /// registry text. No other installer has a repair switch the app could trust, so nothing else is planned.
    /// </summary>
    public static UninstallPlan PlanRepair(InstalledProgramEntry entry)
    {
        if (entry.Kind != UninstallEntryKind.Program || entry.NoRepair || string.IsNullOrEmpty(entry.MsiProductCode))
            return Refuse(UninstallRefusal.NoCommand);

        if (UninstallRiskClassifier.IsOwnEntry(entry.Key))
            return Refuse(UninstallRefusal.OwnEntry);

        return PlanMsiAction(UninstallMethod.Repair, entry.MsiProductCode, ["/f", "/norestart"]);
    }

    private static UninstallPlan PlanMsiAction(UninstallMethod method, string? productCode, string[] switches)
    {
        if (productCode is null || !ProductCodeRegex().IsMatch(productCode))
            return Refuse(UninstallRefusal.Unparseable);

        return new UninstallPlan
        {
            Method = method,
            Executable = Path.Combine(System.Environment.SystemDirectory, "msiexec.exe"),
            Arguments = [.. switches, productCode],
            Elevated = false,
            Interactive = true,
        };
    }

    /// <summary>The ModifyPath is Windows Installer's own command for this very package (<c>MsiExec.exe /I{code}</c>).</summary>
    private static bool IsMsiOwnCommand(InstalledProgramEntry entry)
    {
        if (string.IsNullOrEmpty(entry.MsiProductCode))
            return false;

        var path = entry.ModifyPath.Trim();
        var match = MsiModifyCommandRegex().Match(path);
        return match.Success && string.Equals(match.Groups["code"].Value, entry.MsiProductCode, StringComparison.OrdinalIgnoreCase);
    }

    [GeneratedRegex(@"^\{[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\}$", RegexOptions.CultureInvariant)]
    private static partial Regex ProductCodeRegex();

    [GeneratedRegex(@"^msiexec(\.exe)?\s+/[iI]\s*(?<code>\{[0-9A-Fa-f\-]{36}\})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MsiModifyCommandRegex();
}
