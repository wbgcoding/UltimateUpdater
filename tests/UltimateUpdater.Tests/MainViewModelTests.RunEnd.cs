using System.Collections.Concurrent;
using UltimateUpdater.Services.Automation;
using UltimateUpdater.Services.Sources;

namespace UltimateUpdater.Tests;

public partial class MainViewModelTests
{
    /// <summary>
    /// The end-of-run notice through the real path: a row is installed by the real queue, the loop ends and
    /// <c>FinishRun</c> decides. Unlike the helper-level tests it proves the call is reached for a run started
    /// from the table, that the row counts are final by then, that the window probe is read at that moment and
    /// that the decision leaves a line in the log either way.
    /// </summary>
    private static (MainViewModel ViewModel, List<(string Title, string Message)> Raised, ConcurrentQueue<string> Log, UpdateRowViewModel Row) CreateRunEndCase(bool windowVisible)
    {
        var raised = new List<(string, string)>();
        var log = new ConcurrentQueue<string>();
        var viewModel = Create(
            sources: [new InstantSource()],
            notificationsFactory: (settings, logging) =>
            {
                var notifications = new NotificationService(settings, logging) { RaiseWithoutApplicationForTest = true };
                notifications.NotificationRequested += (title, message) => raised.Add((title, message));
                return notifications;
            },
            logSink: log.Enqueue);
        viewModel.MainWindowVisibleOverride = () => windowVisible;

        var row = new UpdateRowViewModel(Item("runend", "Run end", "instant-test-source"));
        viewModel.Updates.AddRange([row]);
        return (viewModel, raised, log, row);
    }

    private static void RunRowToTheEnd(MainViewModel viewModel, UpdateRowViewModel row)
    {
        ((IRowActions)viewModel).InstallSingle(row);
        RunPumped(WaitUntilAsync(() => row.InstallState == RowInstallState.Succeeded && !viewModel.IsInstalling, TimeSpan.FromSeconds(20)));
    }

    [Fact]
    public void A_run_that_ends_with_the_window_hidden_raises_the_notice()
    {
        WpfHarness.OnUiThread(() =>
        {
            QuietMode.OverrideForTest = () => false;
            try
            {
                var (viewModel, raised, log, row) = CreateRunEndCase(windowVisible: false);

                RunRowToTheEnd(viewModel, row);

                var notice = Assert.Single(raised);
                Assert.Equal(string.Format(LocalizationService.Instance["NotifyRunFinishedBodyOk"], 1), notice.Message);
                Assert.Contains(log, line => line.Contains("Run-end notice raised: 1 updated, 0 failed", StringComparison.Ordinal));
            }
            finally
            {
                QuietMode.OverrideForTest = null;
            }
        });
    }

    [Fact]
    public void A_run_that_ends_with_the_window_up_raises_no_notice_and_says_why()
    {
        WpfHarness.OnUiThread(() =>
        {
            QuietMode.OverrideForTest = () => false;
            try
            {
                var (viewModel, raised, log, row) = CreateRunEndCase(windowVisible: true);

                RunRowToTheEnd(viewModel, row);

                Assert.Empty(raised);
                Assert.Contains(log, line => line.Contains("Run-end notice skipped: the main window is visible", StringComparison.Ordinal));
            }
            finally
            {
                QuietMode.OverrideForTest = null;
            }
        });
    }

    [Fact]
    public void A_run_that_ends_while_the_user_is_busy_holds_the_notice_back_and_says_so()
    {
        WpfHarness.OnUiThread(() =>
        {
            QuietMode.OverrideForTest = () => true;
            try
            {
                var (viewModel, raised, log, row) = CreateRunEndCase(windowVisible: false);

                RunRowToTheEnd(viewModel, row);

                Assert.Empty(raised);
                Assert.Contains(log, line => line.Contains("Run-end notice raised", StringComparison.Ordinal));
                Assert.Contains(log, line => line.Contains("Holding a notification back", StringComparison.Ordinal));
            }
            finally
            {
                QuietMode.OverrideForTest = null;
            }
        });
    }
}
