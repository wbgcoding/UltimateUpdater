using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Models;

namespace UltimateUpdater.ViewModels.Main;

public partial class UpdateRowViewModel : ObservableObject
{
    private readonly LoggingService? _logging;
    private readonly Action<UpdateRowViewModel>? _onIgnore;
    private readonly IRowActions? _actions;
    private readonly Action<UpdateRowViewModel>? _onShowErrorDetail;
    private readonly Func<UpdateRowViewModel, Task>? _onShowChangelog;

    public UpdateItem Item { get; }

    [ObservableProperty]
    private bool isSelected;

    /// <summary>Space-key equivalent of clicking the row's checkbox; a no-op where the checkbox is not shown.</summary>
    [RelayCommand]
    private void ToggleSelect()
    {
        if (CanInstall)
            IsSelected = !IsSelected;
    }

    [ObservableProperty]
    private BitmapSource? icon;

    [ObservableProperty]
    private RowInstallState installState;

    [ObservableProperty]
    private double installPercent;

    [ObservableProperty]
    private string? installStatusText;

    /// <summary>Raw, unlocalized failure text from the driving tool, shown only when the user opens Details.</summary>
    [ObservableProperty]
    private string? installErrorDetail;

    public string Name => Item.Name;

    public string? InstalledVersion => Item.InstalledVersion;

    /// <summary>The newest version: what the source reported, or what enrichment found for it. Blank on a
    /// manual-only row besides Steam, a launcher client's own version says nothing about the update the
    /// row exists for (<see cref="HideManualNumbers"/>).</summary>
    public string? AvailableVersion => HideManualNumbers ? null : Item.AvailableVersion ?? EnrichedAvailableVersion;

    public string SourceId => Item.SourceId;

    /// <summary>
    /// The vendor part of a winget-shaped id ("Mozilla" from "Mozilla.Firefox"), read only for winget rows.
    /// Windows Update rows report "Microsoft", except a driver update with a captured manufacturer. A pip
    /// row's publisher comes from the background enrichment pass (<see cref="EnrichedPublisher"/>).
    /// </summary>
    public string? Publisher => Item.SourceId switch
    {
        "winget" => PublisherFromId.Derive(Item.Id),
        "windowsupdate" => WindowsUpdatePublisher,
        "pip" => EnrichedPublisher,
        _ => null,
    };

    private string? WindowsUpdatePublisher =>
        Item.Meta.TryGetValue("driverManufacturer", out var manufacturer)
            ? manufacturer
            : Item.Meta.ContainsKey("isDriverUpdate") ? null : "Microsoft";

    /// <summary>The id as a person should read it: pip's composite "package#python.exe path" form collapses to the package name.</summary>
    private string DisplayId => Item.SourceId == "pip"
        ? Services.Sources.PackageManagers.PipSource.PackageName(Item)
        : Item.Id;

    /// <summary>Whether this row's install goes through the elevated worker (one shared UAC prompt for the admin batch).</summary>
    public bool NeedsElevation => InstallQueue.NeedsElevation(Item.SourceId);

    /// <summary>Whether installing this row raises the admin prompt: the install queue's own rule for a plain
    /// update, so the table's shield and the selection line never guess a second time. The item never changes
    /// under a row, so it is read once.</summary>
    public bool NeedsAdmin => _needsAdmin ??= InstallQueue.ItemNeedsElevation(Item, InstallAction.Install);
    private bool? _needsAdmin;

    /// <summary>
    /// The ids of the other sources offering this exact same update, when the table has folded them into
    /// this row. The row's own source is the one that will actually run, and it is named first.
    /// </summary>
    private IReadOnlyList<string> _alternateSources = [];

    /// <summary>
    /// The rows this one stands in for. They are real, separate installations (for example uv's tool venv and
    /// pip's site-packages), so installing this row installs all of them, best first.
    /// </summary>
    public IReadOnlyList<UpdateRowViewModel> MergedPartners { get; private set; } = [];

    /// <summary>Called by the table when it groups the same update. Silent when nothing changed.</summary>
    public void SetAlternateSources(IReadOnlyList<UpdateRowViewModel> partners)
    {
        MergedPartners = partners;

        // Ids, not display names: some names are translated, and a language switch must re-read them.
        var sources = partners.Select(p => p.SourceId).ToList();
        if (_alternateSources.SequenceEqual(sources, StringComparer.Ordinal))
            return;

        _alternateSources = sources;
        OnPropertyChanged(nameof(HasAlternateSources));
        OnPropertyChanged(nameof(AllSourcesText));
        OnPropertyChanged(nameof(AllSourcesTooltip));
    }

    /// <summary>
    /// Rows this program cannot install: a store or launcher that only hands the job to its own client.
    /// Public so the row's context menu can be suppressed for these.
    /// </summary>
    public bool IsManualOnly => !Item.CanInstall && !string.IsNullOrEmpty(Item.OpenTarget);

    /// <summary>
    /// True for a row <see cref="GitHubReleaseSource"/> found: an installed program whose Add/Remove Programs
    /// entry names a GitHub repository with a newer release. It has a real version and often a size, so it
    /// gets its own group.
    /// </summary>
    public bool IsGitHubManual => IsManualOnly && Item.SourceId == "github-release";

