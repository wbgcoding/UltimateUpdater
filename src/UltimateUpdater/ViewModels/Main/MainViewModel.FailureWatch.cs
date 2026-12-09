using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Data;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Models;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.Sources;

namespace UltimateUpdater.ViewModels.Main;

// The persistent-failure watch: keeps each row's failure tally and the filter chip's count in step with its install state.
public partial class MainViewModel
{
    /// <summary>Rows wired to keep their <see cref="UpdateRowViewModel.PersistentFailureAttempts"/> and this chip's count in step with <see cref="AppSettings.PersistentFailures"/> whenever InstallState flips. Attached lazily the first time a row reaches <see cref="PassesFilters"/>, since every row passes there long before it can change state.</summary>
    private readonly Dictionary<UpdateRowViewModel, PropertyChangedEventHandler> _persistentFailureWatched = [];

    /// <summary>Test seam: whether the row is still wired to the persistent-failure bookkeeping.</summary>
    internal bool IsWatchingPersistentFailuresForTest(UpdateRowViewModel row) => _persistentFailureWatched.ContainsKey(row);

    private void WatchPersistentFailureState(UpdateRowViewModel row)
    {
        if (_persistentFailureWatched.ContainsKey(row))
            return;

        SyncPersistentFailureAttempts(row);
        PropertyChangedEventHandler handler = (_, args) =>
        {
            if (args.PropertyName != nameof(UpdateRowViewModel.InstallState))
                return;

            SyncPersistentFailureAttempts(row);
            NotifyPersistentFailureCountChanged();
            if (ShowOnlyPersistentFailures
                || (LeavesFold(row) && (_mergedAway.Contains(row) || row.HasAlternateSources)))
                ApplyFilter();
        };
        _persistentFailureWatched[row] = handler;
        row.PropertyChanged += handler;
    }

    /// <summary>Lets go of rows that left <see cref="Updates"/> (replaced by a rescan, dropped by a sweep); otherwise every row ever shown stays reachable through its subscription for the whole session.</summary>
    private void PruneWatchedPersistentFailureRows()
    {
        if (_persistentFailureWatched.Count == 0)
            return;

        var current = new HashSet<UpdateRowViewModel>(Updates);
        foreach (var (row, handler) in _persistentFailureWatched.ToList())
        {
            if (current.Contains(row))
                continue;

            row.PropertyChanged -= handler;
            _persistentFailureWatched.Remove(row);
        }
    }

    private void SyncPersistentFailureAttempts(UpdateRowViewModel row)
    {
        PersistentFailureRecord? record = null;
        var flagged = row.InstallState == RowInstallState.NeedsManualWork
            && _settings.Current.PersistentFailures.TryGetValue(PackageKey(row.Item), out record);

        row.PersistentTallyIsUnchanged =
            flagged && record!.Signature.StartsWith(UnchangedSignaturePrefix, StringComparison.Ordinal);
        row.PersistentFailureAttempts = flagged ? record!.Count : 0;
    }

    /// <summary>The "keeps failing" chip's count, over the live rows rather than the settings dictionary, so it matches what turning the chip on would show. Only rows the filter itself would show: an ignored stuck row, a snoozed row or one of the hidden manual category is held back by PassesFilters the same way.</summary>
    public int PersistentFailureCount => Updates.Count(u => u.InstallState == RowInstallState.NeedsManualWork
        && !IsIgnored(u.Item) && (ShowIgnored || !IsSnoozed(u.Item)) && !(HideManual && u.IsManualOnly)
        && IsSourceEnabled(u.Item.SourceId) && !_mergedAway.Contains(u));

    /// <summary>Hidden entirely while there is nothing to collect, never an empty chip.</summary>
    public bool HasPersistentFailures => PersistentFailureCount > 0;

    /// <summary>Offered only while there is something to collect or its filter is on, so it can always be turned off.</summary>
    public bool ShowPersistentFailureFilter => HasPersistentFailures || ShowOnlyPersistentFailures;

    public string PersistentFailureFilterLabel => string.Format(Loc["FilterPersistentFailures"], PersistentFailureCount);

    /// <summary>The chip's visible text, short enough for the default window width; the long <see cref="PersistentFailureFilterLabel"/> stays the tooltip and accessible name.</summary>
    public string PersistentFailureChipLabel => string.Format(Loc["FilterChipFailures"], PersistentFailureCount);

    private void NotifyPersistentFailureCountChanged()
    {
        OnPropertyChanged(nameof(PersistentFailureCount));
        OnPropertyChanged(nameof(HasPersistentFailures));
        OnPropertyChanged(nameof(ShowPersistentFailureFilter));
        OnPropertyChanged(nameof(PersistentFailureFilterLabel));
        OnPropertyChanged(nameof(PersistentFailureChipLabel));
    }
}
