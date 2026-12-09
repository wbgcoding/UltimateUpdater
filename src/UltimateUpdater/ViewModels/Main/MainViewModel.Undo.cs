using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Models.Settings;

namespace UltimateUpdater.ViewModels.Main;

// The undo bar after ignoring or postponing: a few seconds to take the last ignore or snooze back.
public partial class MainViewModel
{
    /// <summary>The settings the ignore and snooze lists live in; read by the tests that check what an action wrote.</summary>
    internal Models.Settings.AppSettings CurrentSettings => _settings.Current;

    /// <summary>How long the bar stays before the last action becomes final.</summary>
    internal static readonly TimeSpan UndoVisibleFor = TimeSpan.FromSeconds(8);

    /// <summary>The clock the bar's expiry runs on; a test swaps in its own.</summary>
    internal TimeProvider UndoClock { get; set; } = TimeProvider.System;

    /// <summary>What a row's ignore and snooze marks looked like before an action: whether each of its two keys was in the ignore list and what each key's snooze was. Taking it back writes exactly this, so keys the action never touched stay as they are.</summary>
    internal sealed record RowMarks(
        UpdateRowViewModel Row,
        bool PackageExcluded,
        bool VersionExcluded,
        DateTimeOffset? PackageSnooze,
        DateTimeOffset? VersionSnooze,
        ExcludeInfo? PackageInfo = null,
        ExcludeInfo? VersionInfo = null);

    [ObservableProperty]
    private string undoText = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UndoCommand))]
    private bool showUndo;

    private IReadOnlyList<RowMarks> _undoMarks = [];
    private ITimer? _undoTimer;
    private int _undoGeneration;

    /// <summary>Snapshot of the rows' marks, taken before an ignore or snooze changes them.</summary>
    internal List<RowMarks> CaptureMarks(IEnumerable<UpdateRowViewModel> rows)
    {
        var excludes = _settings.Current.Excludes;
        var snoozed = _settings.Current.Snoozed;
        return rows.Select(row =>
        {
            var package = PackageKey(row.Item);
            var version = VersionKey(row.Item);
            return new RowMarks(
                row,
                excludes.Contains(package),
                excludes.Contains(version),
                snoozed.TryGetValue(package, out var packageUntil) ? packageUntil : null,
                snoozed.TryGetValue(version, out var versionUntil) ? versionUntil : null,
                _settings.Current.ExcludeInfo.GetValueOrDefault(package),
                _settings.Current.ExcludeInfo.GetValueOrDefault(version));
        }).ToList();
    }

    /// <summary>Raises the bar for the action that just ran and replaces any earlier one (the earlier action is final from now on).</summary>
    internal void ShowUndoFor(IReadOnlyList<RowMarks> before, string text)
    {
        if (before.Count == 0)
            return;

        _undoMarks = before;
        UndoText = text;
        ShowUndo = true;

        var generation = ++_undoGeneration;
        var context = SynchronizationContext.Current;
        _undoTimer?.Dispose();
        _undoTimer = UndoClock.CreateTimer(
            _ =>
            {
                // The clock may fire on a pool thread; the bar belongs to the UI thread.
                if (context is null || SynchronizationContext.Current == context)
                    ExpireUndo(generation);
                else
                    context.Post(_ => ExpireUndo(generation), null);
            },
            null, UndoVisibleFor, Timeout.InfiniteTimeSpan);
    }

    /// <summary>"Name 1.2 ignored." for one row, "N updates ignored." for several; a row without a version drops that part.</summary>
    private string UndoIgnoredText(IReadOnlyList<UpdateRowViewModel> rows) =>
        rows.Count == 1
            ? string.Format(Loc["UndoIgnoredOne"], rows[0].Name, rows[0].Item.AvailableVersion).Replace("  ", " ")
            : string.Format(Loc["UndoIgnoredMany"], rows.Count);

    /// <summary>The same for a postponed row or rows.</summary>
    private string UndoSnoozedText(IReadOnlyList<UpdateRowViewModel> rows) =>
        rows.Count == 1
            ? string.Format(Loc["UndoSnoozedOne"], rows[0].Name, rows[0].Item.AvailableVersion).Replace("  ", " ")
            : string.Format(Loc["UndoSnoozedMany"], rows.Count);

    private void ExpireUndo(int generation)
    {
        if (generation == _undoGeneration)
            HideUndo();
    }

    private void HideUndo()
    {
        _undoTimer?.Dispose();
        _undoTimer = null;
        _undoMarks = [];
        ShowUndo = false;
    }

    private bool CanUndo() => ShowUndo;

    /// <summary>Puts the marks of every affected row back as they were, saves once and re-filters once.</summary>
    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo()
    {
        var marks = _undoMarks;
        HideUndo();

        var excludes = _settings.Current.Excludes;
        var snoozed = _settings.Current.Snoozed;
        foreach (var mark in marks)
        {
            var package = PackageKey(mark.Row.Item);
            var version = VersionKey(mark.Row.Item);
            SetExcluded(package, mark.PackageExcluded, mark.PackageInfo ?? ExcludeInfoFor(mark.Row.Item));
            SetExcluded(version, mark.VersionExcluded, mark.VersionInfo ?? ExcludeInfoFor(mark.Row.Item));
            SetSnooze(snoozed, package, mark.PackageSnooze);
            SetSnooze(snoozed, version, mark.VersionSnooze);

            mark.Row.IsIgnored = IsIgnored(mark.Row.Item);
            mark.Row.IsIgnoredAllVersions = excludes.Contains(package);
            ApplySnoozeState(mark.Row);
            ReseatInVisible(mark.Row);
        }

        Persist();
        IgnoreMarksChanged?.Invoke();
        ApplyFilter();
        RefreshHeader();
    }

    private void SetExcluded(string key, bool present, ExcludeInfo info)
    {
        if (present)
            _settings.Current.AddExclude(key, info);
        else
            _settings.Current.RemoveExclude(key);
    }

    private static void SetSnooze(IDictionary<string, DateTimeOffset> snoozed, string key, DateTimeOffset? until)
    {
        if (until is { } value)
            snoozed[key] = value;
        else
            snoozed.Remove(key);
    }
}
