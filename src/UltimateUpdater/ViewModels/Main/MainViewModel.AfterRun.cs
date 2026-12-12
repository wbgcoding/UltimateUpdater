using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace UltimateUpdater.ViewModels.Main;

/// <summary>What the PC does once the update run that is going on has ended.</summary>
public enum AfterRunChoice
{
    Nothing,
    RestartIfNeeded,
    Shutdown,
}

// "When done" choice: restart or shut down once the run ended cleanly. Always through the countdown window.
public partial class MainViewModel
{
    /// <summary>The choice for the run in progress. Reset to <see cref="AfterRunChoice.Nothing"/> at every run end, so it never carries over to the next run.</summary>
    [ObservableProperty]
    private AfterRunChoice afterRunAction;

    /// <summary>One line below the toolbar saying why the chosen action did not happen; empty when there is none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAfterRunNote))]
    private string afterRunNote = string.Empty;

    public bool HasAfterRunNote => AfterRunNote.Length > 0;

    [RelayCommand]
    private void DismissAfterRunNote() => AfterRunNote = string.Empty;

    /// <summary>The combo's selection: the choice's number, in the order of its three items.</summary>
    public int AfterRunIndex
    {
        get => (int)AfterRunAction;
        set
        {
            if (Enum.IsDefined((AfterRunChoice)value))
                AfterRunAction = (AfterRunChoice)value;
        }
    }

    partial void OnAfterRunActionChanged(AfterRunChoice value) => OnPropertyChanged(nameof(AfterRunIndex));

    /// <summary>How long a chosen action waits for another activity (cleanup, uninstaller) before it gives up. A test shortens it.</summary>
    internal TimeSpan AfterRunBusyWaitCap { get; set; } = TimeSpan.FromMinutes(30);

    /// <summary>How often the wait looks again.</summary>
    internal TimeSpan AfterRunBusyPoll { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Set while the chosen action takes over the restart question, so the reboot dialog stays away (the banner still goes up).</summary>
    private bool _afterRunOwnsReboot;

    /// <summary>Called once when a run ends, in place of calling <see cref="ReportRebootsFor"/> directly. Reads and resets the choice, then either lets the usual reboot reporting run or hands the decision to the power prompt.</summary>
    private void FinishRun(IReadOnlyCollection<UpdateRowViewModel> batch, bool stopped)
    {
        // Counts are final here; the notice comes before any power action the run chose.
        ReportRunFinished(batch);
        NoteTaskbarRunEnd(batch);
        AnnounceInstallFinished(batch);

        var choice = AfterRunAction;
        AfterRunAction = AfterRunChoice.Nothing;
        AfterRunNote = string.Empty;

        if (choice == AfterRunChoice.Nothing || batch.Count == 0)
        {
            ReportRebootsFor(batch);
            return;
        }

        var clean = !stopped && batch.All(r => r.InstallState is RowInstallState.Succeeded or RowInstallState.HandedOff or RowInstallState.Stuck);
        if (!clean)
        {
            AfterRunNote = Loc["AfterRunSkipped"];
            ReportRebootsFor(batch);
            return;
        }

        var restartNames = batch.Where(r => r.NeedsReboot).Select(r => r.Name).ToList();
        if (choice == AfterRunChoice.RestartIfNeeded && restartNames.Count == 0)
        {
            ReportRebootsFor(batch);
            return;
        }

        var updated = batch.Count(r => r.InstallState == RowInstallState.Succeeded);
        var action = choice == AfterRunChoice.Shutdown ? PowerAction.Shutdown : PowerAction.Restart;
        var reason = choice == AfterRunChoice.Shutdown
            ? string.Format(Loc["AfterRunReasonUpdates"], updated)
            : string.Join(", ", restartNames);

        _afterRunOwnsReboot = true;
        try
        {
            ReportRebootsFor(batch);
        }
        finally
        {
            _afterRunOwnsReboot = false;
        }

        _ = Background.Run(RunAfterRunActionAsync(action, reason, Application.Current?.MainWindow), _logging, "after run action");
    }

    /// <summary>Waits (capped) until no other activity runs, then opens the countdown; past the cap the PC stays on and a note says so.</summary>
    private async Task RunAfterRunActionAsync(PowerAction action, string reason, System.Windows.Window? owner)
    {
        var waited = TimeSpan.Zero;
        while (WorkIsRunning)
        {
            if (waited >= AfterRunBusyWaitCap)
            {
                AfterRunNote = Loc["AfterRunSkippedBusy"];
                return;
            }

            await Task.Delay(AfterRunBusyPoll);
            waited += AfterRunBusyPoll;
        }

        await PowerActionPrompt.RunAsync(action, reason, owner, StillIdleForPowerAction);
    }

    /// <summary>Asked right before the power request: false (and a note) when an install or cleanup started during the countdown. Read on the UI thread, where the work state lives.</summary>
    private bool StillIdleForPowerAction()
    {
        var idle = true;
        void Check()
        {
            if (!WorkIsRunning)
                return;

            idle = false;
            AfterRunNote = Loc["AfterRunSkippedBusy"];
        }

        if (Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
            dispatcher.Invoke(Check);
        else
            Check();

        return idle;
    }
}
