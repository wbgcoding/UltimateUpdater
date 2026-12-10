using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Services.App;

namespace UltimateUpdater.ViewModels.Cleanup;

// "Copy report": the run as plain text on the clipboard, with a short "Copied" in place of the tooltip.
public sealed partial class CleanupHistoryRowViewModel
{
    /// <summary>Where copied text goes; a test swaps in its own (the real clipboard is shared with the user's session).</summary>
    internal static Action<string> ClipboardWriter { get; set; } = System.Windows.Clipboard.SetText;

    /// <summary>How long "Copied" stays; a test shortens it.</summary>
    internal static TimeSpan CopiedFeedbackDuration { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>True for a moment after the report was copied.</summary>
    [ObservableProperty]
    private bool isCopied;

    partial void OnIsCopiedChanged(bool value) => OnPropertyChanged(nameof(CopyTooltip));

    public string CopyTooltip => LocalizationService.Instance[IsCopied ? "CleanupCopied" : "CleanupCopyReportTooltip"];

    /// <summary>The text of this run as the copy button puts it on the clipboard.</summary>
    public string ReportText => CleanupReportText.Build(_entry, LocalizationService.Instance);

    [RelayCommand]
    private async Task CopyReport()
    {
        try
        {
            ClipboardWriter(ReportText);
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // Another program can hold the clipboard for a moment; say so instead of failing silently.
            Dialogs.Warn(LocalizationService.Instance["CopyRowFailed"]);
            return;
        }

        IsCopied = true;
        await Task.Delay(CopiedFeedbackDuration);
        IsCopied = false;
    }
}
