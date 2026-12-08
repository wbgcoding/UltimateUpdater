using UltimateUpdater.Services.Uninstall;

namespace UltimateUpdater.ViewModels.Uninstall;

public sealed partial class UninstallerViewModel
{
    private UninstallRowActions? _rowActions;

    /// <summary>The shell and clipboard hand-offs every row's context menu uses.</summary>
    internal UninstallRowActions RowActions => _rowActions ??= new UninstallRowActions(_logging);

    /// <summary>A row of the table, wired to the selection rules and to the menu's hand-offs.</summary>
    private UninstallRowViewModel NewRow(UninstallListing listing) =>
        new(listing, OnRowSelectionChanged) { Actions = RowActions, ProgramActionRequested = ChangeOrRepairAsync };
}
