using System.Globalization;
using System.IO.Compression;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Services.Cleanup.CustomTasks;
using UltimateUpdater.Services.Formatting;

namespace UltimateUpdater.ViewModels.Cleanup;

/// <summary>A value of a drop-down together with the words shown for it.</summary>
public sealed record CustomTaskChoice<T>(T Value, string Label)
{
    public override string ToString() => Label;
}

public enum CustomTaskSizeUnit { KB, MB, GB }

/// <summary>
/// The editor behind one custom cleanup task: every field, the live check of the folders (debounced, off the UI
/// thread), the test run that only measures, and the save into the task store. Nothing here touches a file; the
/// store's own check at save time is the authority, the live check only shows its answer early.
/// </summary>
public sealed partial class CustomCleanupTaskEditorViewModel : ObservableObject, IDisposable
{
    private const long OneKilobyte = 1024;
    private static readonly TimeSpan DefaultDebounce = TimeSpan.FromMilliseconds(300);

    private readonly CustomCleanupTaskStore _store;
    private readonly Guid _id;
    private readonly DateTimeOffset _createdAt;
    private readonly ICustomPathProbe? _probe;
    private readonly Func<CustomCleanupTask, CancellationToken, Task<CustomTaskRunResult>> _measure;
    private readonly DispatcherTimer? _debounce;
    private CancellationTokenSource? _testCancellation;
    private int _generation;
    private bool _loading;

    public CustomCleanupTaskEditorViewModel(CustomCleanupTask? task, CustomCleanupTaskStore store, LoggingService logging)
        : this(task, store, probe: null, measure: null, DefaultDebounce, logging)
    {
    }

    /// <param name="probe">Replaces the real file system view of the folder check; null reads the real one.</param>
    /// <param name="measure">Replaces the test run; null measures with the real executor.</param>
    /// <param name="debounce">Wait after the last edit before the folders are checked; zero checks only when asked.</param>
    internal CustomCleanupTaskEditorViewModel(
        CustomCleanupTask? task,
        CustomCleanupTaskStore store,
        ICustomPathProbe? probe,
        Func<CustomCleanupTask, CancellationToken, Task<CustomTaskRunResult>>? measure,
        TimeSpan debounce,
        LoggingService? logging = null)
    {
        _store = store;
        _probe = probe;
        _measure = measure ?? ((candidate, token) => new CustomCleanupExecutor(logging ?? new LoggingService()).MeasureAsync(candidate, token));
        IsNew = task is null;

        var loc = LocalizationService.Instance;
        AgeUnits =
        [
            new(CustomTaskAgeUnit.Minutes, loc["CustomTaskUnitMinutes"]),
            new(CustomTaskAgeUnit.Hours, loc["CustomTaskUnitHours"]),
            new(CustomTaskAgeUnit.Days, loc["CustomTaskUnitDays"]),
        ];
        SizeUnits = [new(CustomTaskSizeUnit.KB, "KB"), new(CustomTaskSizeUnit.MB, "MB"), new(CustomTaskSizeUnit.GB, "GB")];
        ZipModes =
        [
            new(CustomTaskZipMode.None, loc["CustomTaskZipNone"]),
            new(CustomTaskZipMode.PerFile, loc["CustomTaskZipPerFile"]),
            new(CustomTaskZipMode.OneArchive, loc["CustomTaskZipOne"]),
        ];
        Levels =
        [
            new(CompressionLevel.Fastest, loc["CustomTaskLevelFastest"]),
            new(CompressionLevel.Optimal, loc["CustomTaskLevelOptimal"]),
            new(CompressionLevel.SmallestSize, loc["CustomTaskLevelSmallest"]),
        ];

        var source = task ?? new CustomCleanupTask { Action = CustomTaskAction.RecycleBin, Filter = CustomTaskFilterKind.OlderThan, AgeValue = 30 };
        _id = source.Id;
        _createdAt = source.CreatedAt;
        _loading = true;
        Load(source);
        _loading = false;

        if (debounce > TimeSpan.Zero && Dispatcher.CurrentDispatcher is { } dispatcher)
        {
            _debounce = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = debounce };
            _debounce.Tick += (_, _) =>
            {
                _debounce.Stop();
                _ = ValidateAsync();
            };
        }

