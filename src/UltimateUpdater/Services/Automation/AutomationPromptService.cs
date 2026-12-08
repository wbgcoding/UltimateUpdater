using UltimateUpdater.ViewModels.Automation;
using UltimateUpdater.Views.Automation;

namespace UltimateUpdater.Services.Automation;

/// <summary>
/// Shows the small ask-first window of an automatic run, one at a time: a second job's prompt waits until the first one
/// is answered. It also waits while the user is busy (a full-screen game, a presentation, do not disturb) and shows the
/// window only after that, so nothing pops up over what the user is doing.
/// </summary>
public sealed class AutomationPromptService
{
    private static readonly TimeSpan BusyPoll = TimeSpan.FromSeconds(30);

    private readonly SemaphoreSlim _oneAtATime = new(1, 1);
    private readonly Func<bool> _isUserBusy;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    public AutomationPromptService(Func<bool>? isUserBusy = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _isUserBusy = isUserBusy ?? QuietMode.IsUserBusy;
        _delay = delay ?? Task.Delay;
    }

    /// <summary>Test seam: replaces the window. It gets the view model and answers by completing the view model's result itself.</summary>
    internal Action<AutomationPromptViewModel>? ShowOverride { get; set; }

    /// <summary>
    /// Waits for its turn and for the user to be free, shows <paramref name="viewModel"/> and returns the answer. A
    /// cancelled wait answers <see cref="PromptChoice.Later"/> and nothing was shown.
    /// </summary>
    public async Task<PromptChoice> AskAsync(AutomationPromptViewModel viewModel, CancellationToken cancellationToken = default)
    {
        try
        {
            await _oneAtATime.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            viewModel.Dispose();
            return PromptChoice.Later;
        }

        try
        {
            while (_isUserBusy())
                await _delay(BusyPoll, cancellationToken).ConfigureAwait(false);

            if (ShowOverride is { } show)
                show(viewModel);
            else
                AutomationPromptWindow.ShowPrompt(viewModel);

            return await viewModel.Result.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            viewModel.Dispose();
            return PromptChoice.Later;
        }
        finally
        {
            _oneAtATime.Release();
        }
    }
}
