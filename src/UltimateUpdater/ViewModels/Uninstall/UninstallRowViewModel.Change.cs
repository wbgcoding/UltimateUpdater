namespace UltimateUpdater.ViewModels.Uninstall;

/// <summary>What the entry itself offers besides removal: changing it (its own setup window) and, for an MSI package, repairing it.</summary>
public sealed partial class UninstallRowViewModel
{
    /// <summary>The entry has a ModifyPath and does not say NoModify.</summary>
    public bool HasModifyCommand => Entry.ModifyPath.Length > 0 && !Entry.NoModify;

    /// <summary>
    /// The entry is an MSI package (it names a product code) and does not say NoRepair. Repair is offered for MSI only:
    /// there is no vendor-neutral repair flag for any other installer, and the app never guesses one.
    /// </summary>
    public bool HasRepairCommand => !string.IsNullOrEmpty(Entry.MsiProductCode) && !Entry.NoRepair;
}
