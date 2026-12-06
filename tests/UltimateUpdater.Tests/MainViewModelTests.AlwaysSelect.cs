using UltimateUpdater.Models;
using UltimateUpdater.Models.Settings;

namespace UltimateUpdater.Tests;

public partial class MainViewModelTests
{
    private static UpdateItem PlainItem(string id, string installed, string available, DateTimeOffset? published = null) => new()
    {
        Id = id,
        SourceId = "npm",
        Category = UpdateCategory.Software,
        Name = id,
        InstalledVersion = installed,
        AvailableVersion = available,
        PublishDate = published,
    };

    /// <summary>A package on the always-tick list is ticked after the search even when it is not critical and even for a new main version; others stay as they were.</summary>
    [Fact]
    public void Always_select_ticks_after_scan()
    {
        WpfHarness.OnUiThread(() =>
        {
            var source = new OneShotSource("npm",
                PlainItem("wanted", "3.9", "4.0"),
                PlainItem("other", "1.0", "1.1"));
            var viewModel = Create(sources: [source], configureSettings: settings => settings.AlwaysSelect.Add("npm:wanted"));

            Pump(viewModel.ScanCommand.ExecuteAsync(null));

            var wanted = viewModel.Updates.Single(u => u.Name == "wanted");
            Assert.True(wanted.IsSelected);
            Assert.True(wanted.IsAlwaysSelected);
            var other = viewModel.Updates.Single(u => u.Name == "other");
            Assert.False(other.IsSelected);
            Assert.False(other.IsAlwaysSelected);
        });
    }

    /// <summary>An ignored package stays unticked, and a held-back one too, whatever the always-tick list says.</summary>
    [Fact]
    public void Ignored_beats_always_select()
    {
        WpfHarness.OnUiThread(() =>
        {
            var source = new OneShotSource("npm",
                PlainItem("ignored", "1.0", "1.1"),
                PlainItem("fresh", "1.0", "1.1", published: HoldBackNow.AddHours(-3)));
            var viewModel = Create(
                sources: [source],
                configureSettings: settings =>
                {
                    settings.AlwaysSelect.AddRange(["npm:ignored", "npm:fresh"]);
                    settings.Excludes.Add("npm:ignored");
                    settings.Install.HoldBackDays = 3;
                },
                timeProvider: new FixedClock(HoldBackNow));

            Pump(viewModel.ScanCommand.ExecuteAsync(null));

            var ignored = viewModel.Updates.Single(u => u.Name == "ignored");
            Assert.True(ignored.IsIgnored);
            Assert.False(ignored.IsSelected);
            var fresh = viewModel.Updates.Single(u => u.Name == "fresh");
            Assert.True(fresh.IsHeldBack);
            Assert.False(fresh.IsSelected);
        });
    }

    /// <summary>The row menu's toggle adds the package to the list and takes it off again, and ticks the row when it goes on.</summary>
    [Fact]
    public void Toggle_persists()
    {
        WpfHarness.OnUiThread(() =>
        {
            AppSettings? settings = null;
            var viewModel = Create(
                sources: [new OneShotSource("npm", PlainItem("tool", "1.0", "1.1"))],
                configureSettings: s => settings = s);
            Pump(viewModel.ScanCommand.ExecuteAsync(null));
            var row = viewModel.Updates.Single();
            Assert.False(row.IsSelected);

            row.ToggleAlwaysSelectCommand.Execute(null);

            Assert.Equal(["npm:tool"], settings!.AlwaysSelect);
            Assert.True(row.IsAlwaysSelected);
            Assert.True(row.IsSelected);

            row.ToggleAlwaysSelectCommand.Execute(null);

            Assert.Empty(settings.AlwaysSelect);
            Assert.False(row.IsAlwaysSelected);
        });
    }
}
