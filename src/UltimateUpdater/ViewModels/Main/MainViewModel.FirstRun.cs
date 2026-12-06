using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Services.Help;
using UltimateUpdater.Views.Popups;

namespace UltimateUpdater.ViewModels.Main;

public partial class MainViewModel
{
    private bool _tutorialReady;

    public bool ShowTutorial => _tutorialReady && !_settings.Current.Ui.TutorialDone;

    // One new thing at a time: the self-update offer never shares a session with the tour. A session that opened
    // the tour keeps the offer hidden to its end; the next start (tour done, field false) shows it.
    private bool _tourShownThisSession;

    internal void ShowFirstRunTutorial()
    {
        _tutorialReady = true;
        if (!_settings.Current.Ui.TutorialDone)
            _tourShownThisSession = true;

        OnPropertyChanged(nameof(ShowTutorial));
        MaybeShowSelfUpdateOffer();
    }

    /// <summary>The quiet one-time question whether the app may look for its own new versions now and then. Only after the first search, only once the tour is done, never in the tour's own session, and never for someone who answered or already has the check on.</summary>
    public bool ShowSelfUpdateOffer =>
        _tutorialReady
        && _settings.Current.Ui.TutorialDone
        && !_tourShownThisSession
        && !_settings.Current.SelfUpdate.OfferAnswered
        && !_settings.Current.SelfUpdate.Enabled;

    private void MaybeShowSelfUpdateOffer() => OnPropertyChanged(nameof(ShowSelfUpdateOffer));

    /// <summary>"Yes": the only place the offer turns the check on, and only by this click. Looks for a new version once right away.</summary>
    [RelayCommand]
    private void AcceptSelfUpdateOffer()
    {
        var selfUpdate = _settings.Current.SelfUpdate;
        selfUpdate.Enabled = true;
        selfUpdate.CheckOnStart = true;
        selfUpdate.OfferAnswered = true;
        Persist();
        MaybeShowSelfUpdateOffer();
        _ = CheckForUpdatesInteractiveAsync();
    }

    [RelayCommand]
    private void DeclineSelfUpdateOffer()
    {
        _settings.Current.SelfUpdate.OfferAnswered = true;
        Persist();
        MaybeShowSelfUpdateOffer();
    }

    [RelayCommand]
    private void DismissTutorial()
    {
        _settings.Current.Ui.TutorialDone = true;
        Persist();
        OnPropertyChanged(nameof(ShowTutorial));
        MaybeShowSelfUpdateOffer();
    }

    [RelayCommand]
    private void OpenHelpFromTutorial() => HelpWindow.ShowFor(HelpTopic.Main);

#if DEBUG
    internal void SetTutorialForReview() => _settings.Current.Ui.TutorialDone = false;

    internal void SetSelfUpdateOfferForReview() => _settings.Current.SelfUpdate.OfferAnswered = false;
#endif
}
