using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Services.Uninstall;

namespace UltimateUpdater.ViewModels.Uninstall;

/// <summary>
/// Repair and Change: the program's own setup window (or Windows Installer's repair) started as the user, for one row.
/// No restore point, no progress window and no history line: nothing is removed, and the program decides what happens next.
/// </summary>
public sealed partial class UninstallerViewModel
{
    /// <summary>True from the start of a change or repair until its window is closed (the program itself is never ended).</summary>
    [ObservableProperty]
    private bool isChanging;

    partial void OnIsChangingChanged(bool value) => OnBusyChanged();

    /// <summary>
    /// Asks before the program's window opens; the third argument is the program that would start, shown in the dialog
    /// so a person sees what a registry value points at. Replaced by tests; the default is the themed confirm dialog.
    /// </summary>
    internal Func<UninstallRowViewModel, UninstallMethod, string, bool> ConfirmChange { get; set; } = (row, method, executable) =>
        Dialogs.Confirm(
            string.Format(LocalizationService.Instance["UninstallerChangeConfirm"], row.Name),
            string.Format(LocalizationService.Instance["UninstallerChangeConfirmProgram"], executable),
            LocalizationService.Instance[ConfirmButtonKey(method)]);

    private static string ConfirmButtonKey(UninstallMethod method) =>
        method == UninstallMethod.Repair ? "UninstallerRepair" : "UninstallerChange";

    /// <summary>The one ticked row the bottom bar's Repair and Change buttons act on; null with none or several ticked.</summary>
    private UninstallRowViewModel? SingleTickedRow => SelectedRows is [var only] ? only : null;

    public bool ShowsChangeButton => !IsBusy && SingleTickedRow is { HasChangePlan: true };

    public bool ShowsRepairButton => !IsBusy && SingleTickedRow is { HasRepairPlan: true };

    /// <summary>Starts the change or repair of <paramref name="row"/> after the person agreed. Refused while another run is going; a window that cannot ask (headless run) answers no to the confirmation.</summary>
    internal async Task ChangeOrRepairAsync(UninstallRowViewModel row, UninstallMethod method)
    {
        // A row of the saved listing is read from a user-writable cache file: nothing starts before the fresh read confirmed it, and the plan below is made from the confirmed entry.
        if (IsBusy || !row.IsVerified)
            return;

        var plan = method == UninstallMethod.Repair ? RowActions.PlanRepair(row.Entry) : RowActions.PlanChange(row.Entry);
        if (!plan.IsRunnable || plan.Method != method)
            return;

        if (!ConfirmChange(row, method, plan.Executable))
            return;

        // The dialog pumps messages: a run or leftover step may have started meanwhile (a main-window row routed through this window); the vendor setup never runs beside it.
        if (IsBusy || !row.IsVerified)
            return;

        SelectionNote = string.Empty;
        var result = UninstallChangeResult.NotStarted;
        using var wait = new CancellationTokenSource();
        _changeWait = wait;
        IsChanging = true;
        try
        {
            // The wait ends with the program's window, or here by "stop waiting" or the window's close; the program itself is never ended.
            result = await Task.Run(() => RowActions.RunChange(plan, wait.Token));
            if (!result.Started)
                SelectionNote = string.Format(Loc["UninstallerChangeFailed"], row.Name);
        }
        finally
        {
            _changeWait = null;
            IsChanging = false;
        }

        if (result.NeedsRestart)
            await OfferRestartAsync(row);
    }

    /// <summary>The program asked for a restart (the repair never restarts by itself): the note names it and the countdown window, cancellable, is the choice.</summary>
    private async Task OfferRestartAsync(UninstallRowViewModel row)
    {
        SelectionNote = string.Format(Loc["UninstallProgressNeedsRestart"], row.Name);
        if (RestartRequest is not { } request)
            return;

        try
        {
            Logging.Info("Uninstaller: restart requested after a change or repair");
            await request(row.Name);
        }
        catch (Exception ex)
        {
            Logging.Warn($"Uninstaller: restart request failed: {ex.Message}");
        }
    }

    /// <summary>Cancels the wait of the change in progress, so a long-lived "change" program never holds the window busy for good.</summary>
    private CancellationTokenSource? _changeWait;

    /// <summary>"Stop waiting": ends only the wait (the busy state), never the program the change started.</summary>
    [RelayCommand]
    internal void StopWaitingForChange()
    {
        try
        {
            _changeWait?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The wait ended on its own in the same moment.
        }
    }

    [RelayCommand]
    private Task ChangeSelected() =>
        SingleTickedRow is { } row ? ChangeOrRepairAsync(row, UninstallMethod.Change) : Task.CompletedTask;

    [RelayCommand]
    private Task RepairSelected() =>
        SingleTickedRow is { } row ? ChangeOrRepairAsync(row, UninstallMethod.Repair) : Task.CompletedTask;
}
