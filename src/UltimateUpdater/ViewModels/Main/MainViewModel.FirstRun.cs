using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Services.Help;
using UltimateUpdater.Views.Popups;

namespace UltimateUpdater.ViewModels.Main;

public partial class MainViewModel
{
    private bool _tutorialReady;

    public bool ShowTutorial => _tutorialReady && !_settings.Current.Ui.TutorialDone;

    internal void ShowFirstRunTutorial()
    {
        _tutorialReady = true;
        OnPropertyChanged(nameof(ShowTutorial));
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
#endif

    partial void MaybeShowSelfUpdateOffer();
}