        // Opening the editor on a saved task shows its verdict at once; a new, empty one has nothing to say yet.
        if (!IsNew)
            ScheduleValidation();
    }

    public LocalizationService Loc => LocalizationService.Instance;

    public bool IsNew { get; }

    public string WindowTitle => Loc[IsNew ? "CustomTaskWindowTitleNew" : "CustomTaskWindowTitleEdit"];

    public IReadOnlyList<CustomTaskChoice<CustomTaskAgeUnit>> AgeUnits { get; }

    public IReadOnlyList<CustomTaskChoice<CustomTaskSizeUnit>> SizeUnits { get; }

    public IReadOnlyList<CustomTaskChoice<CustomTaskZipMode>> ZipModes { get; }

    public IReadOnlyList<CustomTaskChoice<CompressionLevel>> Levels { get; }

    /// <summary>Raised after a successful save: the window closes itself.</summary>
    public event EventHandler? Saved;

    [ObservableProperty]
    private string name = string.Empty;

    [ObservableProperty]
    private string folder = string.Empty;

    [ObservableProperty]
    private bool includeSubfolders = true;

    [ObservableProperty]
    private CustomTaskFilterKind filter;

    /// <summary>What a new task starts with: files older than 30 days, or bigger than 100 MB once those filters are picked.</summary>
    private const int DefaultAge = 30;

    private const int DefaultSize = 100;

    [ObservableProperty]
    private string ageText = DefaultAge.ToString(System.Globalization.CultureInfo.InvariantCulture);

    [ObservableProperty]
    private CustomTaskAgeUnit ageUnit = CustomTaskAgeUnit.Days;

    [ObservableProperty]
    private string namePatterns = string.Empty;

    [ObservableProperty]
    private string sizeText = DefaultSize.ToString(System.Globalization.CultureInfo.InvariantCulture);

    [ObservableProperty]
    private CustomTaskSizeUnit sizeUnit = CustomTaskSizeUnit.MB;

    [ObservableProperty]
    private CustomTaskAction action;

    [ObservableProperty]
    private string destination = string.Empty;

    [ObservableProperty]
    private CustomTaskZipMode zip;

    [ObservableProperty]
    private CompressionLevel level = CompressionLevel.Optimal;

    [ObservableProperty]
    private string namePattern = "{name}-{dd}-{MM}-{yyyy}";

    [ObservableProperty]
    private bool removeEmptySubfolders;

    [ObservableProperty]
    private bool runElevated;

    [ObservableProperty]
    private string? sourceReason;

    [ObservableProperty]
    private string? destinationReason;

    [ObservableProperty]
    private string? saveReason;

    [ObservableProperty]
    private string? testText;

    [ObservableProperty]
    private bool isTesting;

    /// <summary>True from an edit until the check of the folders that followed it has answered: Save waits for it.</summary>
    [ObservableProperty]
    private bool isValidating;

    // The radio buttons of "which files" and "what happens": one value each, a wrapper per button.
    public bool IsFilterAll { get => Filter == CustomTaskFilterKind.All; set { if (value) Filter = CustomTaskFilterKind.All; } }
    public bool IsFilterOlder { get => Filter == CustomTaskFilterKind.OlderThan; set { if (value) Filter = CustomTaskFilterKind.OlderThan; } }
    public bool IsFilterPattern { get => Filter == CustomTaskFilterKind.NamePattern; set { if (value) Filter = CustomTaskFilterKind.NamePattern; } }
    public bool IsFilterLarger { get => Filter == CustomTaskFilterKind.LargerThan; set { if (value) Filter = CustomTaskFilterKind.LargerThan; } }
    public bool IsFilterSmaller { get => Filter == CustomTaskFilterKind.SmallerThan; set { if (value) Filter = CustomTaskFilterKind.SmallerThan; } }
    public bool IsActionDelete { get => Action == CustomTaskAction.Delete; set { if (value) Action = CustomTaskAction.Delete; } }
    public bool IsActionRecycle { get => Action == CustomTaskAction.RecycleBin; set { if (value) Action = CustomTaskAction.RecycleBin; } }
    public bool IsActionMove { get => Action == CustomTaskAction.Move; set { if (value) Action = CustomTaskAction.Move; } }

    public bool IsSizeFilter => Filter is CustomTaskFilterKind.LargerThan or CustomTaskFilterKind.SmallerThan;

    /// <summary>The recycle bin is only the user's own: an administrator run would fill the administrator's bin (and the store refuses it).</summary>
    public bool RecycleAvailable => !RunElevated;

    public bool IsMove => Action == CustomTaskAction.Move;

    public bool Zips => IsMove && Zip != CustomTaskZipMode.None;

    /// <summary>The name pattern only applies to what is zipped; a plain move keeps the file names.</summary>
    public bool NamesAnArchive => Zips;

    public string PatternPreview => string.Format(CultureInfo.CurrentCulture, Loc["CustomTaskPatternPreview"], RenderPatternExample());

    public string PatternTokensText => Loc["CustomTaskPatternTokens"];

    public string? ValidationReason => SourceReason ?? DestinationReason ?? ActionReason;

    /// <summary>The one combination the folder check does not judge by itself: administrator rights with the recycle bin.</summary>
    public string? ActionReason => RunElevated && Action == CustomTaskAction.RecycleBin ? Loc["CustomTaskElevatedNoRecycle"] : null;

    /// <summary>Everything a task needs is filled in (the folders' verdicts are separate).</summary>
    public bool IsComplete => BuildTask() is not null;

    public bool CanSave => IsComplete && !IsValidating && !IsTesting && SourceReason is null && DestinationReason is null && ActionReason is null;

    public bool CanTest => IsComplete && !IsTesting && SourceReason is null && ActionReason is null;

    private void Load(CustomCleanupTask task)
    {
        Name = task.Name ?? string.Empty;
        Folder = task.SourceFolder ?? string.Empty;
        IncludeSubfolders = task.IncludeSubfolders;
        Filter = task.Filter;
        AgeText = (task.AgeValue > 0 ? task.AgeValue : 30).ToString(CultureInfo.CurrentCulture);
        AgeUnit = task.AgeUnit;
        NamePatterns = task.NamePatterns ?? string.Empty;
        (SizeText, SizeUnit) = SplitSize(task.SizeBytes);
        Action = task.Action;
        Destination = task.DestinationFolder ?? string.Empty;
        Zip = task.Zip;
        Level = task.CompressionLevel;
        NamePattern = string.IsNullOrEmpty(task.NamePattern) ? NamePattern : task.NamePattern;
        RemoveEmptySubfolders = task.RemoveEmptySubfolders;
        RunElevated = task.RunElevated;
    }

    /// <summary>The biggest unit that divides the size evenly, so a saved "2 GB" reopens as "2 GB" and not as "2048 MB".</summary>
    private static (string Text, CustomTaskSizeUnit Unit) SplitSize(long bytes)
    {
        if (bytes <= 0)
            return ("100", CustomTaskSizeUnit.MB);

        var gigabyte = OneKilobyte * OneKilobyte * OneKilobyte;
        if (bytes % gigabyte == 0)
            return ((bytes / gigabyte).ToString(CultureInfo.CurrentCulture), CustomTaskSizeUnit.GB);

        var megabyte = OneKilobyte * OneKilobyte;
        if (bytes % megabyte == 0)
            return ((bytes / megabyte).ToString(CultureInfo.CurrentCulture), CustomTaskSizeUnit.MB);

        return (((bytes + OneKilobyte - 1) / OneKilobyte).ToString(CultureInfo.CurrentCulture), CustomTaskSizeUnit.KB);
    }

    private static long UnitBytes(CustomTaskSizeUnit unit) => unit switch
    {
        CustomTaskSizeUnit.GB => OneKilobyte * OneKilobyte * OneKilobyte,
        CustomTaskSizeUnit.MB => OneKilobyte * OneKilobyte,
        _ => OneKilobyte,
    };

    private static bool TryNumber(string? text, out int value) =>
        int.TryParse(text?.Trim(), NumberStyles.None, CultureInfo.CurrentCulture, out value) && value is > 0 and <= 100000;

    /// <summary>The task as the fields describe it, or null while a needed field is empty or not a number.</summary>
    internal CustomCleanupTask? BuildTask()
    {
        if (string.IsNullOrWhiteSpace(Name) || string.IsNullOrWhiteSpace(Folder))
            return null;
        if (Action == CustomTaskAction.Move && string.IsNullOrWhiteSpace(Destination))
            return null;

        var task = new CustomCleanupTask
        {
            Id = _id,
            CreatedAt = _createdAt,
            Name = Name.Trim(),
            SourceFolder = Folder.Trim(),
            IncludeSubfolders = IncludeSubfolders,
            Filter = Filter,
            Action = Action,
            RemoveEmptySubfolders = RemoveEmptySubfolders,
            RunElevated = RunElevated,
        };

        switch (Filter)
        {
            case CustomTaskFilterKind.OlderThan:
                if (!TryNumber(AgeText, out var age))
                    return null;
                task.AgeValue = age;
                task.AgeUnit = AgeUnit;
                break;
            case CustomTaskFilterKind.NamePattern:
                if (string.IsNullOrWhiteSpace(NamePatterns))
                    return null;
                task.NamePatterns = NamePatterns.Trim();
                break;
            case CustomTaskFilterKind.LargerThan or CustomTaskFilterKind.SmallerThan:
                if (!TryNumber(SizeText, out var size))
                    return null;
                task.SizeBytes = size * UnitBytes(SizeUnit);
                break;
        }

        if (Action == CustomTaskAction.Move)
        {
            task.DestinationFolder = Destination.Trim();
            task.Zip = Zip;
            task.CompressionLevel = Level;
            if (Zip != CustomTaskZipMode.None)
            {
                if (string.IsNullOrWhiteSpace(NamePattern))
                    return null;
                task.NamePattern = NamePattern.Trim();
            }
        }

        return task;
    }

    private string RenderPatternExample()
    {
        var taskName = string.IsNullOrWhiteSpace(Name) ? "Task" : Name.Trim();
        var wholeTask = Zip == CustomTaskZipMode.OneArchive;
        return CustomCleanupNamePattern.Render(
            string.IsNullOrWhiteSpace(NamePattern) ? "{name}" : NamePattern, wholeTask ? taskName : "Report.pdf", DateTime.Now, taskName, zip: true, wholeTask);
    }

    partial void OnFilterChanged(CustomTaskFilterKind value)
    {
        OnPropertyChanged(nameof(IsFilterAll));
        OnPropertyChanged(nameof(IsFilterOlder));
        OnPropertyChanged(nameof(IsFilterPattern));
        OnPropertyChanged(nameof(IsFilterLarger));
        OnPropertyChanged(nameof(IsFilterSmaller));
        OnPropertyChanged(nameof(IsSizeFilter));
        Changed();
    }

    partial void OnActionChanged(CustomTaskAction value)
    {
        OnPropertyChanged(nameof(IsActionDelete));
        OnPropertyChanged(nameof(IsActionRecycle));
        OnPropertyChanged(nameof(IsActionMove));
        OnPropertyChanged(nameof(IsMove));
        OnPropertyChanged(nameof(Zips));
        OnPropertyChanged(nameof(NamesAnArchive));
        Changed();
    }

    partial void OnZipChanged(CustomTaskZipMode value)
    {
        OnPropertyChanged(nameof(Zips));
        OnPropertyChanged(nameof(NamesAnArchive));
        OnPropertyChanged(nameof(PatternPreview));
        Changed();
    }

    partial void OnRunElevatedChanged(bool value)
    {
        OnPropertyChanged(nameof(RecycleAvailable));
        OnPropertyChanged(nameof(ActionReason));
        OnPropertyChanged(nameof(ValidationReason));
        Changed();
    }

    partial void OnNamePatternChanged(string value)
    {
        OnPropertyChanged(nameof(PatternPreview));
        Changed();
    }

    partial void OnNameChanged(string value)
    {
        OnPropertyChanged(nameof(PatternPreview));
        Changed();
    }

    partial void OnFolderChanged(string value) => Changed();

    partial void OnDestinationChanged(string value) => Changed();

    partial void OnIncludeSubfoldersChanged(bool value) => Changed();

    partial void OnAgeTextChanged(string value) => Changed();

    partial void OnAgeUnitChanged(CustomTaskAgeUnit value) => Changed();

    partial void OnNamePatternsChanged(string value) => Changed();

    partial void OnSizeTextChanged(string value) => Changed();

    partial void OnSizeUnitChanged(CustomTaskSizeUnit value) => Changed();

    partial void OnLevelChanged(CompressionLevel value) => Changed();

    partial void OnRemoveEmptySubfoldersChanged(bool value) => Changed();

    /// <summary>Any field changed: the old answers are stale, the folders are checked again once the typing pauses.</summary>
    private void Changed()
    {
        if (_loading)
            return;

        SaveReason = null;
        TestText = null;
        ScheduleValidation();
        RaiseStates();
    }

    private void RaiseStates()
    {
        OnPropertyChanged(nameof(IsComplete));
        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(CanTest));
        OnPropertyChanged(nameof(ValidationReason));
        SaveCommand.NotifyCanExecuteChanged();
        TestCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsValidatingChanged(bool value) => RaiseStates();

    partial void OnIsTestingChanged(bool value) => RaiseStates();

    private void ScheduleValidation()
    {
        IsValidating = true;
        if (_debounce is null)
            return;

        _debounce.Stop();
        _debounce.Start();
    }

    /// <summary>Checks the folder and, for a move, the destination now (what the debounce does when the typing pauses). The newest edit wins: an answer to an older state is dropped.</summary>
    internal async Task ValidateAsync()
    {
        _debounce?.Stop();
        var generation = Interlocked.Increment(ref _generation);

        var folder = Folder.Trim();
        var destination = Destination.Trim();
        var filter = Filter;
        var move = Action == CustomTaskAction.Move;
        var elevated = RunElevated;
        // Admin rights with the recycle bin is its own message (ActionReason); the folders are judged as for a delete.
        var action = elevated && Action == CustomTaskAction.RecycleBin ? CustomTaskAction.Delete : Action;

        var (source, target) = await Task.Run(() => (
            folder.Length == 0 ? null : Check(folder, CustomPathRole.Source, filter, action, null, elevated),
            move && destination.Length > 0 ? Check(destination, CustomPathRole.Destination, filter, action, folder, elevated) : null));

        if (generation != _generation)
            return;

        SourceReason = source is null ? null : Resources.Strings.Get(source);
        // A refused source makes the destination check repeat that refusal: say it once, under the source.
        DestinationReason = target is null || source is not null ? null : Resources.Strings.Get(target);
        IsValidating = false;
        RaiseStates();
    }

    /// <summary>The resource key of the reason a folder is refused, null when it is allowed. Runs off the UI thread, so it reads no UI state.</summary>
    private string? Check(string path, CustomPathRole role, CustomTaskFilterKind filter, CustomTaskAction action, string? sourcePath, bool elevated)
    {
        var verdict = _probe is null
            ? CustomCleanupPathValidator.Validate(path, role, filter, action, sourcePath, elevated)
            : CustomCleanupPathValidator.Validate(path, role, filter, action, _probe, sourcePath, elevated);
        return verdict.Allowed ? null : verdict.ReasonKey ?? "CustomTaskPathBlocked";
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    private void Save()
    {
        var task = BuildTask();
        if (task is null)
            return;

        var key = _store.Save(task);
        if (key is not null)
        {
            SaveReason = Resources.Strings.Get(key);
            return;
        }

        Saved?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand(CanExecute = nameof(CanTest))]
    private async Task TestAsync()
    {
        var task = BuildTask();
        if (task is null)
            return;

        _testCancellation?.Cancel();
        var cancellation = _testCancellation = new CancellationTokenSource();
        TestText = null;
        IsTesting = true;
        try
        {
            var result = await Task.Run(() => _measure(task, cancellation.Token));
            if (cancellation.IsCancellationRequested)
                return;

            TestText = result.RefusedReasonKey is { } refused
                ? Resources.Strings.Get(refused)
                : string.Format(CultureInfo.CurrentCulture, Loc["CustomTaskTestResult"], result.Files, ByteSize.Format(result.Bytes));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception)
        {
            TestText = Loc["CleanupTargetFailed"];
        }
        finally
        {
            if (ReferenceEquals(_testCancellation, cancellation))
                IsTesting = false;
        }
    }

    public void Dispose()
    {
        _debounce?.Stop();
        _testCancellation?.Cancel();
        _testCancellation?.Dispose();
        _testCancellation = null;
    }
}
