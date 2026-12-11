using System.ComponentModel;
using Xunit;

namespace UltimateUpdater.Tests;

/// <summary>Settings is non-modal and switches the language live: the main window's banners and hints that build
/// their text in code must follow, not keep the language they were shown in.</summary>
[Collection("wpf")]
[Trait("Layer", "UI")]
public class MainViewModelLanguageSwitchTests
{
    [Fact]
    public void The_reboot_banner_and_cleanup_hint_follow_a_language_switch()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, _, _) = WindowLayoutTests.CreateMainViewModel("de");
            LocalizationService.Instance.Apply("de");
            viewModel.ShowRebootNotice(2);
            viewModel.SystemDriveReader = () => new MainViewModel.SystemDriveSpace("C:", 3L * 1024 * 1024 * 1024, 500L * 1024 * 1024 * 1024);
            viewModel.RefreshCleanupHint();
            var germanReboot = viewModel.RebootInfoText;
            var germanHint = viewModel.CleanupHintTooltipText;
            Assert.NotEmpty(germanHint);

            var raised = new List<string?>();
            ((INotifyPropertyChanged)viewModel).PropertyChanged += (_, e) => raised.Add(e.PropertyName);

            LocalizationService.Instance.Apply("en");
            viewModel.RefreshLocalizedText();

            Assert.Contains(nameof(viewModel.RebootInfoText), raised);
            Assert.Contains(nameof(viewModel.CleanupHintTooltipText), raised);
            Assert.Equal(string.Format(LocalizationService.Instance["RebootRequiredInfo"], 2), viewModel.RebootInfoText);
            Assert.NotEqual(germanReboot, viewModel.RebootInfoText);
            Assert.NotEqual(germanHint, viewModel.CleanupHintTooltipText);

            LocalizationService.Instance.Apply("de");
        });
    }

    [Fact]
    public void The_scan_strip_and_install_band_texts_follow_a_language_switch()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, _, _) = WindowLayoutTests.CreateMainViewModel("de");
            try
            {
                LocalizationService.Instance.Apply("de");
                viewModel.WasOffline = true;
                var germanBanner = viewModel.OfflineBannerText;

                var raised = new List<string?>();
                ((INotifyPropertyChanged)viewModel).PropertyChanged += (_, e) => raised.Add(e.PropertyName);

                LocalizationService.Instance.Apply("en");
                viewModel.RefreshLocalizedText();

                Assert.Contains(nameof(viewModel.CachedResultAgeText), raised);
                Assert.Contains(nameof(viewModel.OfflineBannerText), raised);
                Assert.Contains(nameof(viewModel.InstallRunningCountText), raised);
                Assert.Equal(LocalizationService.Instance["ScanOfflineBanner"], viewModel.OfflineBannerText);
                Assert.NotEqual(germanBanner, viewModel.OfflineBannerText);
            }
            finally
            {
                LocalizationService.Instance.Apply("de");
            }
        });
    }
}
