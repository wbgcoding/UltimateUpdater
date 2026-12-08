using UltimateUpdater.Models;
using UltimateUpdater.Services.App;
using UltimateUpdater.ViewModels.Main;

namespace UltimateUpdater.Tests;

/// <summary>The row menu's "Try again": one entry that runs directly when a single variant applies, a submenu when several do.</summary>
[Collection("UiLanguage")]
public class RowTryAgainTests
{
    private sealed class RecordingActions : IRowActions
    {
        public List<string> Calls { get; } = [];

        public bool CanStart(UpdateItem item) => false;
        public bool CanUninstall(UpdateItem item) => false;
        public void Start(UpdateRowViewModel row) { }
        public void Uninstall(UpdateRowViewModel row) { }
        public void InstallSingle(UpdateRowViewModel row) => Calls.Add("install");
        public void RetryInteractive(UpdateRowViewModel row) => Calls.Add("interactive");
        public void Reinstall(UpdateRowViewModel row) => Calls.Add("reinstall");
    }

    private static UpdateRowViewModel FailedWingetRow(RecordingActions actions, string detail)
    {
        var row = new UpdateRowViewModel(
            new UpdateItem
            {
                Id = "Vendor.App",
                SourceId = "winget",
                Category = UpdateCategory.Software,
                Name = "App",
                InstalledVersion = "1.0",
                AvailableVersion = "1.1",
            },
            actions: actions);
        row.BeginInstall();
        row.ApplyInstallStatus(new InstallItemStatus("winget", row.Item.Id, 0, "failed", false, "failed") { Detail = detail });
        return row;
    }

    [Fact]
    public void Single_variant_runs_directly()
    {
        App.ForceAttendedForTest = true;
        try
        {
            var actions = new RecordingActions();
            var row = FailedWingetRow(actions, "the installer stopped without saying why");

            Assert.True(row.ShowRetryButton);
            Assert.False(row.ShowRetryInteractiveButton);
            Assert.False(row.ShowReinstallButton);
            Assert.True(row.ShowTryAgainEntry);
            Assert.False(row.ShowTryAgainMenu);
            Assert.Equal(LocalizationService.Instance["TryAgain"], row.TryAgainHeader);

            row.TryAgainCommand.Execute(null);

            Assert.Equal(["install"], actions.Calls);
        }
        finally
        {
            App.ForceAttendedForTest = false;
        }
    }

    [Fact]
    public void Several_variants_show_a_submenu()
    {
        App.ForceAttendedForTest = true;
        try
        {
            var actions = new RecordingActions();
            var row = FailedWingetRow(actions, "Installer failed with exit code: 8006");

            Assert.True(row.ShowRetryButton);
            Assert.True(row.ShowRetryInteractiveButton);
            Assert.False(row.ShowTryAgainEntry);
            Assert.True(row.ShowTryAgainMenu);

            row.RetryCommand.Execute(null);
            row.RetryInteractiveCommand.Execute(null);

            Assert.Equal(["install", "interactive"], actions.Calls);
        }
        finally
        {
            App.ForceAttendedForTest = false;
        }
    }

    [Fact]
    public void A_row_that_did_not_fail_offers_no_try_again()
    {
        var row = new UpdateRowViewModel(new UpdateItem
        {
            Id = "Vendor.App",
            SourceId = "winget",
            Category = UpdateCategory.Software,
            Name = "App",
            InstalledVersion = "1.0",
            AvailableVersion = "1.1",
        });

        Assert.False(row.ShowTryAgainEntry);
        Assert.False(row.ShowTryAgainMenu);
    }
}
