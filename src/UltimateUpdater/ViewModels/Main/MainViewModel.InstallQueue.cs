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
using UltimateUpdater.Services.Sources;

namespace UltimateUpdater.ViewModels.Main;

// Install queue panel: the queued and running rows, their order and taking a row out of the queue.
public partial class MainViewModel
{
    /// <summary>The queue panel's own row order, separate from <see cref="InstallBatch"/> (which follows the order rows were added, not the user's drag and drop). Rebuilt incrementally: rows that left Queued drop out, new ones append, the rest keep the user's order.</summary>
    public ObservableCollection<UpdateRowViewModel> QueueRows { get; } = [];

    [ObservableProperty]
    private bool isQueuePanelExpanded;

    public bool HasQueuedRows => QueueRows.Count > 0;

    public string QueuePanelHeaderText => string.Format(Loc["InstallQueueHeader"], QueueRows.Count);

    /// <summary>The queue's combined download size beside the header text; empty, not "0 B", when nothing reports one.</summary>
    public string QueueTotalSizeText
    {
        get
        {
            var total = QueueRows.Sum(r => r.DownloadSizeBytes ?? 0L);
            return total > 0 ? FormatBytes(total) : string.Empty;
        }
    }

    public bool HasQueueTotalSize => QueueTotalSizeText.Length > 0;

    private void SyncQueueRows()
    {
        var queued = InstallBatch.Where(r => r.InstallState == RowInstallState.Queued).ToList();
        var queuedSet = new HashSet<UpdateRowViewModel>(queued);

        for (var i = QueueRows.Count - 1; i >= 0; i--)
            if (!queuedSet.Contains(QueueRows[i]))
                QueueRows.RemoveAt(i);

        foreach (var row in queued)
            if (!QueueRows.Contains(row))
                QueueRows.Add(row);

        OnPropertyChanged(nameof(HasQueuedRows));
        OnPropertyChanged(nameof(QueuePanelHeaderText));
        OnPropertyChanged(nameof(QueueTotalSizeText));
        OnPropertyChanged(nameof(HasQueueTotalSize));
    }

    /// <summary>The same incremental rebuild as <see cref="SyncQueueRows"/>, for the running-rows strip.</summary>
    private void SyncRunningRows()
    {
        var running = InstallBatch.Where(r => r.InstallState == RowInstallState.Running).ToList();
        var runningSet = new HashSet<UpdateRowViewModel>(running);

        for (var i = RunningRows.Count - 1; i >= 0; i--)
            if (!runningSet.Contains(RunningRows[i]))
                RunningRows.RemoveAt(i);

        foreach (var row in running)
            if (!RunningRows.Contains(row))
                RunningRows.Add(row);

        OnPropertyChanged(nameof(RunningCount));
        OnPropertyChanged(nameof(HasMultipleRunning));
        OnPropertyChanged(nameof(ShowSingleInstallView));
        OnPropertyChanged(nameof(InstallRunningCountText));
    }

    /// <summary>Pushes the queue panel's order into whatever holds the rows back: the pending list for rows not yet handed over, the queue itself for rows inside a running <see cref="InstallQueue.RunAsync"/>. Each ignores rows it does not know, so calling both is safe.</summary>
    private void PushQueueOrder()
    {
        var order = QueueRows.ToList();
        if (order.Count == 0)
            return;

        // Rows the panel does not list (the folded-away twins of a shown row) sort behind the listed ones; OrderBy is stable.
        var position = new Dictionary<UpdateRowViewModel, int>();
        for (var i = 0; i < order.Count; i++)
            position[order[i]] = i;

        var reordered = _installPending.OrderBy(r => position.GetValueOrDefault(r, int.MaxValue)).ToList();
        _installPending.Clear();
        _installPending.AddRange(reordered);

        _installQueue.Reorder(order.Select(r => (r.Item.SourceId, r.Item.Id)).ToList());
    }

    /// <summary>Called by the queue panel's drop handler with the row's old and new index.</summary>
    public void MoveQueueRow(int oldIndex, int newIndex)
    {
        if (oldIndex == newIndex || oldIndex < 0 || newIndex < 0 || oldIndex >= QueueRows.Count || newIndex >= QueueRows.Count)
            return;

        QueueRows.Move(oldIndex, newIndex);
        PushQueueOrder();
    }

    [RelayCommand]
    private void RemoveFromQueue(UpdateRowViewModel? row)
    {
        if (row is null || row.InstallState != RowInstallState.Queued)
            return;

        TakeOutOfQueue(row);
        QueueRows.Remove(row);
        InstallBatch.Remove(row);

        row.MarkNotInstalled(Loc["InstallQueueItemRemoved"]);

        // The folded-away copies were queued with this row (see Expand) and have no queue line of their own, so they leave with it under the same rule.
        foreach (var partner in row.MergedPartners.Where(p => p.InstallState == RowInstallState.Queued && !QueueRows.Contains(p)))
        {
            TakeOutOfQueue(partner);
            InstallBatch.Remove(partner);
            partner.MarkNotInstalled(Loc["InstallQueueItemRemoved"]);
        }

        RefreshInstallProgress();
    }

    /// <summary>Keys of queued rows that were removed while the elevated worker already held them. The worker
    /// answers such a row with "cancelled" only once its turn comes; that late answer must not bring the
    /// removed row back as stopped.</summary>
    private readonly HashSet<string> _removedFromElevatedJob = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Takes a queued row out of whichever list still holds it. The pending list and the queue let go
    /// at once. A row still missing from both has already gone out with the admin batch, which the queue
    /// hands to the elevated worker as a whole when the batch starts: the removal then travels as a stop for
    /// that one item, which the worker keeps until the item's turn and then skips it.</summary>
    private void TakeOutOfQueue(UpdateRowViewModel row)
    {
        if (_installPending.Remove(row) || _installQueue.Remove(row.Item.SourceId, row.Item.Id))
            return;

        lock (_removedFromElevatedJob)
            _removedFromElevatedJob.Add($"{row.Item.SourceId}:{row.Item.Id}");
        _installQueue.CancelItem(row.Item.SourceId, row.Item.Id);
    }

    /// <summary>True for a report the removed row must not show: the worker's "cancelled" answer (which ends the
    /// watch) and bare status lines before it. A row that had already started when the stop arrived shows its
    /// real progress and result.</summary>
    private bool IsAnswerToRemovedRow(InstallItemStatus status)
    {
        lock (_removedFromElevatedJob)
        {
            var key = $"{status.SourceId}:{status.ItemId}";
            if (!_removedFromElevatedJob.Contains(key))
                return false;

            if (status.IsTerminal || status.Error is not null)
            {
                _removedFromElevatedJob.Remove(key);
                return status.IsCancelled;
            }

            if (status.Percent <= 0 && status.BytesReceived is not > 0)
                return true;

            // It had already started when the stop arrived: its progress shows from here on, so its answer to the
            // stop has to show too, or the row would stay running for good.
            _removedFromElevatedJob.Remove(key);
            return false;
        }
    }
}
