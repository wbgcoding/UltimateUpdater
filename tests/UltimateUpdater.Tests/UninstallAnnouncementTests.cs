using UltimateUpdater.Services.Uninstall;
using static UltimateUpdater.Tests.UninstallerViewModelTests;

namespace UltimateUpdater.Tests;

/// <summary>A finished uninstall run says how many programs went and how many failed, once, as an important announcement.</summary>
[Collection("UiLanguage")]
public class UninstallAnnouncementTests
{
    [Fact]
    public async Task Uninstall_end_raises_one_important_announcement()
    {
        var (vm, backend) = await LoadedAsync(Listing("Broken"), Listing("Fine"), Listing("Other"));
        backend.Gone = entry => entry.Name != "Broken";
        backend.Handler = (entry, _) => Task.FromResult(
            entry.Name == "Broken" ? new UninstallExecutionResult(1, "the tool said no") : new UninstallExecutionResult(0));
        vm.Confirm = _ => true;
        foreach (var row in vm.AllRows)
            row.IsSelected = true;

        var heard = new List<(string Text, bool Important)>();
        vm.Announcement += (text, important) => heard.Add((text, important));

        await vm.UninstallSelectedCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(10));

        var important = Assert.Single(heard, h => h.Important);
        Assert.Equal(string.Format(LocalizationService.Instance["AnnounceUninstallFinished"], 2, 1), important.Text);
        Assert.Equal(important, heard[^1]);
    }
}
