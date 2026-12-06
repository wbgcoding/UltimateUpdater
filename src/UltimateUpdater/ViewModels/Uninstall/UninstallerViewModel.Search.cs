using UltimateUpdater.Services.Uninstall;

namespace UltimateUpdater.ViewModels.Uninstall;

public partial class UninstallerViewModel
{
    internal static bool MatchesFolderOrCommand(InstalledProgramEntry entry, string query)
    {
        var trimmed = query.Trim();
        return trimmed.Length >= 2
            && (entry.InstallLocation.Contains(trimmed, StringComparison.CurrentCultureIgnoreCase)
                || entry.QuietUninstallString.Contains(trimmed, StringComparison.CurrentCultureIgnoreCase)
                || entry.UninstallString.Contains(trimmed, StringComparison.CurrentCultureIgnoreCase));
    }
}
