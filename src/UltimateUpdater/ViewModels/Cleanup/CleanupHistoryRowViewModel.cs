using System.Globalization;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.ViewModels.Cleanup;

/// <summary>One removed folder of an area: its path as it was shown and the size the run credited.</summary>
public sealed record CleanupHistoryFolderViewModel(string Path, string SizeText);

/// <summary>One area inside a past run, as the expanded detail shows it.</summary>
public sealed class CleanupHistoryAreaViewModel : ObservableObject
{
    private readonly CleanupHistoryArea _area;
    private readonly Func<CleanupHistoryArea, Task<string>>? _restore;
    private readonly Func<CleanupHistoryArea, bool>? _backupExists;
    private bool _backupPresent;
    private bool _isRestoring;
    private string _restoreResult = string.Empty;

    /// <param name="restore">Puts back what the area removed and answers the line to show; null where no restore exists (a test or render setup).</param>
    /// <param name="backupExists">Whether the area's backup is still there; read once here and again after each restore.</param>
    public CleanupHistoryAreaViewModel(
        CleanupHistoryArea area, Func<CleanupHistoryArea, Task<string>>? restore = null,
        Func<CleanupHistoryArea, bool>? backupExists = null)
    {
        _area = area;
        _restore = restore;
        _backupExists = backupExists;
        _backupPresent = HasBackupReference && backupExists?.Invoke(area) == true;
        RestoreCommand = new AsyncRelayCommand(RestoreAsync, () => CanRestore);
        Folders = area.TopRemovedFolders
            .Select(f => new CleanupHistoryFolderViewModel(f.Path, ByteSize.Format(f.Bytes)))
            .ToList();
    }

    /// <summary>The largest folders this area removed, biggest first; empty when none were kept.</summary>
    public IReadOnlyList<CleanupHistoryFolderViewModel> Folders { get; }

    public bool HasFolders => Folders.Count > 0;

    /// <summary>The area removed something that a backup can put back, and this setup can restore it.</summary>
    public bool HasBackupReference => _restore is not null
        && (!string.IsNullOrEmpty(_area.BackupReference)
            || !string.IsNullOrEmpty(_area.QuarantineUser) || !string.IsNullOrEmpty(_area.QuarantineMachine));

    /// <summary>The restore button is shown: a restore exists and its backup is still there.</summary>
    public bool ShowsRestore => HasBackupReference && _backupPresent;

    /// <summary>The restore button shows and works: the backup is still there and no restore is running.</summary>
    public bool CanRestore => HasBackupReference && _backupPresent && !_isRestoring;

    /// <summary>The backup this area could be restored from has been deleted since.</summary>
    public bool BackupMissing => HasBackupReference && !_backupPresent;

    public string RestoreText => LocalizationService.Instance["CleanupRestoreFromHistory"];

    public string RestoreTooltip => LocalizationService.Instance["CleanupRestoreTooltip"];

    public string BackupMissingText => LocalizationService.Instance["CleanupRestoreBackupMissing"];

    /// <summary>What the last restore of this area did, in the language it ran in; empty before one ran.</summary>
    public string RestoreResult
    {
        get => _restoreResult;
        private set
        {
            if (SetProperty(ref _restoreResult, value))
                OnPropertyChanged(nameof(HasRestoreResult));
        }
    }

    public bool HasRestoreResult => _restoreResult.Length > 0;

    public IAsyncRelayCommand RestoreCommand { get; }

    private async Task RestoreAsync()
    {
        if (_restore is null || !CanRestore)
            return;

        _isRestoring = true;
        RestoreCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanRestore));
        try
        {
            var line = await _restore(_area);
            if (line.Length > 0)
                RestoreResult = line;
        }
        finally
        {
            _isRestoring = false;
            _backupPresent = _backupExists?.Invoke(_area) == true;
            RestoreCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(CanRestore));
            OnPropertyChanged(nameof(BackupMissing));
            OnPropertyChanged(nameof(ShowsRestore));
        }
    }

    public string FoldersHeader => LocalizationService.Instance["CleanupHistoryFoldersHeader"];

    /// <summary>The area's name in the current language; the record stores the key. A per-drive defragmentation area also stores its drive display name as a formatting argument (<see cref="CleanupHistoryArea.TitleArguments"/>), so a history row shows the drive instead of a raw "{0}".</summary>
    public string Title => FormatTitle(_area.TitleKey, _area.TitleArguments);

    /// <summary>The name for a key plus its formatting arguments in the current language; shared with the
    /// history pie so both read an area the same way.</summary>
    public static string FormatTitle(string titleKey, IReadOnlyList<string> titleArguments) => titleArguments.Count == 0
        ? LocalizationService.Instance[titleKey]
        : string.Format(
            CultureInfo.CurrentUICulture,
            LocalizationService.Instance[titleKey],
            titleArguments.Cast<object>().ToArray());

    public override string ToString() => Title;

    /// <summary>The stored area, for the copied report.</summary>
    internal CleanupHistoryArea Area => _area;

    /// <summary>The raw resource key, kept alongside <see cref="Title"/> so the history overview can group
    /// areas from different runs by category without re-localizing first.</summary>
    public string TitleKey => _area.TitleKey;

    public long FreedBytes => _area.FreedBytes;

    public string FreedText => ByteSize.Format(_area.FreedBytes);

    public bool HasSkipped => !IsNotDone && _area.SkippedBytes > 0;

    /// <summary>The area was skipped, stopped or failed: the row says why instead of a freed figure, never
    /// "0,0 B".</summary>
    public bool IsNotDone => _area.NotDone;

    /// <summary>False only for an area that was not done and freed nothing; a stopped area that freed part
    /// of its size keeps that figure beside its note.</summary>
    public bool ShowsFreed => !_area.NotDone || _area.FreedBytes > 0;

    /// <summary>Why the area was not done, in the current language. An area with no recorded reason (a
    /// stopped run) reads as the plain word "skipped".</summary>
    public string NoteText => CleanupSkipReason.Format(_area.NoteKey ?? "CleanupStateSkipped", _area.NoteArguments);

    public string SkippedText => CleanupItemViewModel.FormatSkippedShares(
        LocalizationService.Instance["CleanupHistorySkipped"], _area.SkippedBytes, _area.ProtectedBytes);

    /// <summary>An area stores the resource KEY of its name, so its text follows the current language.</summary>
    public void RefreshLocalizedText()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(FreedText));
        OnPropertyChanged(nameof(SkippedText));
        OnPropertyChanged(nameof(NoteText));
        OnPropertyChanged(nameof(FoldersHeader));
        OnPropertyChanged(nameof(RestoreText));
        OnPropertyChanged(nameof(RestoreTooltip));
        OnPropertyChanged(nameof(BackupMissingText));
    }
}

