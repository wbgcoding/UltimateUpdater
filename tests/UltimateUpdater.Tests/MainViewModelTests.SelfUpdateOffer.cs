using System.IO;
using System.Net.Http;
using UltimateUpdater.Services.SelfUpdate;
using UltimateUpdater.Services.Sources;

namespace UltimateUpdater.Tests;

// The one-time "check for new versions now and then?" question (first-run flow, after the tour).
public partial class MainViewModelTests
{
    private static string NewOfferSettingsPath() =>
        Path.Combine(Directory.CreateDirectory(
            Path.Combine(AppPaths.DataDirectory, "wu-offer-test-" + Guid.NewGuid().ToString("N"))).FullName, "settings.json");

    /// <summary>A view model over the settings file at <paramref name="path"/>; a second call with the same path is
    /// the next start of the app.</summary>
    private static (MainViewModel ViewModel, SettingsService Settings) CreateOnSettings(
        string path, Func<string, CancellationToken, Task<string?>>? get = null)
    {
        var logging = new LoggingService();
        var settings = new SettingsService(logging, path);
        settings.Current.Ui.Language = "en";
        var sources = MockUpdateSource.CreateAll();
        var history = new HistoryService(logging);
        var channel = new SelfUpdateOutcomeTests.ScriptedChannel
        {
            Get = get ?? ((_, _) => Task.FromResult<string?>(null)),
        };
        var viewModel = new MainViewModel(
            settings, logging, new ThemeService(), new ScanOrchestrator(sources, logging),
            new IconCacheService(logging), new InstallQueue(sources, settings, history, logging), history,
            new AutostartService(logging), new NotificationService(settings, logging),
            new SelfUpdateService(new HttpClient(), logging, channel), sources);
        return (viewModel, settings);
    }

    [Fact]
    public void Offer_waits_for_the_tour()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, _) = CreateOnSettings(NewOfferSettingsPath());

            Assert.False(viewModel.ShowSelfUpdateOffer);
            viewModel.ShowFirstRunTutorial();

            Assert.True(viewModel.ShowTutorial);
            Assert.False(viewModel.ShowSelfUpdateOffer);
        });
    }

    [Fact]
    public void Offer_not_in_the_same_session_as_the_tour()
    {
        WpfHarness.OnUiThread(() =>
        {
            var path = NewOfferSettingsPath();
            var (first, settings) = CreateOnSettings(path);
            first.ShowFirstRunTutorial();
            first.DismissTutorialCommand.Execute(null);
            settings.Flush();

            Assert.False(first.ShowTutorial);
            Assert.False(first.ShowSelfUpdateOffer);
            first.ShowFirstRunTutorial();
            Assert.False(first.ShowSelfUpdateOffer);

            // The next start: the tour is done and nothing is shown before the first search.
            var (second, _) = CreateOnSettings(path);
            Assert.False(second.ShowSelfUpdateOffer);
            second.ShowFirstRunTutorial();
            Assert.True(second.ShowSelfUpdateOffer);
        });
    }

    [Fact]
    public void Yes_turns_the_check_on()
    {
        WpfHarness.OnUiThread(() =>
        {
            var path = NewOfferSettingsPath();
            var requests = 0;
            var (viewModel, settings) = CreateOnSettings(path, (_, _) =>
            {
                Interlocked.Increment(ref requests);
                return Task.FromResult<string?>(null);
            });
            settings.Current.Ui.TutorialDone = true;
            viewModel.ShowFirstRunTutorial();
            Assert.True(viewModel.ShowSelfUpdateOffer);
            Assert.False(settings.Current.SelfUpdate.Enabled);

            viewModel.AcceptSelfUpdateOfferCommand.Execute(null);
            settings.Flush();

            Assert.False(viewModel.ShowSelfUpdateOffer);
            var saved = new SettingsService(new LoggingService(), path).Current.SelfUpdate;
            Assert.True(saved.Enabled);
            Assert.True(saved.CheckOnStart);
            Assert.True(saved.OfferAnswered);
            Pump(WaitUntilAsync(() => Volatile.Read(ref requests) > 0, TimeSpan.FromSeconds(10)));
        });
    }

    [Fact]
    public void No_is_never_asked_again()
    {
        WpfHarness.OnUiThread(() =>
        {
            var path = NewOfferSettingsPath();
            var (viewModel, settings) = CreateOnSettings(path);
            settings.Current.Ui.TutorialDone = true;
            viewModel.ShowFirstRunTutorial();
            Assert.True(viewModel.ShowSelfUpdateOffer);

            viewModel.DeclineSelfUpdateOfferCommand.Execute(null);
            settings.Flush();

            Assert.False(viewModel.ShowSelfUpdateOffer);
            var (next, nextSettings) = CreateOnSettings(path);
            next.ShowFirstRunTutorial();
            Assert.False(next.ShowSelfUpdateOffer);
            Assert.False(nextSettings.Current.SelfUpdate.Enabled);
        });
    }

    [Fact]
    public void Enabled_users_never_see_the_offer()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, settings) = CreateOnSettings(NewOfferSettingsPath());
            settings.Current.Ui.TutorialDone = true;
            settings.Current.SelfUpdate.Enabled = true;

            viewModel.ShowFirstRunTutorial();

            Assert.False(viewModel.ShowSelfUpdateOffer);
        });
    }
}
