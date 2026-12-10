using UltimateUpdater.Services.App;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.ViewModels.Cleanup;

// One question before the normal confirmation: a long step is ticked and the PC runs on its battery alone.
public partial class CleanupViewModel
{
    /// <summary>Test seam: answers the battery question (headline, body) instead of showing it.</summary>
    internal Func<string, string, bool>? BatteryConfirmOverride { get; set; }

    /// <summary>
    /// Whether the selection holds a long step (repair, rotational-disk optimisation, old Windows folder) while the
    /// PC runs on battery alone. A pure read of the selection and the power state.
    /// </summary>
    public bool HasLongStepOnBattery =>
        Items.Any(i => IsInRunScope(i) && CleanupPowerCheck.IsLongStep(i.Target)) && CleanupPowerCheck.IsOnBatteryOnly();

    /// <summary>
    /// Asks once whether to start anyway; true = go on. Headless runs never ask (the automation rules decide
    /// about power there), and nothing is asked without a long step or off battery.
    /// </summary>
    public bool ConfirmBatteryBeforeRun()
    {
        if (Unattended || !HasLongStepOnBattery)
            return true;

        var headline = Loc["CleanupBatteryHeadline"];
        var body = Loc["CleanupBatteryBody"];
        return BatteryConfirmOverride is { } answer
            ? answer(headline, body)
            : Dialogs.Confirm(headline, body, confirmText: Loc["CleanupBatteryContinue"], cancelText: Loc["CleanupBatteryWait"]);
    }
}
