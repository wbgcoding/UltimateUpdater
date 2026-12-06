using System.Windows.Controls;
using UltimateUpdater.Services.Sources;

namespace UltimateUpdater.Tests;

/// <summary>The registry backup folder box commits on LostFocus, which Escape or a click on another window
/// never raises: closing the window has to commit what was typed, as the section control hands it over.</summary>
[Collection("wpf")]
[Trait("Layer", "UI")]
public class SettingsBackupFolderCommitTests
{
    [Fact]
    public void Closing_the_window_commits_a_typed_backup_folder_that_never_lost_focus()
    {
        WpfHarness.OnUiThread(() =>
        {
            var logging = new LoggingService();
            var settings = new SettingsService(
                logging, Path.Combine(TestTempRun.Create("wu-backup-folder-"), "settings.json"));
            LocalizationService.Instance.Apply("en");
            var sourceIds = SourceRegistry.CreateAll(logging).Select(s => s.Id).ToList();
            var viewModel = new SettingsViewModel(
                settings, logging, new ThemeService(), new AutostartService(logging), sourceIds);
            var window = new SettingsWindow(viewModel);
            _ = WpfHarness.RenderWindow(window, "settings-backup-folder-commit", (int)window.Width, (int)window.Height);

            var typed = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Documents", "Registry backups test");
            Assert.Equal(AppPaths.DataFolderRejection.None, AppPaths.ValidateRegistryBackupFolder(typed));

            var box = (TextBox)window.FindName("CleanupBackupFolderBox")!;
            box.Text = typed;
            Assert.NotEqual(typed, viewModel.RegistryBackupFolder);

            window.Close();

            Assert.Equal(typed, viewModel.RegistryBackupFolder);
        });
    }
}
