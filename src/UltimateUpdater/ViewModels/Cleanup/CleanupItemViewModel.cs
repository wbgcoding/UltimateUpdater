using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Cleanup.CustomTasks;

namespace UltimateUpdater.ViewModels.Cleanup;

/// <summary>One row in the cleanup dialog: a tick box, what it frees, and how the scan is going.</summary>
public sealed partial class CleanupItemViewModel : ObservableObject
{
    private readonly Action _onSelectionChanged;

    /// <summary>Ticked: what every total, the red confirmation text and the run itself act on. Every card is shown, so what is ticked is exactly what runs.</summary>
    [ObservableProperty]
    private bool isSelected;

    /// <summary>What the scan found. Unticking a detail entry never lowers it; only <see cref="SelectedEntryBytes"/> follows the ticks.</summary>
    [ObservableProperty]
    private long bytes;

    [ObservableProperty]
    private int files;

    private long _unselectedEntryBytes;
    private int _unselectedEntryFiles;

    /// <summary>What a run would clean from this target: <see cref="Bytes"/> without the unticked detail entries, and without the omitted "and N more" items of a recycle-bin drive on which any listed row is unticked or hidden by the search. The leftover and old-Python rows start with every candidate unticked, so there it is the sum of the ticked ones.</summary>
    public long SelectedEntryBytes => IsLeftoverInstalls
        ? LeftoverCandidates.Where(c => c.IsSelected).Sum(c => c.SizeBytes)
        : IsOldPythonVersions
            ? OldPythonVersionCandidates.Where(c => c.IsSelected).Sum(c => c.SizeBytes)
            : Math.Max(0, Bytes - _unselectedEntryBytes - HiddenTickedEntryFigures().Bytes - OmittedHeldBack().Bytes);

    public int SelectedEntryFiles => IsLeftoverInstalls
        ? LeftoverCandidates.Count(c => c.IsSelected)
        : IsOldPythonVersions
            ? OldPythonVersionCandidates.Count(c => c.IsSelected)
            : IsDriverCleanup
                ? DriverDeviceCandidates.Count(c => c.IsSelected) + DriverPackageCandidates.Count(c => c.IsSelected)
                : Math.Max(0, Files - _unselectedEntryFiles - HiddenTickedEntryFigures().Files - OmittedHeldBack().Files);

    private readonly Action<string>? _onPermanentlyExcludePath;

    /// <summary>Only passed for the recycle bin row: persists the new value and re-measures that row. Set on the backing field, so wiring the initial value during construction does not save or rescan.</summary>
    private readonly Action<int>? _onRecycleBinMinAgeDaysChanged;

    /// <summary>The window's "rescan just this row" command, run by the card's right-click menu with this row as parameter. Null on a row built without a window, whose entry stays disabled.</summary>
    public System.Windows.Input.ICommand? RescanCommand { get; internal set; }

    public string RescanHeader => LocalizationService.Instance["CleanupRescanMenu"];

    public CleanupItemViewModel(
        CleanupTarget target, Action onSelectionChanged, Action<string>? onPermanentlyExcludePath = null,
        int initialRecycleBinMinAgeDays = 0, Action<int>? onRecycleBinMinAgeDaysChanged = null)
    {
        Target = target;
        NotAutomatic = IsManualOnly(target);
        isSelected = target.DefaultEnabled;
        showsElevationHint = target.NeedsElevation && target.Kind != CleanupKind.CustomTask;
        _onSelectionChanged = onSelectionChanged;
        _onPermanentlyExcludePath = onPermanentlyExcludePath;
        recycleBinMinAgeDays = initialRecycleBinMinAgeDays;
        _lastPositiveRecycleBinMinAgeDays = initialRecycleBinMinAgeDays > 0 ? initialRecycleBinMinAgeDays : 30;
        _onRecycleBinMinAgeDaysChanged = onRecycleBinMinAgeDaysChanged;
        EntriesView = (ListCollectionView)CollectionViewSource.GetDefaultView(Entries);
    }

    /// <summary>Pass-through so <see cref="CleanupEntryViewModel"/> never needs to know about settings.</summary>
    private void OnEntryPermanentlyExcluded(CleanupEntryViewModel entry) => _onPermanentlyExcludePath?.Invoke(entry.Model.Path);

    public CleanupTarget Target { get; private set; }

