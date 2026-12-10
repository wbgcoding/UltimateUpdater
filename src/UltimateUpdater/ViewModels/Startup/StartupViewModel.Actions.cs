using System.Globalization;
using UltimateUpdater.Services.App;
using UltimateUpdater.Services.Elevation;
using UltimateUpdater.Services.Startup;

namespace UltimateUpdater.ViewModels.Startup;

// What the menu items do. Each action asks first where the spec says so, runs the change (in the account's own session
// when it can, as one batch through the elevated helper when it must), shows a line for a refusal or failure and then
// reads the tab again so the table shows what Windows now says.
public sealed partial class StartupViewModel
{
    internal enum ServiceChange
    {
        Start,
        Stop,
        Restart,
        StartType,
    }

    /// <summary>The red question before a change: headline, text, primary button. A test swaps it; the default is the app's dialog.</summary>
    internal Func<string, string, string, bool> Confirm { get; set; } = (headline, text, primary) =>
        Dialogs.Confirm(headline, text, primary, destructive: true);

    private string Format(string key, params object[] args)
    {
        var loc = Loc;
        return string.Format(CultureInfo.CurrentCulture, loc[key], args);
    }

    /// <summary>Runs one user action: one at a time, the status line cleared first, the tab read again after.</summary>
    private async Task RunChangeAsync(Func<Task> change)
    {
        if (IsBusy)
            return;

        IsBusy = true;
        ClearStatus();
        SetUndo(string.Empty, null);
        try
        {
            await change();
        }
        catch (OperationCanceledException)
        {
            // the window closed during the change
        }
        finally
        {
            IsBusy = false;
        }

        if (!_lifetime.IsCancellationRequested)
            await LoadAsync(ActiveSection, force: true);
    }

    private void ReportFailed(StartupRowViewModel row) =>
        SetStatus(Format("StartupChangeFailed", row.Name, Loc["AutostartChangeFailed"]), error: true);

    /// <summary>Sends one batch to the elevated helper and turns the answer into the status line; true when every item was applied.</summary>
    private async Task<bool> RunAdminAsync(StartupRowViewModel row, params StartupChangeRequest?[] requests)
    {
        if (requests.Any(request => request is null))
        {
            ReportFailed(row);
            return false;
        }

        var result = await _changer.ApplyAdminAsync(requests!, _lifetime.Token);
        switch (result.Outcome)
        {
            case StartupAdminOutcome.Done:
                return true;
            case StartupAdminOutcome.Declined:
                SetStatus(Loc["StartupNeedsAdminCancelled"], error: true);
                return false;
            default:
                ReportFailed(row);
                return false;
        }
    }

    /// <summary>Enable or disable an app entry or a task.</summary>
    internal async Task SwitchAsync(StartupRowViewModel row, bool enabled)
    {
        var entry = row.Entry;
        if (entry.Locked)
            return;

        if (!enabled && row.IsRisky && !Confirm(Loc["StartupConfirmRiskyTitle"], Format("StartupConfirmRiskyText", row.Name), Loc["StartupConfirmChange"]))
            return;

        await RunChangeAsync(async () =>
        {
            var outcome = await Task.Run(() => _changer.SetEnabled(entry, enabled));
            switch (outcome)
            {
                case StartupChangeOutcome.Done:
                case StartupChangeOutcome.OpenedSettings:
                    break;
                case StartupChangeOutcome.NeedsElevation:
                    await RunAdminAsync(row, StartupChanger.SwitchRequest(entry, enabled));
                    break;
                default:
                    ReportFailed(row);
                    break;
            }
        });
    }

    /// <summary>Starts an app entry now, as the signed-in user.</summary>
    internal Task StartNowAsync(StartupRowViewModel row) => RunChangeAsync(async () =>
    {
        if (await Task.Run(() => _changer.Start(row.Entry)) != StartupChangeOutcome.Done)
            ReportFailed(row);
    });

    /// <summary>Runs a task through the Task Scheduler; a task the account may not run goes to the helper.</summary>
    internal Task RunTaskAsync(StartupRowViewModel row) => RunChangeAsync(async () =>
    {
        switch (await Task.Run(() => _changer.Start(row.Entry)))
        {
            case StartupChangeOutcome.Done:
                break;
            case StartupChangeOutcome.NeedsElevation:
                await RunAdminAsync(row, StartupChanger.TaskRunRequest(row.Entry));
                break;
            default:
                ReportFailed(row);
                break;
        }
    });

