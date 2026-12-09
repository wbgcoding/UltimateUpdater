using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Data;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Models;
using UltimateUpdater.Services.Automation;
using UltimateUpdater.Services.Sources;

namespace UltimateUpdater.ViewModels.Main;

// Scan result intake: the batched drain of found items into the table, row bookkeeping, provider pills and icons.
public partial class MainViewModel
{
    /// <summary>Providers report finds from their own threads. A blocking dispatcher call plus a full header recount per find would stall the window for most of a second on a large scan, so finds are queued here and drained in batches by a timer.</summary>
    private void OnItemFound(UpdateItem item) => _pendingItems.Enqueue(item);

    /// <summary>Past this many rows the drain slows down: every tick re-groups and re-counts the whole table, which grows with the rows already shown, not with the few that arrived.</summary>
    private const int SlowFlushRowCount = 100;

    private static readonly TimeSpan FastFlushInterval = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan SlowFlushInterval = TimeSpan.FromMilliseconds(500);

    /// <summary>One timer-driven pass over everything the providers reported since the last tick.</summary>
    internal void Flush()
    {
        // Which sources had finished before the drain: a source reports its last item before Done, so all their items are drained below. One finishing during the drain waits for the next tick; enriching it now would miss items that arrived meanwhile, and enrichment runs once per source per scan.
        var doneBeforeDrain = _liveStatuses.Values
            .Where(status => status.State == ProviderScanState.Done)
            .Select(status => status.SourceId)
            .ToHashSet(StringComparer.Ordinal);

        var added = DrainPendingItems();

        if (added.Count > 0)
        {
            // Before FlushProviderStatuses: a source reporting Done on the same tick as its last items triggers EnrichSource, which reads Updates and fires once per source per scan. One notification for the whole batch; the table binds to the visible set, which gains the new rows one at a time so each eases in on its own.
            Updates.AddRange(added);
        }

        // Assigning Interval restarts the timer, so it is written only when the band changed.
        var interval = Updates.Count >= SlowFlushRowCount ? SlowFlushInterval : FastFlushInterval;
        if (_flushTimer.Interval != interval)
            _flushTimer.Interval = interval;

        FlushProviderStatuses(doneBeforeDrain);

        if (added.Count > 0)
        {
            RefreshSelectionState();
            ResolveIconsAsync(added);
        }

        // One recount per tick instead of one per item.
        RefreshHeader(resortManualOnly: false);
    }

    private static readonly IReadOnlyDictionary<string, HistoryEntry> NoRollbackIndex =
        new Dictionary<string, HistoryEntry>();

    private List<UpdateRowViewModel> DrainPendingItems()
    {
        var added = new List<UpdateRowViewModel>();
        // A row replaced within this drain leaves Updates in the single RemoveRange below.
        var replaced = new List<UpdateRowViewModel>();
        // Reads the HistoryService's index as it stands, never a file: this runs once per flush tick on the dispatcher. No index yet means no rollback offers on these rows.
        var lastSuccessfulInstalls = _history.RollbackIndex ?? NoRollbackIndex;

        while (_pendingItems.TryDequeue(out var item))
        {
            var key = PackageKey(item);
            _scanSeenKeys.Add(key);

            // The same update still on screen from the last scan keeps its row so the table never blanks; it is replaced only when the version changed or it carries a stale install result.
            if (_rowsByKey.TryGetValue(key, out var existing))
            {
                // A live result of any shape means this row no longer serves cached data.
                _cacheOnlyKeys.Remove(key);

                // A row in an install batch must never be replaced here although the source still reports its pre-install data. Replacing it orphans the running row (status reports match by source and id, not identity) and leaves an Idle look-alike that could be queued for a second, concurrent install.
                if (existing.InstallState is RowInstallState.Queued or RowInstallState.Running)
                    continue;

                // A reinstall's row stays the same across its removal and install and holds the install-only retry afterwards: a listing from before the removal must not swap it for a plain update row.
                if (HeldByReinstall(existing))
                    continue;

                if (existing.InstallState == RowInstallState.Idle
                    && string.Equals(existing.AvailableVersion, item.AvailableVersion, StringComparison.Ordinal)
                    && string.Equals(existing.InstalledVersion, item.InstalledVersion, StringComparison.Ordinal)
                    && ChildrenUnchanged(existing, item))
                {
                    // A snooze can expire between scans with nothing else changed, so this fast path must re-check it; so must a rollback that became available.
                    ApplySnoozeState(existing);
                    ApplyPersistentFailureState(existing);
                    ApplyDowngradeState(existing, lastSuccessfulInstalls);
                    continue;
                }

                // Also out of this batch, not only the table: a row created earlier in the same drain is not in Updates yet.
                replaced.Add(existing);
                added.Remove(existing);
                _rowsByKey.Remove(key);
            }

            var ignored = IsIgnored(item);
            var row = new UpdateRowViewModel(item, _logging, Ignore, this, ShowErrorDetail, ShowChangelogAsync)
            {
                IsIgnored = ignored,
                IsIgnoredAllVersions = _settings.Current.Excludes.Contains(PackageKey(item)),
                IsAlwaysSelected = IsAlwaysSelected(item),
                IsSelected = ShouldPreselect(item, ignored),
                HoldBackDays = _settings.Current.Install.HoldBackDays,
                HoldBackClock = _clock,
            };
            // Also sets IsSnoozed, which clears IsSelected again for a snoozed critical row.
            ApplySnoozeState(row);
            // A package flagged NeedsManualWork by an earlier session must read as flagged from the moment it appears.
            ApplyPersistentFailureState(row);
            // A package rollback-eligible from an earlier session's install must read as such from the moment it appears.
            ApplyDowngradeState(row, lastSuccessfulInstalls);
            TrackSelection(row);
            _rowsByKey[key] = row;
            added.Add(row);
        }

        Updates.RemoveRange(replaced);

        return added;
    }

