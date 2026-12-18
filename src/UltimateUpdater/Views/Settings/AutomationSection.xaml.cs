using UltimateUpdater.ViewModels.Settings;

namespace UltimateUpdater.Views.Settings;

public partial class AutomationSection
{
    /// <summary>The own tasks list opens by itself only while it is this short.</summary>
    private const int OwnTasksOpenUpTo = 3;

    private bool _ownTasksStateChosen;

    public AutomationSection()
    {
        InitializeComponent();
        Loaded += (_, _) => ChooseOwnTasksState();
        DataContextChanged += (_, _) => ChooseOwnTasksState();
    }

    /// <summary>Opens or closes the own tasks list once, from the number of tasks the page starts with.</summary>
    private void ChooseOwnTasksState()
    {
        if (_ownTasksStateChosen || DataContext is not SettingsViewModel viewModel)
            return;

        _ownTasksStateChosen = true;
        CustomTaskTimersExpander.IsExpanded = viewModel.CustomTaskTimers.Count <= OwnTasksOpenUpTo;
    }
}
