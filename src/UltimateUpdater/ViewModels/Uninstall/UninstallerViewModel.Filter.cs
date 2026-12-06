using System.Collections.Frozen;
using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Uninstall;

namespace UltimateUpdater.ViewModels.Uninstall;

public sealed partial class UninstallerViewModel
{
    private SettingsService? _settings;

    internal SettingsService? Settings
    {
        get => _settings;
        set
        {
            if (ReferenceEquals(_settings, value))
                return;

            _settings = value;
            Filter = value is { Current: var settings }
                ? new UninstallFilter
                {
                    Risks = ReadEnumSet<CleanupRiskLevel>(settings.UninstallerFilterRisks),
                    Kinds = ReadEnumSet<UninstallEntryKind>(settings.UninstallerFilterKinds),
                    InstalledLast30Days = settings.UninstallerFilterLast30Days,
                    MinSizeMegabytes = NormalizeMinimumSize(settings.UninstallerFilterMinMegabytes),
                    ShowSystemEntries = settings.UninstallerShowSystemEntries,
                }
                : new UninstallFilter();

            if (_all.Count > 0)
                Refresh();
        }
    }

    public UninstallFilter Filter
    {
        get => _filter;
        private set => SetProperty(ref _filter, value);
    }

    private UninstallFilter _filter = new();

    // The two visibility switches count when they differ from the default view.
    public int FilterActiveCount => Filter.ActiveCount + (HideUnavailable ? 0 : 1) + (HideGames ? 1 : 0);

    public bool HasActiveFilters => FilterActiveCount > 0;

    public string FilterActiveTip => string.Format(CultureInfo.CurrentUICulture, Loc["UninstallerFilterActiveTip"], FilterActiveCount);

    public bool EmptyBecauseFilterCriteria { get; private set; }

    private DateOnly FilterToday => DateOnly.FromDateTime(UtcNow().ToLocalTime());

    private bool IsExcludedByFilter(UninstallRowViewModel row, DateOnly today) =>
        row.State == UninstallRowState.Idle && !row.IsSelected && !Filter.Passes(row, today, SuggestedKeys);

    public void ApplyFilter(UninstallFilter filter)
    {
        Filter = filter with
        {
            Risks = filter.Risks.ToFrozenSet(),
            Kinds = filter.Kinds.ToFrozenSet(),
            MinSizeMegabytes = NormalizeMinimumSize(filter.MinSizeMegabytes),
        };

        if (Settings is { } settings)
        {
            settings.Current.UninstallerFilterRisks = Filter.Risks.Order().Select(risk => risk.ToString()).ToList();
            settings.Current.UninstallerFilterKinds = Filter.Kinds.Order().Select(kind => kind.ToString()).ToList();
            settings.Current.UninstallerFilterLast30Days = Filter.InstalledLast30Days;
            settings.Current.UninstallerFilterMinMegabytes = (int)(Filter.MinSizeMegabytes ?? 0);
            settings.Current.UninstallerShowSystemEntries = Filter.ShowSystemEntries;
            settings.SaveDeferred();
        }

        Refresh();
    }

    [RelayCommand(CanExecute = nameof(HasActiveFilters))]
    private void ClearFilter()
    {
        HideUnavailable = true;
        HideGames = false;
        ApplyFilter(new UninstallFilter());
    }

    private static long? NormalizeMinimumSize(long? megabytes) =>
        megabytes is > 0 ? Math.Min(megabytes.Value, AppSettings.MaxUninstallerFilterMegabytes) : null;

    private static FrozenSet<T> ReadEnumSet<T>(IEnumerable<string> names) where T : struct, Enum =>
        Enum.GetValues<T>().Where(value => names.Contains(value.ToString(), StringComparer.Ordinal)).ToFrozenSet();
}