    /// <summary>Wires a new row into selection-state recomputation. Every path that creates an <see cref="UpdateRowViewModel"/> must call this before the row reaches the UI: an untracked row can be ticked on screen, but <see cref="RefreshSelectionState"/> never reruns for it and the toolbar's install button stays disabled.</summary>
    private void TrackSelection(UpdateRowViewModel row)
    {
        row.PropertyChanged += (_, args) =>
        {
            OnRowColumnDataChanged(args.PropertyName);

            // A bulk change raises these once itself when done (see _suppressSelectionRefresh).
            if (_suppressSelectionRefresh)
                return;

            // The headline counts pending installs, so a finishing or failing row moves it.
            if (args.PropertyName == nameof(UpdateRowViewModel.InstallState))
            {
                OnPropertyChanged(nameof(HeadlineText));
                OnPropertyChanged(nameof(HeadlineCriticalText));
                RefreshTrayStatus();
                RefreshPillOpenCounts();
            }

            if (args.PropertyName is nameof(UpdateRowViewModel.IsSelected)
                or nameof(UpdateRowViewModel.CanInstall)
                or nameof(UpdateRowViewModel.DownloadSizeBytes))
            {
                RefreshSelectionState();
            }
        };
    }

    /// <summary>The caller's version comparison is meaningless for a row whose parent has no version: Steam's single row has both versions null, so every scan would find nothing changed and freeze its children at the first scan's list. True only when both lists have the same length and every child's id and versions match in order (the source reports children in a stable order).</summary>
    private static bool ChildrenUnchanged(UpdateRowViewModel existing, UpdateItem item)
    {
        if (existing.Children.Count != item.Children.Count)
            return false;

        for (var i = 0; i < item.Children.Count; i++)
        {
            var existingChild = existing.Children[i];
            var newChild = item.Children[i];

            if (!string.Equals(existingChild.Item.Id, newChild.Id, StringComparison.Ordinal)
                || !string.Equals(existingChild.AvailableVersion, newChild.AvailableVersion, StringComparison.Ordinal)
                || !string.Equals(existingChild.InstalledVersion, newChild.InstalledVersion, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Finished rows leave when the next scan starts. Succeeded only: a failure keeps its Retry and Details.</summary>
    private void DropFinishedRows()
    {
        var finished = _rowsByKey
            .Where(pair => pair.Value.InstallState == RowInstallState.Succeeded && !HeldByReinstall(pair.Value))
            .Select(pair => pair.Key)
            .ToList();

        var toRemove = new List<UpdateRowViewModel>(finished.Count);
        foreach (var key in finished)
        {
            if (_rowsByKey.TryGetValue(key, out var row))
                toRemove.Add(row);

            _rowsByKey.Remove(key);
        }

        // One notification for the whole sweep: Updates.CollectionChanged runs a full ApplyFilter each time.
        Updates.RemoveRange(toRemove);
    }

    /// <summary>Drops rows a completed scan no longer found, except a queued or running row, which is not the scan's to remove.</summary>
    private void RemoveStaleRows()
    {
        var stale = _rowsByKey.Keys
            .Where(k => !_scanSeenKeys.Contains(k))
            .Where(k => _rowsByKey[k].InstallState is not (RowInstallState.Queued or RowInstallState.Running))
            .Where(k => !HeldByReinstall(_rowsByKey[k]))
            .Where(k => !IsRowFromIncompleteSource(k))
            .ToList();

        var toRemove = new List<UpdateRowViewModel>(stale.Count);
        foreach (var key in stale)
        {
            if (_rowsByKey.TryGetValue(key, out var row))
                toRemove.Add(row);

            _rowsByKey.Remove(key);
            _cacheOnlyKeys.Remove(key);
        }

        // One notification for the whole sweep: Updates.CollectionChanged runs a full ApplyFilter each time.
        Updates.RemoveRange(toRemove);
    }

    /// <summary>Copies the providers' current state into their pills. The ProviderStatus objects are mutated in place by the scanning threads, so reading them here yields the latest counts without any provider marshalling to the UI thread.</summary>
    /// <param name="doneBeforeDrain">The sources whose items have all reached the table (see <see cref="Flush"/>); only these are enriched. Null (a pill rebuild outside a flush) enriches none.</param>
    private void FlushProviderStatuses(IReadOnlySet<string>? doneBeforeDrain = null)
    {
        // One shared instant for every pill's "running a while" check, on the flush tick that already runs during a scan.
        var now = DateTimeOffset.UtcNow;

        foreach (var status in _liveStatuses.Values)
        {
            // Ahead of the Tier C skip below: every source's rows enrich once it is done, pill or not.
            if (doneBeforeDrain?.Contains(status.SourceId) == true && _enrichedSourcesThisScan.Add(status.SourceId))
                EnrichSource(status.SourceId);

            var (category, tier) = SourceGroupingFor(status.SourceId);

            // Tier C sources (stores, launchers, Steam, vendor driver pages) get no pill: the bottom row is for sources that install something, the manual rows have their own category.
            if (tier == SourceTier.C)
            {
                RemovePill(status.SourceId);
                continue;
            }

            if (!_providerStatusById.TryGetValue(status.SourceId, out var vm))
            {
                vm = new ProviderStatusViewModel(status.SourceId, category, tier)
                {
                    IsEnabled = IsSourceEnabled(status.SourceId),
                    IsFilterActive = IsSourceFilterFor(status.SourceId),
                };
                _providerStatusById[status.SourceId] = vm;
                ProviderStatuses.Add(vm);
            }

            vm.Apply(status);
            vm.RefreshSlowState(now);
        }

        RefreshPillOpenCounts();
    }

    /// <summary>Sets each pill's chip number to the rows of its source that still offer an update: one pass over the rows, cheap enough for the flush tick.</summary>
    private void RefreshPillOpenCounts()
    {
        var open = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in Updates)
        {
            if (row.InstallState == RowInstallState.Succeeded)
                continue;

            // Ignored and snoozed rows are hidden by the filter unless "show ignored" is on, so the chip leaves them out like the table and the failure chip.
            if (!ShowIgnored && (IsIgnored(row.Item) || IsSnoozed(row.Item)))
                continue;

            open[row.Item.SourceId] = open.GetValueOrDefault(row.Item.SourceId) + 1;
        }

        foreach (var pill in ProviderStatuses)
            pill.OpenCount = open.GetValueOrDefault(pill.SourceId);
    }

    private void RemovePill(string key)
    {
        if (!_providerStatusById.TryGetValue(key, out var vm))
            return;

        ProviderStatuses.Remove(vm);
        _providerStatusById.Remove(key);
    }

    /// <summary>The category and tier a pill groups by, read from the source so it cannot drift.</summary>
    private (UpdateCategory Category, SourceTier Tier) SourceGroupingFor(string sourceId)
    {
        var source = _sources.FirstOrDefault(s => s.Id == sourceId);
        return source is null ? (UpdateCategory.Software, SourceTier.A) : (source.Category, source.Tier);
    }

    /// <summary>Icons come from the registry and the file system, so they are resolved off the UI thread.</summary>
    private void ResolveIconsAsync(IReadOnlyList<UpdateRowViewModel> rows)
    {
        if (rows.Count == 0)
            return;

        // Children (Steam's games) show inside their parent row and need icons of their own.
        var all = rows.Concat(rows.SelectMany(row => row.Children)).ToList();

        _ = Task.Run(() =>
        {
            foreach (var row in all)
            {
                try
                {
                    var icon = _iconCache.GetIcon(row.Item.SourceId, row.Item.Id, row.Item.Name, row.Item.OpenTarget);
                    if (icon is null)
                        continue;

                    icon.Freeze();
                    _dispatcher.InvokeAsync(() => row.Icon = icon, DispatcherPriority.Background);
                }
                catch (Exception ex)
                {
                    // One row's icon resolution failing (locked file, odd registry entry) must not stop the rest of the batch.
                    _logging.Warn($"Icon resolution failed for '{row.Item.SourceId}:{row.Item.Id}': {ex.Message}");
                }
            }
        });
    }

    /// <summary>Providers report from their own threads. A dispatcher hop per status change (each recounting every header figure) would bury the UI thread under callbacks on a large scan, so nothing is marshalled here and the flush timer picks the state up at a fixed rate.</summary>
    private void OnProviderStatusChanged(ProviderStatus status) => _liveStatuses[status.SourceId] = status;
}
