using UltimateUpdater.Services.Startup;
using UltimateUpdater.Services.Uninstall;

namespace UltimateUpdater.ViewModels.Uninstall;

/// <summary>
/// After a run: the services, scheduled tasks and autostart entries that still start a file of a removed program, shown
/// under that program in the leftover step. Display only: turning one off is the Startup window's job, reached through
/// <see cref="StartupRequested"/>, so this view model never touches the entries and never names the window.
/// </summary>
public sealed partial class UninstallerViewModel
{
    /// <summary>Set by the main window: opens the Startup window on the tab of the kind with the name in its search box. Null hides the button.</summary>
    internal Action<StartupKind, string>? StartupRequested { get; set; }

    private IReadOnlyList<UninstallResidue> _residue = [];

    /// <summary>The read of this run's residue; the leftover scan and a test await it.</summary>
    private async Task<IReadOnlyList<UninstallResidue>> FindResidueAsync(IReadOnlyList<InstalledProgramEntry> removed)
    {
        try
        {
            return await _backend.FindResidueAsync(removed, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logging.Warn($"Uninstaller: the check for services, tasks and autostart entries failed: {ex.GetType().Name}.");
            return [];
        }
    }

    /// <summary>Puts the stored residue under its programs' groups; a program with residue but no leftover gets a group of its own.</summary>
    private void AttachResidue()
    {
        if (_residue.Count == 0)
            return;

        foreach (var perProgram in _residue.GroupBy(item => item.Entry.Key, StringComparer.OrdinalIgnoreCase))
        {
            var group = LeftoverGroups.FirstOrDefault(
                existing => string.Equals(existing.Entry.Key, perProgram.Key, StringComparison.OrdinalIgnoreCase));
            if (group is null)
            {
                group = new UninstallLeftoverGroupViewModel(perProgram.First().Entry, []);
                LeftoverGroups.Add(group);
            }

            foreach (var item in perProgram)
                group.Residue.Add(new UninstallResidueRowViewModel(item, StartupRequested is null ? null : OpenStartupFor));
        }
    }

    private void OpenStartupFor(StartupKind kind, string name) => StartupRequested?.Invoke(kind, name);
}
