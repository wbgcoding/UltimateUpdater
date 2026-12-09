using UltimateUpdater.Models.Settings;

namespace UltimateUpdater.Tests;

public partial class MainViewModelTests
{
    private static readonly DateTimeOffset IgnoreInfoNow = new(2026, 5, 3, 10, 0, 0, TimeSpan.Zero);

    private static (MainViewModel ViewModel, AppSettings Settings, UpdateRowViewModel Row) IgnoreInfoSetup()
    {
        AppSettings? captured = null;
        var viewModel = Create(configureSettings: settings => captured = settings, timeProvider: new FixedClock(IgnoreInfoNow));
        var row = new UpdateRowViewModel(Item("eslint", "ESLint", "npm"));
        viewModel.Updates.Add(row);
        return (viewModel, captured!, row);
    }

    [Fact]
    public void Ignoring_stores_name_and_date()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, settings, row) = IgnoreInfoSetup();

            viewModel.IgnoreCommand.Execute(row);

            var info = Assert.Single(settings.ExcludeInfo);
            Assert.Equal("npm:eslint@2.0", info.Key);
            Assert.Equal(new ExcludeInfo("ESLint", "npm", IgnoreInfoNow), info.Value);

            // "All versions" replaces the version key and its note with the package's own.
            ((IRowActions)viewModel).IgnoreAllVersions(row);
            var packageInfo = Assert.Single(settings.ExcludeInfo);
            Assert.Equal("npm:eslint", packageInfo.Key);
            Assert.Equal(["npm:eslint"], settings.Excludes);
        });
    }

    [Fact]
    public void Unignore_removes_info()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, settings, row) = IgnoreInfoSetup();

            viewModel.IgnoreCommand.Execute(row);
            Assert.NotEmpty(settings.ExcludeInfo);

            viewModel.IgnoreCommand.Execute(row);
            Assert.Empty(settings.Excludes);
            Assert.Empty(settings.ExcludeInfo);
        });
    }

    [Fact]
    public void Undo_of_ignore_all_versions_brings_back_the_version_note_with_its_first_date()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, settings, row) = IgnoreInfoSetup();
            viewModel.IgnoreCommand.Execute(row);

            // The package wide ignore replaces the version one together with its note; taking it back restores both.
            ((IRowActions)viewModel).IgnoreAllVersions(row);
            Assert.False(settings.ExcludeInfo.ContainsKey("npm:eslint@2.0"));

            viewModel.UndoCommand.Execute(null);

            Assert.Equal(["npm:eslint@2.0"], settings.Excludes);
            Assert.Equal(IgnoreInfoNow, Assert.Single(settings.ExcludeInfo).Value.Since);
        });
    }
}
