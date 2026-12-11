using System.IO;
using System.Windows;
using System.Windows.Controls;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>The restore row of a past registry run: the button (in the chosen language) while the backup exists, the
    /// "backup is gone" line instead once it was deleted, and neither for a run that kept no backup.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void CleanupHistoryWindow_shows_the_restore_button_only_while_the_backup_exists(string language)
    {
        string? buttonText = null;
        double buttonWidth = 0;
        var goneVisible = false;
        var visibleRestoreRows = -1;
        string? missingText = null;

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply(language);
            var logging = new LoggingService();
            var settings = new SettingsService(logging, Path.Combine(TestTempRun.Create("wu-test-settings-"), "settings.json"));
            var history = new CleanupHistoryService(logging, Path.Combine(Path.GetTempPath(), $"wu-test-cleanup-history-{Guid.NewGuid():N}.json"));
            var viewModel = new CleanupViewModel(new CleanupService(logging), logging, settings, history: history);
            WpfHarness.WaitForCleanupCatalog(viewModel);

            const string Name = "ultimate updater registry backup 01.02.2026.reg";
            var entry = new CleanupHistoryEntry
            {
                Timestamp = new DateTimeOffset(2026, 8, 7, 21, 40, 0, TimeSpan.Zero),
                FreedBytes = 4_000,
                Areas =
                [
                    new CleanupHistoryArea { Id = "registry-orphaned-uninstall", TitleKey = "CleanupGroupRegistry", FreedBytes = 4_000, BackupReference = Name },
                    new CleanupHistoryArea { Id = "temp-files", TitleKey = "CleanupUserTemp", FreedBytes = 100 },
                ],
            };
            viewModel.History.Add(new CleanupHistoryRowViewModel(entry, null, _ => Task.FromResult(string.Empty), _ => true) { IsExpanded = true });

            var window = new CleanupHistoryWindow(viewModel);
            var root = (FrameworkElement)window.Content;
            WpfHarness.RenderWindow(window, $"cleanup-history-restore-{language}", (int)window.Width, 560);

            var rows = FindAllDescendants<Grid>(root).Where(g => g.Name == "HistoryRestoreRow").ToList();
            visibleRestoreRows = rows.Count(r => r.Visibility == Visibility.Visible);

            var button = FindAllDescendants<Wpf.Ui.Controls.Button>(root)
                .FirstOrDefault(b => b.Content as string == LocalizationService.Instance["CleanupRestoreFromHistory"] && b.Visibility == Visibility.Visible);
            buttonText = button?.Content as string;
            buttonWidth = button?.ActualWidth ?? 0;

            // The same area once its backup is deleted: no button, the explanation instead.
            var goneArea = new CleanupHistoryAreaViewModel(entry.Areas[0], _ => Task.FromResult(string.Empty), _ => false);
            goneVisible = goneArea.ShowsRestore;
            missingText = goneArea.BackupMissing ? goneArea.BackupMissingText : null;
        });

        Assert.Equal(language == "de" ? "Wiederherstellen" : "Restore", buttonText);
        Assert.True(buttonWidth > 40);
        Assert.Equal(1, visibleRestoreRows);
        Assert.False(goneVisible);
        Assert.False(string.IsNullOrWhiteSpace(missingText));
    }
}
