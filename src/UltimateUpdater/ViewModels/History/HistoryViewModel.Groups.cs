using System.ComponentModel;
using System.Globalization;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;

namespace UltimateUpdater.ViewModels.History;

/// <summary>One install run in the history window: its entries, the header line, and whether the group is open. The header counts the whole run, not just what the filters currently show.</summary>
public sealed partial class HistoryRunGroup : ObservableObject
{
    private readonly int _updated;
    private readonly int _failed;

    internal HistoryRunGroup(IReadOnlyList<HistoryRowViewModel> rows)
    {
        Rows = rows;
        Start = rows.Min(r => r.Timestamp);
        _updated = rows.Count(r => r.Succeeded);
        _failed = rows.Count(r => r.Failed);

        // A run with a failure opens by itself, a clean one stays folded.
        isExpanded = _failed > 0;
    }

    public IReadOnlyList<HistoryRowViewModel> Rows { get; }

    /// <summary>The time of the run's first entry; groups sort on it, newest first.</summary>
    public DateTimeOffset Start { get; }

    public bool HasFailure => _failed > 0;

    [ObservableProperty]
    private bool isExpanded;

    /// <summary>The weekday and time for a run from the last week ("Tue 2:02 PM"), the full date and time for an older one.</summary>
    internal string WhenText => FormatWhen(Start.LocalDateTime, DateTime.Now, CultureInfo.CurrentUICulture);

    /// <summary>
    /// Weekday and short time are formatted apart: inside one custom pattern a lone "t" is the AM/PM
    /// designator, which is empty in cultures such as German.
    /// </summary>
    internal static string FormatWhen(DateTime local, DateTime now, CultureInfo culture) =>
        now - local < TimeSpan.FromDays(6)
            ? local.ToString("ddd", culture) + " " + local.ToString("t", culture)
            : local.ToString("g", culture);

    public string Header
    {
        get
        {
            var loc = LocalizationService.Instance;
            return _failed > 0
                ? string.Format(loc["HistoryRunHeaderFailed"], WhenText, _updated, _failed)
                : string.Format(loc["HistoryRunHeader"], WhenText, _updated);
        }
    }

    public override string ToString() => Header;

    /// <summary>The header is read from the resources in code, so a language change has to re-raise it.</summary>
    public void RefreshLocalizedText() => OnPropertyChanged(nameof(Header));
}

public partial class HistoryViewModel
{
    /// <summary>Entries with no run id (written before runs were recorded) belong to the same run when they fall on the same day and at most this far after the previous such entry.</summary>
    internal static readonly TimeSpan LegacyRunGap = TimeSpan.FromMinutes(10);

    /// <summary>The runs, newest first; empty while the flat list is shown. Set once at construction: the history window never gains entries while it is open.</summary>
    public IReadOnlyList<HistoryRunGroup> Runs { get; private set; } = [];

    [ObservableProperty]
    private bool groupRuns = true;

    /// <summary>Groups the rows by their run id; a row without one joins the run of the previous such row when it is on the same day and within <see cref="LegacyRunGap"/> of it. Each row gets its group in <see cref="HistoryRowViewModel.Run"/>.</summary>
    internal static IReadOnlyList<HistoryRunGroup> BuildRuns(IReadOnlyList<HistoryRowViewModel> rows)
    {
        var buckets = new List<List<HistoryRowViewModel>>();
        var byRunId = new Dictionary<string, List<HistoryRowViewModel>>(StringComparer.Ordinal);
        List<HistoryRowViewModel>? legacy = null;
        HistoryRowViewModel? previousLegacy = null;

        // Oldest first, so "the previous entry" is the one before in time. OrderBy is stable.
        foreach (var row in rows.OrderBy(r => r.Timestamp))
        {
            if (!string.IsNullOrEmpty(row.RunId))
            {
                if (!byRunId.TryGetValue(row.RunId, out var bucket))
                {
                    bucket = [];
                    byRunId[row.RunId] = bucket;
                    buckets.Add(bucket);
                }

                bucket.Add(row);
                continue;
            }

            var continues = legacy is not null && previousLegacy is not null
                && row.Timestamp.LocalDateTime.Date == previousLegacy.Timestamp.LocalDateTime.Date
                && row.Timestamp - previousLegacy.Timestamp <= LegacyRunGap;
            if (!continues)
            {
                legacy = [];
                buckets.Add(legacy);
            }

            legacy!.Add(row);
            previousLegacy = row;
        }

        var groups = buckets
            .Select(bucket => new HistoryRunGroup(bucket))
            .OrderByDescending(g => g.Start)
            .ToList();
        foreach (var group in groups)
        {
            foreach (var row in group.Rows)
                row.Run = group;
        }

        return groups;
    }

    /// <summary>Puts the view into or out of run groups and re-applies the sort, whose first key is the run when grouped.</summary>
    private void ApplyGrouping()
    {
        using (EntriesView.DeferRefresh())
        {
            EntriesView.GroupDescriptions.Clear();
            if (GroupRuns)
                EntriesView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(HistoryRowViewModel.Run)));

            ApplySort();
        }
    }

    partial void OnGroupRunsChanged(bool value)
    {
        if (_settings is not null)
        {
            _settings.Current.Ui.HistoryGrouped = value;
            _settings.SaveDeferred();
        }

        ApplyGrouping();
    }
}