    internal async Task DeleteTaskAsync(StartupRowViewModel row)
    {
        if (!CanDeleteTask(row.Entry)
            || !Confirm(Loc["StartupConfirmDeleteTaskTitle"], Format("StartupConfirmDeleteTaskText", row.Name), Loc["StartupConfirmDelete"]))
        {
            return;
        }

        await RunChangeAsync(() => RunAdminAsync(row, StartupChanger.TaskDeleteRequest(row.Entry)));
    }

    internal async Task RemoveBrokenAsync(StartupRowViewModel row)
    {
        var entry = row.Entry;
        if (!entry.TargetMissing
            || !Confirm(Loc["StartupConfirmRemoveBrokenTitle"], Format("StartupConfirmRemoveBrokenText", entry.ExecutablePath ?? row.Name), Loc["StartupConfirmRemove"]))
        {
            return;
        }

        await RunChangeAsync(async () =>
        {
            if (await _changer.RemoveBrokenAsync(entry, _lifetime.Token) != StartupChangeOutcome.Done)
                ReportFailed(row);
        });
    }

    /// <summary>
    /// Start, stop, restart or a new start type of a service: always one batch through the elevated helper. A stop names
    /// the running dependents so the helper stops them first; the question comes before the prompt.
    /// </summary>
    internal async Task ServiceActionAsync(StartupRowViewModel row, ServiceChange change, StartupServiceStartType? startType = null)
    {
        var entry = row.Entry;
        if (entry.Locked || entry.Kind != StartupKind.Service)
            return;

        switch (change)
        {
            case ServiceChange.StartType:
                if (startType is not { } type || entry.StartType == type || !ConfirmStartType(row, type))
                    return;

                break;
            case ServiceChange.Stop or ServiceChange.Restart:
                if (!Confirm(Loc["StartupConfirmServiceStopTitle"], Format("StartupConfirmServiceStopText", row.Name), Loc["StartupConfirmChange"]))
                    return;

                break;
        }

        await RunChangeAsync(() =>
        {
            StartupChangeRequest?[] requests = change switch
            {
                ServiceChange.Start => [StartupChanger.ServiceRequest(entry, StartupChangeRequest.ServiceStart)],
                ServiceChange.Stop => [StartupChanger.ServiceRequest(entry, StartupChangeRequest.ServiceStop, DependentsOf(entry))],
                ServiceChange.Restart =>
                [
                    StartupChanger.ServiceRequest(entry, StartupChangeRequest.ServiceStop, DependentsOf(entry)),
                    StartupChanger.ServiceRequest(entry, StartupChangeRequest.ServiceStart),
                ],
                _ => [StartupChanger.StartTypeRequest(entry, startType!.Value)],
            };
            return RunAdminAsync(row, requests);
        });
    }

    private bool ConfirmStartType(StartupRowViewModel row, StartupServiceStartType type)
    {
        var entry = row.Entry;
        var microsoft = entry.IsSystem || entry.RiskReason is StartupRiskReason.Microsoft or StartupRiskReason.SystemCritical;
        var previous = entry.StartType is { } old ? StartupRowViewModel.StartTypeName(old) : string.Empty;
        return Confirm(
            Loc["StartupConfirmServiceTitle"],
            Format(microsoft ? "StartupConfirmServiceText" : "StartupConfirmServiceOtherText", row.Name, previous),
            Loc["StartupConfirmChange"]);
    }

    private IReadOnlyList<string> DependentsOf(StartupEntry entry)
    {
        if (entry.ServiceName is not { } name)
            return [];

        try
        {
            return DependentsReader(name);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _logging.Warn($"Startup window: the dependents of a service could not be read: {ex.GetType().Name}.");
            return [];
        }
    }

    /// <summary>The running dependents of a service; a test swaps it so no real service is asked.</summary>
    internal Func<string, IReadOnlyList<string>> DependentsReader { get; set; } = name => new StartupServiceControl().RunningDependents(name);
}
