using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Models.Settings;

namespace UltimateUpdater.ViewModels.Settings;

/// <summary>One scheduled run of a saved cleanup profile, as a row of the automation page.</summary>
public sealed partial class CleanupPlanViewModel : ObservableObject
{
    private readonly CleanupPlan _plan;
    private readonly Action _changed;
    private readonly Func<string, bool> _profileExists;
    private readonly Action<CleanupPlanViewModel> _remove;
    private readonly Action<CleanupPlanViewModel> _editProfile;

    internal CleanupPlanViewModel(
        CleanupPlan plan, AutomationScheduleViewModel schedule, Action changed, Func<string, bool> profileExists,
        Action<CleanupPlanViewModel> remove, Action<CleanupPlanViewModel> editProfile)
    {
        _plan = plan;
        Schedule = schedule;
        _changed = changed;
        _profileExists = profileExists;
        _remove = remove;
        _editProfile = editProfile;
    }

    internal CleanupPlan Plan => _plan;

    /// <summary>The row's texts bind through this; the row's data context is not the page's view model.</summary>
    public LocalizationService Loc => LocalizationService.Instance;

    public AutomationScheduleViewModel Schedule { get; }

    public bool Enabled
    {
        get => _plan.Enabled;
        set
        {
            if (_plan.Enabled == value)
                return;

            _plan.Enabled = value;
            OnPropertyChanged();
            _changed();
        }
    }

    /// <summary>The chosen profile's id. A combo clears this while its list is rebuilt: null is never a choice and is ignored.</summary>
    public string? ProfileId
    {
        get => _plan.ProfileId;
        set
        {
            if (value is null || string.Equals(_plan.ProfileId, value, StringComparison.Ordinal))
                return;

            _plan.ProfileId = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ProfileMissing));
            _changed();
        }
    }

    /// <summary>True when the plan's profile was deleted since: the page asks for another one.</summary>
    public bool ProfileMissing => !_profileExists(_plan.ProfileId);

    public AutomationMode Mode
    {
        get => _plan.Mode;
        set
        {
            if (_plan.Mode == value)
                return;

            _plan.Mode = value;
            OnPropertyChanged();
            _changed();
        }
    }

    /// <summary>Re-reads the profile after the profile list was rebuilt: the combo lost its selection with the old items.</summary>
    internal void RefreshProfileState()
    {
        OnPropertyChanged(nameof(ProfileId));
        OnPropertyChanged(nameof(ProfileMissing));
    }

    [RelayCommand]
    private void Remove() => _remove(this);

    [RelayCommand]
    private void EditProfile() => _editProfile(this);
}

/// <summary>The timer of one of the user's own cleanup tasks, or a timer whose task was deleted since.</summary>
public sealed partial class CustomTaskTimerViewModel : ObservableObject
{
    private readonly CustomTaskTimer _timer;
    private readonly Action<CustomTaskTimer> _store;
    private readonly Action _changed;
    private readonly Action<CustomTaskTimerViewModel> _remove;

    /// <summary>The row's texts bind through this; the row's data context is not the page's view model.</summary>
    public LocalizationService Loc => LocalizationService.Instance;

    internal CustomTaskTimerViewModel(
        CustomTaskTimer timer, string name, bool missing, AutomationScheduleViewModel schedule,
        Action<CustomTaskTimer> store, Action changed, Action<CustomTaskTimerViewModel> remove)
    {
        _timer = timer;
        Name = name;
        IsMissing = missing;
        Schedule = schedule;
        _store = store;
        _changed = changed;
        _remove = remove;
    }

    internal CustomTaskTimer Timer => _timer;

    public string Name { get; }

    /// <summary>The task behind the timer no longer exists.</summary>
    public bool IsMissing { get; }

    public AutomationScheduleViewModel Schedule { get; }

    /// <summary>The timer is added to the settings with its first change, so a task nobody scheduled leaves no entry behind.</summary>
    internal void Touched()
    {
        _store(_timer);
        _changed();
    }

    public bool Enabled
    {
        get => _timer.Enabled;
        set
        {
            if (_timer.Enabled == value)
                return;

            _timer.Enabled = value;
            OnPropertyChanged();
            Touched();
        }
    }

    public AutomationMode Mode
    {
        get => _timer.Mode;
        set
        {
            if (_timer.Mode == value)
                return;

            _timer.Mode = value;
            OnPropertyChanged();
            Touched();
        }
    }

    [RelayCommand]
    private void Remove() => _remove(this);
}