    /// <summary>True for an area automatic cleanups never touch (the headless rule), computed once: the rule reads only facts that do not change for a row. A custom task is not marked: it runs on its own schedule, so "manual only" would be wrong for it.</summary>
    public bool NotAutomatic { get; }

    internal static bool IsManualOnly(CleanupTarget target) =>
        target.Kind != CleanupKind.CustomTask && !CleanupHeadlessRules.AllowsUnattended(target);

    /// <summary>The detail line under a ticked manual-only row: this tick counts for a run you start yourself only.</summary>
    public bool ShowsNotAutomaticDetail => NotAutomatic && IsSelected;

    public string NotAutomaticTooltip => LocalizationService.Instance["CleanupNotAutomaticTooltip"];

    public string NotAutomaticDetail => LocalizationService.Instance["CleanupNotAutomaticDetail"];

    /// <summary>A key lookup for ordinary targets; formatted with the target's own arguments for the per-drive defragmentation rows (drive letter, volume label), so several rows of the same kind stay readable.</summary>
    public string Title => Target.TitleArguments.Count == 0
        ? LocalizationService.Instance[Target.TitleKey]
        : string.Format(
            System.Globalization.CultureInfo.CurrentUICulture,
            LocalizationService.Instance[Target.TitleKey],
            Target.TitleArguments.Cast<object>().ToArray());

    /// <summary>What the row's own title line reads. A browser data row sits under its browser's tile, which already names the browser, so it shows only the kind ("Cookies"); every other row reads as <see cref="Title"/>. The full <see cref="Title"/> stays the name in the confirmation, the history and the search.</summary>
    public string RowTitle => Target.Browser is { } browser
        ? LocalizationService.Instance[BrowserRowTitleKey(browser.Kind)]
        : Title;

