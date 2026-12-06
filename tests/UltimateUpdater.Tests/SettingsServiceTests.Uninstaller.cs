using UltimateUpdater.Models.Settings;

namespace UltimateUpdater.Tests;

public partial class SettingsServiceTests
{
    [Fact]
    public void A_factory_reset_clears_the_uninstaller_window_size()
    {
        var service = new SettingsService(_logging, SettingsPath);
        service.Current.Ui.UninstallerWindowPlacement = new WindowPlacement { Width = 1040, Height = 640 };
        service.Save();

        var reloaded = new SettingsService(_logging, SettingsPath);
        Assert.Equal(1040d, reloaded.Current.Ui.UninstallerWindowPlacement?.Width);
        Assert.Equal(640d, reloaded.Current.Ui.UninstallerWindowPlacement?.Height);

        reloaded.Reset();
        reloaded.Save();

        Assert.Null(reloaded.Current.Ui.UninstallerWindowPlacement);
        Assert.Null(new SettingsService(_logging, SettingsPath).Current.Ui.UninstallerWindowPlacement);
    }
}
