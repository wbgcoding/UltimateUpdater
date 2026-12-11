using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Services.Uninstall;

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

    /// <summary>Asked to start a change or repair of this row; set by the window's view model, which confirms and runs it.</summary>
    internal Func<UninstallRowViewModel, UninstallMethod, Task>? ProgramActionRequested { get; set; }

    /// <summary>The entry's change command passed the planner's checks (one real .exe, a trusted place, no script host), so it can be offered. Never on a row of the saved listing that no full read confirmed yet: like a removal, a change waits for the confirmation.</summary>
    public bool HasChangePlan => IsVerified && HasModifyCommand && Actions?.PlanChange(Entry).IsRunnable == true;

    /// <summary>The entry is an MSI package that can be repaired (on a confirmed row only, like <see cref="HasChangePlan"/>).</summary>
    public bool HasRepairPlan => IsVerified && HasRepairCommand && Actions?.PlanRepair(Entry).IsRunnable == true;

    public string RepairHeader => LocalizationService.Instance["UninstallerMenuRepair"];

    public string ChangeHeader => LocalizationService.Instance["UninstallerMenuChange"];

    [RelayCommand]
    private Task RepairProgram() =>
        HasRepairPlan ? ProgramActionRequested?.Invoke(this, UninstallMethod.Repair) ?? Task.CompletedTask : Task.CompletedTask;

    [RelayCommand]
    private Task ChangeProgram() =>
        HasChangePlan ? ProgramActionRequested?.Invoke(this, UninstallMethod.Change) ?? Task.CompletedTask : Task.CompletedTask;
}
