using CommunityToolkit.Mvvm.Input;

namespace UltimateUpdater.ViewModels.Cleanup;

// "Copy report" beside "Open report" in the finished state: the newest history entry (the run that just ended) as text.
public partial class CleanupViewModel
{
    /// <summary>True for a moment after the newest run's report was copied; the button shows a check mark then.</summary>
    public bool ReportJustCopied => History.Count > 0 && History[0].IsCopied;

    public string CopyReportTooltip => Loc[ReportJustCopied ? "CleanupCopied" : "CleanupCopyReport"];

    [RelayCommand]
    private async Task CopyReport()
    {
        if (History.Count == 0)
            return;

        var copying = History[0].CopyReportCommand.ExecuteAsync(null);
        RaiseCopyReport();
        await copying;
        RaiseCopyReport();
    }

    private void RaiseCopyReport()
    {
        OnPropertyChanged(nameof(ReportJustCopied));
        OnPropertyChanged(nameof(CopyReportTooltip));
    }
}
