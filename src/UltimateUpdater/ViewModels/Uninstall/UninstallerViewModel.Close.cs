namespace UltimateUpdater.ViewModels.Uninstall;

public sealed partial class UninstallerViewModel
{
    internal Func<string, string, bool> ConfirmCloseWithTicks { get; set; } =
        (question, closeLabel) => Dialogs.Confirm(question, string.Empty, closeLabel);

    internal bool TryClearSearchOnEscape()
    {
        if (SearchText.Length == 0)
            return false;

        SearchText = string.Empty;
        return true;
    }

    internal bool CanCloseWindow()
    {
        if (IsRunning)
            return true;

        var count = SelectedCount;
        if (count == 0)
            return true;

        var question = count == 1 ? Loc["UninstallerCloseWithTicksOne"] : Loc["UninstallerCloseWithTicks"];
        return ConfirmCloseWithTicks(string.Format(question, count), Loc["UninstallerCloseAnyway"]);
    }
}