    /// <summary>The short title key of a browser data kind, spelled out so every key stays findable in the source.</summary>
    internal static string BrowserRowTitleKey(BrowserDataKind kind) => kind switch
    {
        BrowserDataKind.Cache => "CleanupBrowserRowCache",
        BrowserDataKind.WebsiteCache => "CleanupBrowserRowWebsiteCache",
        BrowserDataKind.History => "CleanupBrowserRowHistory",
        BrowserDataKind.Downloads => "CleanupBrowserRowDownloads",
        BrowserDataKind.Cookies => "CleanupBrowserRowCookies",
        BrowserDataKind.Sessions => "CleanupBrowserRowSessions",
        BrowserDataKind.FormData => "CleanupBrowserRowFormData",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    public override string ToString() => Title;

    /// <summary>A key lookup for ordinary targets. A drive row resolves each of <see cref="CleanupTarget.DescriptionWordKeys"/>, appends its byte size as the last argument and formats <see cref="CleanupTarget.DescriptionKey"/> with those. The recycle bin row names the age limit in force, so its text follows the setting.</summary>
    public string Description => Target.Kind == CleanupKind.CustomTask && Target.CustomTask is { } customTask
        ? CustomTaskText.Summary(customTask)
        : Target.Kind == CleanupKind.RecycleBin
        ? string.Format(
            System.Globalization.CultureInfo.CurrentUICulture,
            LocalizationService.Instance[Target.DescriptionKey],
            RecycleBinMinAgeDays > 0 ? RecycleBinMinAgeDays : _lastPositiveRecycleBinMinAgeDays)
        : Target.DescriptionWordKeys.Count == 0
        ? LocalizationService.Instance[Target.DescriptionKey]
        : string.Format(
            System.Globalization.CultureInfo.CurrentUICulture,
            LocalizationService.Instance[Target.DescriptionKey],
            Target.DescriptionWordKeys
                .Select(key => (object)LocalizationService.Instance[key])
                .Append((object)ByteSize.Format(Target.DescriptionBytes ?? 0))
                .ToArray());

    /// <summary>The one line a row shows under its title: the key word first, short enough for one line. The full <see cref="Description"/> sits in the title's tooltip. A row without a short text (a custom task, the recycle bin whose line names its age limit, a drive row) shows its <see cref="Description"/>, which is short already.</summary>
    public string DescriptionShort
    {
        get
        {
            if (Target.Kind is CleanupKind.CustomTask or CleanupKind.RecycleBin || Target.DescriptionWordKeys.Count > 0)
                return Description;

            var shortKey = ShortDescriptionKey(Target.DescriptionKey);
            var text = LocalizationService.Instance[shortKey];
            return text == shortKey ? Description : text;
        }
    }

    /// <summary>The key of the short line that belongs to a row's description key, spelled by one rule so every pair stays findable.</summary>
    internal static string ShortDescriptionKey(string descriptionKey) => descriptionKey + "Short";

    /// <summary>What happens afterwards: shown on the risk dot's tooltip rather than as an always-visible line, so a resting list stays quiet.</summary>
    public string ConsequenceText => LocalizationService.Instance[Target.ConsequenceKey];

    /// <summary>The consequence sentence appears under the description only while a Considered or Risky row is
    /// ticked, so a resting list stays quiet and a Safe row never carries a warning.</summary>
    public bool ShowsConsequenceLine =>
        IsSelected && Target.RiskLevel != CleanupRiskLevel.Safe && !string.IsNullOrWhiteSpace(ConsequenceText);

    /// <summary>A long step is ticked while the PC runs on its battery alone: one cautious line under the row. Read on each tick, so plugging in and ticking again clears it.</summary>
    public bool ShowsBatteryHint =>
        IsSelected && CleanupPowerCheck.IsLongStep(Target) && CleanupPowerCheck.IsOnBatteryOnly();

    public string BatteryHintText => LocalizationService.Instance["CleanupBatteryRowHint"];

    public string RiskLevelText => LocalizationService.Instance[RiskLevelKey(Target.RiskLevel)];

    public string RiskTooltip => BuildRiskTooltip(Target.RiskLevel, ConsequenceText);

    internal static string RiskTooltipKey(CleanupRiskLevel level) => level switch
    {
        CleanupRiskLevel.Safe => "CleanupRiskSafeTooltip",
        CleanupRiskLevel.Considered => "CleanupRiskConsideredTooltip",
        _ => "CleanupRiskRiskyTooltip",
    };

    /// <summary>
    /// The dot's tooltip: what the level means, and for anything above Safe a blank line and what this
    /// area does on top of that. A Safe area adds nothing, so its tooltip is the level text alone.
    /// </summary>
    internal static string BuildRiskTooltip(CleanupRiskLevel level, string consequence)
    {
        var levelText = LocalizationService.Instance[RiskTooltipKey(level)];
        if (level == CleanupRiskLevel.Safe || string.IsNullOrWhiteSpace(consequence))
            return levelText;

        return levelText + "\n\n" + string.Format(LocalizationService.Instance["CleanupRiskTooltipArea"], consequence);
    }

    /// <summary>The worst level among the ticked detail rows, Safe when none is. Kept as a value because the dot bindings read it on every selection change.</summary>
    private CleanupRiskLevel _selectedEntryRisk = CleanupRiskLevel.Safe;

    /// <summary>The worst level this row puts into a run: its own plus its ticked detail rows', only while the row itself is ticked. Feeds the category header's dot.</summary>
    public CleanupRiskLevel SelectedRiskLevel =>
        IsSelected ? (CleanupRiskLevel)Math.Max((int)Target.RiskLevel, (int)_selectedEntryRisk) : CleanupRiskLevel.Safe;

    /// <summary>The worst level among the ticked detail rows, shown on the expander's header; live only while the row is ticked.</summary>
    public CleanupRiskLevel SelectedEntryRiskLevel => IsSelected ? _selectedEntryRisk : CleanupRiskLevel.Safe;

    /// <summary>Shown only above Safe: a green dot would claim a safety the ticks do not prove.</summary>
    public bool ShowsSelectedEntryRisk => SelectedEntryRiskLevel > CleanupRiskLevel.Safe;

    public string SelectedEntryRiskHint => SelectedRiskHint(SelectedEntryRiskLevel);

    /// <summary>"At least one selected entry has level X", the dot's tooltip and automation name.</summary>
    internal static string SelectedRiskHint(CleanupRiskLevel level) => string.Format(
        LocalizationService.Instance["CleanupSelectedRiskHint"],
        LocalizationService.Instance[RiskLevelKey(level)]);

    private void RefreshSelectedEntryRisk()
    {
        var worst = CleanupRiskLevel.Safe;
        foreach (var entry in Entries)
        {
            if (!entry.IsSelected || entry.RiskLevel <= worst)
                continue;

            worst = entry.RiskLevel;
            if (worst == CleanupRiskLevel.Risky)
                break;
        }

        _selectedEntryRisk = worst;
        RaiseSelectedRisk();
    }

    private void RaiseSelectedRisk()
    {
        OnPropertyChanged(nameof(SelectedEntryRiskLevel));
        OnPropertyChanged(nameof(ShowsSelectedEntryRisk));
        OnPropertyChanged(nameof(SelectedEntryRiskHint));
        OnPropertyChanged(nameof(SelectedRiskLevel));
    }

    /// <summary>Shared with <see cref="CleanupEntryViewModel"/>'s risk dot so a level reads as the same word everywhere.</summary>
    internal static string RiskLevelKey(CleanupRiskLevel level) => level switch
    {
        CleanupRiskLevel.Safe => "CleanupRiskSafe",
        CleanupRiskLevel.Considered => "CleanupRiskConsidered",
        _ => "CleanupRiskRisky",
    };

    /// <summary>Registry rows have no meaningful byte size; they show how many broken entries were found.</summary>
    public bool IsRegistryCleanup => Target.Kind == CleanupKind.RegistryCleanup;

    /// <summary>The one row that carries the age-filter sub-row.</summary>
    public bool IsRecycleBin => Target.Kind == CleanupKind.RecycleBin;

    /// <summary>The one card that carries the component store analysis (figures below the description, measuring dots in the size cell).</summary>
    public bool IsComponentCleanup => Target.Id == "component-cleanup";

    /// <summary>The window's view model, set only on the component cleanup card; the analysis state lives there, not on the row.</summary>
    public CleanupViewModel? ComponentStoreHost
    {
        get => _componentStoreHost;
        set
        {
            if (ReferenceEquals(_componentStoreHost, value))
                return;

            if (_componentStoreHost is not null)
                _componentStoreHost.PropertyChanged -= OnComponentStoreHostPropertyChanged;

            _componentStoreHost = value;
            if (value is not null)
                value.PropertyChanged += OnComponentStoreHostPropertyChanged;

            RaiseAnalyzingChanged();
        }
    }

    private CleanupViewModel? _componentStoreHost;

    /// <summary>The analysis is running: the size cell shows the measuring dots. Always false on other rows.</summary>
    public bool IsAnalyzingComponentStore => IsComponentCleanup && ComponentStoreHost?.IsAnalyzingComponentStore == true;

    private void OnComponentStoreHostPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CleanupViewModel.IsAnalyzingComponentStore))
            RaiseAnalyzingChanged();
    }

    private void RaiseAnalyzingChanged()
    {
        OnPropertyChanged(nameof(IsAnalyzingComponentStore));
        RaiseSizeCell();
    }

    /// <summary>What the size cell shows follows the scan, wait, size and analysis state together.</summary>
    private void RaiseSizeCell()
    {
        OnPropertyChanged(nameof(ShowsSize));
        OnPropertyChanged(nameof(ShowsNothingFound));
        OnPropertyChanged(nameof(HasSizeCell));
    }

    /// <summary>The "nothing found" hints of the candidate lists appear only once no scan or wait is going.</summary>
    private void RaiseEmptyListHints()
    {
        OnPropertyChanged(nameof(ShowsNoLeftoversFound));
        OnPropertyChanged(nameof(ShowsNoDriverFindings));
        OnPropertyChanged(nameof(ShowsNoOldPythonVersionsFound));
    }

    public string RecycleAgeLabelText => LocalizationService.Instance["CleanupRecycleAgeLabel"];

    public string RecycleAgeDaysText => LocalizationService.Instance["CleanupRecycleAgeDays"];

    /// <summary>Only items deleted at least this many days ago are listed and later removed; 0 means every age. Persisted through <see cref="_onRecycleBinMinAgeDaysChanged"/>.</summary>
    [ObservableProperty]
    private int recycleBinMinAgeDays;

    /// <summary>The last positive value, so unchecking and re-checking the sub-row restores the number that was there instead of the default.</summary>
    private int _lastPositiveRecycleBinMinAgeDays = 30;

    /// <summary>The checkbox half of the sub-row: on exactly when <see cref="RecycleBinMinAgeDays"/> is above zero.</summary>
    public bool RecycleBinAgeFilterEnabled
    {
        get => RecycleBinMinAgeDays > 0;
        set
        {
            if (value == RecycleBinAgeFilterEnabled)
                return;

            if (value)
            {
                RecycleBinMinAgeDays = _lastPositiveRecycleBinMinAgeDays;
            }
            else
            {
                if (RecycleBinMinAgeDays > 0)
                    _lastPositiveRecycleBinMinAgeDays = RecycleBinMinAgeDays;

                RecycleBinMinAgeDays = 0;
            }
        }
    }

    partial void OnRecycleBinMinAgeDaysChanged(int value)
    {
        if (value > 0)
            _lastPositiveRecycleBinMinAgeDays = value;

        OnPropertyChanged(nameof(RecycleBinAgeFilterEnabled));
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(DescriptionShort));
        _onRecycleBinMinAgeDaysChanged?.Invoke(value);
    }

    public string SizeText => IsRegistryCleanup
        ? string.Format(LocalizationService.Instance[Files == 1 ? "CleanupRegistryEntryCountOne" : "CleanupRegistryEntryCount"], Files)
        : ByteSize.Format(Bytes);

    /// <summary>The size cell while choosing: "ticked / found"; an unticked row reads "0 B / found". A registry row keeps its plain count.</summary>
    public string ChosenSizeText => IsRegistryCleanup
        ? SizeText
        : $"{ByteSize.Format(IsSelected ? SelectedEntryBytes : 0)} / {ByteSize.Format(Bytes)}";

    /// <summary>"Nothing found", said quietly: a blank cell would read as "not measured".</summary>
    public string NothingText => LocalizationService.Instance["CleanupNothingToClean"];

    /// <summary>A real figure, once there is one, and not while the waiting ring has the cell.</summary>
    public bool ShowsSize => !HasUnknownSize && !IsScanning && !IsWaiting && !IsAnalyzingComponentStore && (IsRegistryCleanup ? Files > 0 : Bytes > 0);

    /// <summary>Not on the driver and old Python rows: they list candidates without a byte total and say "nothing found" in their own list.</summary>
    public bool ShowsNothingFound => !HasUnknownSize && !IsScanning && !IsWaiting && !IsAnalyzingComponentStore && !IsDriverCleanup && !IsOldPythonVersions && !IsAdminUnmeasured
        && (IsRegistryCleanup ? Files <= 0 : Bytes <= 0);

    /// <summary>Whether the size column has anything to show: a figure, "nothing found", the measuring dots or the wait spinner. Otherwise the column collapses so its MinWidth is not reserved as an empty box.</summary>
    public bool HasSizeCell => ShowsSize || ShowsNothingFound || ShowsAdminUnmeasured || IsScanning || IsWaiting || IsAnalyzingComponentStore;

    /// <summary>Targets that cannot report a size in advance: a repair pass deletes nothing, and Disk Cleanup decides for itself what it removes, so it only has a size once at least one of its parts (a handler with a known folder) was measured. The previous-Windows row measures its own folders, so it always has a figure (or says nothing found). Their cell stays empty.</summary>
    public bool HasUnknownSize => Target.Kind is CleanupKind.SystemRepair or CleanupKind.Defragmentation or CleanupKind.HibernationInfo
        || (Target.Kind == CleanupKind.DiskCleanup && !Target.RunsPreviousInstallations && !HasEntries)
        || SizeUnknownByScan;

    /// <summary>True when the last measure found work but could not size it (older restore points beside other shadow copies): the size cell stays empty instead of showing a guess.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnknownSize))]
    private bool sizeUnknownByScan;

    partial void OnSizeUnknownByScanChanged(bool value) => RaiseSizeCell();

    /// <summary>Marks the target as needing admin, which explains why some of it may be skipped.</summary>
    /// <summary>A custom task that wants administrator rights is not one of these: it runs through a helper of its own, so the shared helper, its measuring and its hints never take it.</summary>
    public bool NeedsElevation => Target.NeedsElevation && Target.Kind != CleanupKind.CustomTask;

    /// <summary>True only while this target needs admin and the run does not have it; with the elevated helper running there is nothing to warn about.</summary>
    [ObservableProperty]
    private bool showsElevationHint;

    partial void OnShowsElevationHintChanged(bool value) => OnPropertyChanged(nameof(ShowsElevationCapsule));

    public string ElevationHint => LocalizationService.Instance["CleanupNeedsAdmin"];

    /// <summary>Said once, on the capsule itself: without admin this area is measured and cleaned only in part.</summary>
    public string ElevationTooltip => LocalizationService.Instance["CleanupAdminMissing"];

    /// <summary>Same empty-capsule guard as <see cref="ShowsRunState"/>: the capsule's visibility checks the text too.</summary>
    public bool ShowsElevationCapsule => ShowsElevationHint && !string.IsNullOrEmpty(ElevationHint);

    /// <summary>The language changed; every text here is read from the resources in code, not through a binding.</summary>
    public void RefreshLocalizedText()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(RowTitle));
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(DescriptionShort));
        OnPropertyChanged(nameof(ConsequenceText));
        OnPropertyChanged(nameof(ShowsConsequenceLine));
        OnPropertyChanged(nameof(NotAutomaticTooltip));
        OnPropertyChanged(nameof(NotAutomaticDetail));
        OnPropertyChanged(nameof(BatteryHintText));
        OnPropertyChanged(nameof(LastDurationText));
        OnPropertyChanged(nameof(DefragLastRunText));
        OnPropertyChanged(nameof(DefragNotNeededText));
        OnPropertyChanged(nameof(RiskLevelText));
        OnPropertyChanged(nameof(RiskTooltip));
        OnPropertyChanged(nameof(SelectedEntryRiskHint));
        OnPropertyChanged(nameof(RescanHeader));
        OnPropertyChanged(nameof(NothingText));
        RefreshHibernationText();
        OnPropertyChanged(nameof(ElevationHint));
        OnPropertyChanged(nameof(ElevationTooltip));
        OnPropertyChanged(nameof(ShowsElevationCapsule));
        OnPropertyChanged(nameof(RunStateText));
        OnPropertyChanged(nameof(ShowsRunState));
        OnPropertyChanged(nameof(SkippedText));
        OnPropertyChanged(nameof(SizeText));
        OnPropertyChanged(nameof(ChosenSizeText));
        OnPropertyChanged(nameof(LeftoverWarningText));
        OnPropertyChanged(nameof(DriverGroupDisconnectedText));
        OnPropertyChanged(nameof(DriverGroupOldPackagesText));
        OnPropertyChanged(nameof(DetailsHeaderText));
        OnPropertyChanged(nameof(OmittedEntriesText));
        OnPropertyChanged(nameof(SelectAllEntriesText));
        OnPropertyChanged(nameof(AdvancedHeaderText));
        OnPropertyChanged(nameof(RecycleAgeLabelText));
        OnPropertyChanged(nameof(RecycleAgeDaysText));
        RefreshMinAgeText();
        RefreshAdminMeasureText();
        RefreshCustomTaskText();

        // The note of a skipped target was resolved when the run ended: say it again in the new language.
        if (RunState == CleanupTargetState.Skipped && SkipReason is { } reason && !IsCleaning)
            DetailText = reason.Text;

        foreach (var candidate in LeftoverCandidates)
            candidate.RefreshLocalizedText();

        foreach (var device in DriverDeviceCandidates)
            device.RefreshLocalizedText();

        foreach (var package in DriverPackageCandidates)
            package.RefreshLocalizedText();

        foreach (var version in OldPythonVersionCandidates)
            version.RefreshLocalizedText();

        foreach (var entry in Entries)
            entry.RefreshLocalizedText();

        // Regroups from the current DriveLabel: a PropertyGroupDescription does not move an item to a new group on its own PropertyChanged, so a stale group name would survive a language switch.
        ApplyGrouping();

        // Built as text, not read through a binding, so it must be rebuilt.
        ApplyDriveNotes();
    }

    partial void OnIsSelectedChanged(bool value)
    {
        // The hibernation info row can never be ticked, whoever asks (a saved profile, select all, a group toggle).
        if (value && IsHibernationInfo)
        {
            IsSelected = false;
            return;
        }

        OnPropertyChanged(nameof(ChosenSizeText));
        OnPropertyChanged(nameof(ShowsConsequenceLine));
        OnPropertyChanged(nameof(ShowsNotAutomaticDetail));
        OnPropertyChanged(nameof(ShowsBatteryHint));
        RaiseSelectedRisk();
        _onSelectionChanged();
    }

    partial void OnBytesChanged(long value)
    {
        RaiseSelectedEntryFigures();
        OnPropertyChanged(nameof(SizeText));
        RaiseSizeCell();
    }

    /// <summary>Only matters for a registry row, but cheap to raise unconditionally.</summary>
    partial void OnFilesChanged(int value)
    {
        RaiseSelectedEntryFigures();
        OnPropertyChanged(nameof(SizeText));
        RaiseSizeCell();
    }

    partial void OnIsScanningChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowsHibernationPanel));
        OnPropertyChanged(nameof(ShowsAdminUnmeasured));
        RaiseSizeCell();
        RaiseEmptyListHints();
    }

    partial void OnIsWaitingChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowsAdminUnmeasured));
        RaiseSizeCell();
        RaiseEmptyListHints();
    }
}
