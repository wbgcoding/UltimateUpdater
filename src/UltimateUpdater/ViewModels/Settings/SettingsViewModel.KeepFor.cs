using System.Collections.ObjectModel;

namespace UltimateUpdater.ViewModels.Settings;

/// <summary>The one "Keep logs and history for" choice that sets both retention values together.</summary>
public partial class SettingsViewModel
{
    /// <summary>The display-only entry offered while logs and history differ.</summary>
    private readonly DayOption _keepForMixed = new(DayOption.MixedDays, mixed: true);

    private bool _settingKeepFor;

    /// <summary>The four day values; a leading "different per kind" entry is present only while the two settings differ.</summary>
    public ObservableCollection<DayOption> KeepForOptions { get; private set; } = [];

    /// <summary>The common retention in days, or null while logs and history differ. Setting it writes both through
    /// their own properties (so both save paths run); null is ignored, the mixed entry cannot be picked as a value.</summary>
    public int? KeepForDays
    {
        get => LogRetentionDays == HistoryRetentionDays ? LogRetentionDays : null;
        set
        {
            if (value is not { } days || days == DayOption.MixedDays)
                return;

            _settingKeepFor = true;
            try
            {
                LogRetentionDays = days;
                HistoryRetentionDays = days;
            }
            finally
            {
                _settingKeepFor = false;
            }

            RefreshKeepFor();
        }
    }

    /// <summary>What the combo binds to: the common days, or <see cref="DayOption.MixedDays"/> while they differ.</summary>
    public int KeepForChoice
    {
        get => KeepForDays ?? DayOption.MixedDays;
        set => KeepForDays = value;
    }

    private void BuildKeepForOptions()
    {
        KeepForOptions = [.. LogRetentionOptions.Select(option => new DayOption(option.Days))];
        if (KeepForDays is null)
            KeepForOptions.Insert(0, _keepForMixed);
    }

    /// <summary>Called whenever a retention value changed; one notification once a paired write has finished.</summary>
    private void RefreshKeepFor()
    {
        if (_settingKeepFor)
            return;

        var mixed = KeepForDays is null;
        var hasMixed = KeepForOptions.Count > 0 && KeepForOptions[0].IsMixed;
        if (mixed && !hasMixed)
            KeepForOptions.Insert(0, _keepForMixed);

        OnPropertyChanged(nameof(KeepForDays));
        OnPropertyChanged(nameof(KeepForChoice));

        if (!mixed && hasMixed)
            KeepForOptions.RemoveAt(0);
    }
}
