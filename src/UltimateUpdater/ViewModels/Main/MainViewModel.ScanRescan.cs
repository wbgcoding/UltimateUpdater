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

// Rescanning a single source without a full scan.
public partial class MainViewModel
{
    /// <summary>WindowsUpdateSource.Install throws the "no longer offered" message only when the update's GUID is absent from a fresh search; a revision bump between scan and install never gets here (WindowsUpdateMatching.PickInstallTarget handles it). The row is then stale, so this rescans that one source in the background, without disturbing a running full scan or other sources' rows.</summary>
    internal async Task RescanSingleSourceAsync(string sourceId)
    {
        var beforeKeys = _rowsByKey
            .Where(pair => pair.Value.Item.SourceId == sourceId
                && pair.Value.InstallState is not (RowInstallState.Queued or RowInstallState.Running))
            .Select(pair => pair.Key)
            .ToList();

        // _scanSeenKeys accumulates across full scans and resets only when one starts, so it may hold this source's old keys; using it would never find a row stale. This rescan tracks what it finds itself.
        var seenThisRescan = new HashSet<string>(StringComparer.Ordinal);
        void OnFound(UpdateItem item)
        {
            if (string.Equals(item.SourceId, sourceId, StringComparison.Ordinal))
                lock (seenThisRescan)
                    seenThisRescan.Add(PackageKey(item));
        }

        // Must start on the UI thread: the key snapshot above reads the row index before the first await. Continuations may run on a pool thread, so every touch of view-model state below goes through the dispatcher. The pill's spinner and the progress bar read like a full scan meanwhile; the rescan holds a lease on the scanning state instead of restoring it, so a full scan starting or ending meanwhile is never overridden.
        void OnStatus(ProviderStatus status)
        {
            if (!string.Equals(status.SourceId, sourceId, StringComparison.Ordinal))
                return;

            _dispatcher.InvokeAsync(() =>
            {
                if (_providerStatusById.TryGetValue(sourceId, out var pill))
                    pill.Apply(status);

                RefreshHeader(resortManualOnly: false);
            });
        }

        // Read once: Stop cancels this token, and the orchestrator reports a cancelled run as Done, so the check below needs the token itself.
        var token = Volatile.Read(ref _rescanCts).Token;

        _scanOrchestrator.ItemFound += OnFound;
        _scanOrchestrator.ProviderStatusChanged += OnStatus;

        _dispatcher.Invoke(() =>
        {
            _singleSourceRescanLeases++;
            RefreshIsScanning();
        });

        try
        {
            await _scanOrchestrator.RescanSourceAsync(sourceId, token);
        }
        catch (Exception ex)
        {
            _logging.Warn($"Automatic rescan of '{sourceId}' after a stale install result did not complete: {ex.Message}");
            return;
        }
        finally
        {
            _scanOrchestrator.ItemFound -= OnFound;
            _scanOrchestrator.ProviderStatusChanged -= OnStatus;

            _dispatcher.Invoke(() =>
            {
                _singleSourceRescanLeases--;
                RefreshIsScanning();
            });
        }

        _dispatcher.Invoke(() =>
        {
            Flush();

            // A transient failure or the user's cancel must not read as "not offered any more". OnStatus kept _liveStatuses current, so its value is what this rescan ended on. Only a clean Done or NotInstalled means the source ran its course; anything else (Error, Cancelled, no status) leaves the source's rows as they were, as a full scan's RemoveStaleRows does for cache-only rows.
            var rescanSucceeded = _liveStatuses.TryGetValue(sourceId, out var finalStatus)
                && finalStatus.State is ProviderScanState.Done or ProviderScanState.NotInstalled
                && !token.IsCancellationRequested;

            if (rescanSucceeded)
            {
                // Anything from before that this rescan did not find is gone: dropped like RemoveStaleRows does, but only for this source.
                var gone = new List<UpdateRowViewModel>();
                foreach (var key in beforeKeys)
                {
                    if (seenThisRescan.Contains(key))
                        continue;

                    if (_rowsByKey.TryGetValue(key, out var row)
                        && row.InstallState is not (RowInstallState.Queued or RowInstallState.Running)
                        && !HeldByReinstall(row))
                    {
                        gone.Add(row);
                        _rowsByKey.Remove(key);
                    }
                }

                // One Reset for the whole sweep, not a Remove and filter pass per row.
                Updates.RemoveRange(gone);
            }

            RefreshHeader(resortManualOnly: false);
        });
    }
}
