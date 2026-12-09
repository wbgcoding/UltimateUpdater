using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Models;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.ViewModels.Cleanup;

// The hibernation info row's switch: confirm (off only), one elevated job with a bool, then read the state again.
public partial class CleanupViewModel
{
    /// <summary>Where the row's state comes from; a test replaces it.</summary>
    internal Func<HibernationState> ReadHibernation { get; set; } = HibernationInfo.Read;

    /// <summary>Test seam: replaces the elevated job. Gets the wanted state (true = on) and answers whether it worked.</summary>
    internal Func<bool, CancellationToken, Task<bool>>? SwitchHibernationOverride { get; set; }

    /// <summary>Test seam: replaces the confirmation question (headline, body); true = go ahead.</summary>
    internal Func<string, string, bool>? ConfirmHibernationOffOverride { get; set; }

    private bool CanToggleHibernation(CleanupItemViewModel? item) =>
        item is { IsHibernationInfo: true, HasHibernationState: true, IsHibernationBusy: false }
        && Phase is CleanupPhase.Choosing or CleanupPhase.Finished && !_runClaimed;

    // The tests drive the command through this; the window button is enabled by the row's own busy flag.

    /// <summary>
    /// Turns hibernation off after a question that names Fast Startup, or on without one. The elevated job carries only the wanted
    /// position (a bool); the app never sends a program path or an argument. The row is read again afterwards, whatever came back.
    /// </summary>
    [RelayCommand]
    private async Task ToggleHibernationAsync(CleanupItemViewModel? item)
    {
        if (!CanToggleHibernation(item) || item is null)
            return;

        var enable = !item.HibernationEnabled;
        if (!enable)
        {
            var headline = string.Format(Loc["CleanupHibernationOffConfirm"], ByteSize.Format(item.HibernationBytes));
            var confirmed = ConfirmHibernationOffOverride?.Invoke(headline, string.Empty)
                ?? Dialogs.Confirm(headline, string.Empty, Loc["CleanupHibernationOff"], destructive: true);
            if (!confirmed)
                return;
        }

        item.IsHibernationBusy = true;
        item.HibernationFailed = false;
        try
        {
            var ok = await SwitchHibernationAsync(enable, CancellationToken.None);
            item.HibernationFailed = !ok;
            _logging.Info($"Cleanup: hibernation switch to {(enable ? "on" : "off")} {(ok ? "done" : "failed")}.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            item.HibernationFailed = true;
            _logging.Warn($"Cleanup: hibernation switch failed: {ex.Message}");
        }
        finally
        {
            var state = await Task.Run(ReadHibernation);
            item.SetHibernation(state);
            item.IsHibernationBusy = false;
        }
    }

    private async Task<bool> SwitchHibernationAsync(bool enable, CancellationToken cancellationToken)
    {
        if (SwitchHibernationOverride is { } fake)
            return await fake(enable, cancellationToken);

        if (_elevated is null)
            return false;

        InstallProgressMessage? result = null;
        var ran = await _elevated.RunAsync(
            HibernationWorker.JobKind, enable, line =>
            {
                InstallProgressMessage? message = null;
                try
                {
                    message = System.Text.Json.JsonSerializer.Deserialize<InstallProgressMessage>(line, WorkerJson);
                }
                catch (System.Text.Json.JsonException)
                {
                    // a malformed worker line is ignored, never fatal
                }

                switch (message?.Type)
                {
                    case "done":
                        return false;
                    case "log":
                        _logging.Info($"cleanup worker: {message.Status}");
                        break;
                    case "result":
                        result = message;
                        break;
                }

                return true;
            },
            cancellationToken, exclusive: false);

        return ran && result is { Success: true };
    }
}