    /// <summary>
    /// Date, version and size are blanked on a manual-only row, except Steam (real build ids and size), a
    /// GitHub-release row (a real version comparison) and any row with children. Internal because it is also
    /// the membership test for <see cref="BelongsInCompactBlock"/>.
    /// </summary>
    internal bool HideManualNumbers => IsManualOnly && Item.SourceId is not ("steam" or "github-release") && !HasChildren;

    /// <summary>
    /// True for the rows MainViewModel.ManualOnlyView collects into the compact block below the table.
    /// Steam and rows with children are excluded: they carry real values or a nested list.
    /// </summary>
    internal bool BelongsInCompactBlock => HideManualNumbers;

    /// <summary>
    /// The user asked not to be told about this update. It stays on screen but marked, is not counted and
    /// cannot be ticked or installed. Set from the persisted exclude list.
    /// </summary>
    [ObservableProperty]
    private bool isIgnored;

    /// <summary>True when the whole package is ignored rather than just the version on screen (different label and menu entries).</summary>
    [ObservableProperty]
    private bool isIgnoredAllVersions;

    /// <summary>
    /// "Not now": the row leaves the default view until <see cref="SnoozedUntil"/>. Mutually exclusive with
    /// <see cref="IsIgnored"/>; set from the persisted <c>Snoozed</c> dictionary.
    /// </summary>
    [ObservableProperty]
    private bool isSnoozed;

    [ObservableProperty]
    private DateTimeOffset? snoozedUntil;

    /// <summary>
    /// The operation this row runs (or last ran) is a removal: its result reads "Uninstalled" and a Retry
    /// repeats the removal. Cleared by <see cref="BeginInstall"/>.
    /// </summary>
    [ObservableProperty]
    private bool wasUninstalled;

    public bool IsCritical => Item.IsCritical;

    /// <summary>Already done in this session: the row keeps its result on screen but cannot be installed again.</summary>
    public bool IsInstalled => InstallState == RowInstallState.Succeeded;

    /// <summary>Installable right now. A queued or running row is not, so it drops out of the select-all totals.</summary>
    public bool CanInstall =>
        Item.CanInstall && !IsIgnored && !IsSnoozed
        && InstallState is RowInstallState.Idle or RowInstallState.Failed or RowInstallState.Cancelled;

    public bool CanOpen => !string.IsNullOrEmpty(Item.OpenTarget);

    /// <summary>Rows shown as a collapsible sub-list on this row (Steam's game updates under the launcher row), each with its own context menu.</summary>
    public IReadOnlyList<UpdateRowViewModel> Children { get; }

    /// <summary>The expanded state lives in the main view model: the row object is rebuilt on every scan result, so state kept here would reopen what the user collapsed.</summary>
    private string SubListKey => $"sublist:{Item.SourceId}:{Item.Id}";

    public bool AreChildrenExpanded
    {
        get => _actions?.IsSubListExpanded(SubListKey) ?? true;
        set
        {
            if (value == AreChildrenExpanded)
                return;

            _actions?.SetSubListExpanded(SubListKey, value);
            OnPropertyChanged();
        }
    }

    public bool IsInstallRunning => InstallState == RowInstallState.Running;

    /// <summary>The language-independent identifier behind <see cref="CategoryDisplay"/>, used to remember collapsed state.</summary>
    public string CategoryKey => IsGitHubManual ? "GitHubManual" : IsManualOnly ? "ManualUpdate" : Item.Category.ToString();

    private bool OpensAWebsite =>
        Item.OpenTarget is { Length: > 0 } target
        && Uri.TryCreate(target, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    // A status that already is the explanatory sentence is not repeated under itself.
    private string WithRawStatus(string detail) =>
        string.IsNullOrWhiteSpace(InstallStatusText) || InstallStatusText == detail ? detail : $"{detail}\n{InstallStatusText}";

    public bool IsInstallFailed => InstallState == RowInstallState.Failed;

    /// <summary>Queued but not started: the row shows a turning ring beside the word.</summary>
    public bool IsInstallQueued => InstallState == RowInstallState.Queued;

    /// <summary>What a screen reader announces for the row.</summary>
    public override string ToString() => Name;

    public UpdateRowViewModel(
        UpdateItem item,
        LoggingService? logging = null,
        Action<UpdateRowViewModel>? onIgnore = null,
        IRowActions? actions = null,
        Action<UpdateRowViewModel>? onShowErrorDetail = null,
        Func<UpdateRowViewModel, Task>? onShowChangelog = null)
    {
        Item = item;
        _logging = logging;
        _onIgnore = onIgnore;
        _actions = actions;
        _onShowErrorDetail = onShowErrorDetail;
        _onShowChangelog = onShowChangelog;
        _brandMark = BrandIcons.Resolve(item.Name, item.SourceId, item.Id);

        // Children are rows in their own right with the same actions, presented inside their parent. The ignore, Details and changelog callbacks are handed down too, or a child's buttons would do nothing.
        Children = item.Children.Count == 0
            ? []
            : item.Children.Select(child => new UpdateRowViewModel(
                child, logging, onIgnore, actions, onShowErrorDetail, onShowChangelog)).ToList();
    }
}