/// <summary>One past cleanup, collapsed to a line and expandable to what every area gave up. A cleanup cannot be undone, so this is the only record of what left the machine; deleting the record does not touch the files it describes.</summary>
public sealed partial class CleanupHistoryRowViewModel : ObservableObject
{
    private readonly CleanupHistoryEntry _entry;
    private readonly Action<CleanupHistoryRowViewModel>? _onDelete;

    /// <param name="onDelete">Null in render and test setups that never use <see cref="DeleteCommand"/>; real callers always pass one.</param>
    /// <param name="restore">Restores one area from its backup; null where there is no restore (the copied report, tests).</param>
    /// <param name="backupExists">Whether an area's backup is still there; goes with <paramref name="restore"/>.</param>
    public CleanupHistoryRowViewModel(
        CleanupHistoryEntry entry, Action<CleanupHistoryRowViewModel>? onDelete = null,
        Func<CleanupHistoryArea, Task<string>>? restore = null, Func<CleanupHistoryArea, bool>? backupExists = null)
    {
        _entry = entry;
        _onDelete = onDelete;
        // The cleaned areas by size, the ones that were not done after them in the order the run listed them.
        Areas = entry.Areas.Where(a => !a.NotDone).OrderByDescending(a => a.FreedBytes)
            .Concat(entry.Areas.Where(a => a.NotDone))
            .Select(a => new CleanupHistoryAreaViewModel(a, restore, backupExists))
            .ToList();
    }

    public IReadOnlyList<CleanupHistoryAreaViewModel> Areas { get; }

    /// <summary>Whether the row shows its areas. Bound two-way to the history window's expander; the view model owns it so the window opened from the cleanup report can start with the newest run open.</summary>
    [ObservableProperty]
    private bool isExpanded;

    /// <summary>What a screen reader says for the row's header toggle: date and freed size.</summary>
    public string AccessibleName => $"{WhenText}, {FreedText}";

    public override string ToString() => AccessibleName;

    /// <summary>The stored run, for the overview's arithmetic.</summary>
    public CleanupHistoryEntry Entry => _entry;

    /// <summary>The identity <see cref="CleanupHistoryService.Remove"/> matches on.</summary>
    public DateTimeOffset Timestamp => _entry.Timestamp;

    /// <summary>What this one run freed, for the history overview's total across every run, the same
    /// figure <see cref="FreedText"/> already formats.</summary>
    public long FreedBytes => _entry.FreedBytes;

    /// <summary>Local time, to the minute. The date follows the chosen UI language's short-date order; the 24h time stays fixed.</summary>
    public string WhenText => FormatWhen(_entry.Timestamp);

    public static string FormatWhen(DateTimeOffset timestamp) => timestamp.LocalDateTime.ToString(
        $"{CultureInfo.CurrentUICulture.DateTimeFormat.ShortDatePattern} HH:mm", CultureInfo.CurrentUICulture);

    public string FreedText =>
        string.Format(LocalizationService.Instance["CleanupHistoryFreed"], ByteSize.Format(_entry.FreedBytes));

    /// <summary>Counts only the areas that were done, the same number the run's own headline reported.</summary>
    public string SummaryText
    {
        get
        {
            var cleaned = _entry.Areas.Count(a => !a.NotDone);
            return string.Format(
                LocalizationService.Instance[cleaned == 1 ? "CleanupHistoryEntrySummaryOne" : "CleanupHistoryEntrySummary"],
                cleaned);
        }
    }

    /// <summary>A run the user stopped freed what it freed and no more, worth saying, not worth shouting.</summary>
    public bool WasStopped => _entry.Stopped;

    public string StoppedText => LocalizationService.Instance["CleanupStateStopped"];

    public string DeleteTooltip => LocalizationService.Instance["CleanupHistoryDeleteEntry"];

    /// <summary>The language changed; this row and its areas read their text from the resources in code.</summary>
    public void RefreshLocalizedText()
    {
        OnPropertyChanged(nameof(WhenText));
        OnPropertyChanged(nameof(FreedText));
        OnPropertyChanged(nameof(SummaryText));
        OnPropertyChanged(nameof(StoppedText));
        OnPropertyChanged(nameof(DeleteTooltip));
        OnPropertyChanged(nameof(CopyTooltip));

        foreach (var area in Areas)
            area.RefreshLocalizedText();
    }

    /// <summary>A small per-row remove without confirmation: losing one line of a bounded 50-entry log is lighter than the "clear everything" button, which does confirm.</summary>
    [RelayCommand]
    private void Delete() => _onDelete?.Invoke(this);
}
