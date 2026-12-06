using UltimateUpdater.Models.Settings;

namespace UltimateUpdater.ViewModels.Uninstall;

public sealed partial class UninstallerViewModel
{
    private const string TableId = "uninstaller";

    private static bool IsSortColumn(string? column) =>
        column is "name" or "publisher" or "version" or "size" or "installed" or "lastused" or "risk";

    private void LoadTableState()
    {
        if (Settings is not { } settings || !settings.Current.Ui.Tables.TryGetValue(TableId, out var state)
            || state is not { SortColumn: { } column } || !IsSortColumn(column))
            return;

        SortColumn = column;
        SortDescending = state.SortDescending;
    }

    private void SaveTableState()
    {
        if (Settings is not { } settings)
            return;

        var tables = settings.Current.Ui.Tables;
        if (!tables.TryGetValue(TableId, out var state) || state is null)
            tables[TableId] = state = new TableLayoutState();

        state.SortColumn = SortColumn;
        state.SortDescending = SortDescending;
        settings.SaveDeferred();
    }
}
