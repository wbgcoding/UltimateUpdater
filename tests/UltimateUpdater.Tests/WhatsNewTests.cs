using UltimateUpdater.Models.Settings;
namespace UltimateUpdater.Tests;

public class WhatsNewTests
{
    [Fact]
    public void First_install_stores_silently()
    {
        var ui = new UiSettings();

        var from = WhatsNewGate.Evaluate(ui, "1.2.0");

        Assert.Null(from);
        Assert.Equal("1.2.0", ui.LastSeenVersion);
    }

    [Fact]
    public void Newer_version_queues_the_window()
    {
        var ui = new UiSettings { LastSeenVersion = "1.1.2" };

        var from = WhatsNewGate.Evaluate(ui, "1.2.0");

        Assert.Equal(new Version(1, 1, 2), from);
        Assert.Equal("1.2.0", ui.LastSeenVersion);
    }

    [Theory]
    [InlineData("1.2.0", "1.2.0")]
    [InlineData("1.2.0", "1.1.9")]
    [InlineData("1.2.0", "1.2.0-beta.1")]
    [InlineData("1.2.0", "not a version")]
    public void Same_or_older_version_shows_nothing(string seen, string running)
    {
        var ui = new UiSettings { LastSeenVersion = seen };

        Assert.Null(WhatsNewGate.Evaluate(ui, running));
        Assert.Equal(seen, ui.LastSeenVersion);
    }

    [Fact]
    public void A_prerelease_suffix_counts_as_its_number()
    {
        var ui = new UiSettings { LastSeenVersion = "1.1.0" };

        Assert.Equal(new Version(1, 1, 0), WhatsNewGate.Evaluate(ui, "1.2.0-beta.1+abc"));
        Assert.Equal("1.2.0", ui.LastSeenVersion);
    }

    [Fact]
    public void An_unreadable_seen_version_is_stored_silently()
    {
        var ui = new UiSettings { LastSeenVersion = "garbage" };

        Assert.Null(WhatsNewGate.Evaluate(ui, "1.2.0"));
        Assert.Equal("1.2.0", ui.LastSeenVersion);
    }

    [Fact]
    public void Factory_reset_keeps_the_last_seen_version()
    {
        var directory = Directory.CreateTempSubdirectory("whats-new-").FullName;
        try
        {
            var path = Path.Combine(directory, "settings.json");
            var settings = new SettingsService(new LoggingService(), path);
            settings.Current.Ui.LastSeenVersion = "1.2.0";

            settings.Reset();

            Assert.Equal("1.2.0", settings.Current.Ui.LastSeenVersion);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void The_changelog_of_the_new_version_comes_from_the_catalog()
    {
        var viewModel = new WhatsNewViewModel(new Version(1, 1, 2), new Version(1, 2, 0), new LoggingService());

        var changelog = viewModel.CreateChangelog();

        Assert.Equal("1.2.0", changelog.VersionText);
        Assert.True(changelog.HasText);
        Assert.EndsWith("/releases/tag/v1.2.0", changelog.Url);
    }
}
