using UltimateUpdater.Services.Uninstall;

namespace UltimateUpdater.ViewModels.Uninstall;

/// <summary>The suggestions behind the "Suggested" filter: a few entries worth a look, worked out in the background once the list has loaded.</summary>
public sealed partial class UninstallerViewModel
{
    /// <summary>How long a row revealed for comparison stays highlighted.</summary>
    private static readonly TimeSpan HighlightTime = TimeSpan.FromSeconds(4);

    private readonly List<string> _dismissedLocal = [];
    private IReadOnlyList<UninstallListing> _suggestionListings = [];
    private IReadOnlyDictionary<string, DateTime> _usage = new Dictionary<string, DateTime>();
    private IReadOnlyList<UninstallSuggestion> _suggestions = [];
    private ISet<string> SuggestedKeys { get; set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _highlightCts;
    private int _suggestionVersion;
    private UninstallSuggestionSensitivity _localSensitivity = UninstallSuggestionSensitivity.Normal;

    /// <summary>Reads when each program was last used (blocking, runs on a pool thread). Null: no usage data, so no program is called unused; the app sets the real reader, a test never reads the machine.</summary>
    internal Func<IReadOnlyList<InstalledProgramEntry>, CancellationToken, IReadOnlyDictionary<string, DateTime>>? UsageReader { get; set; }

    /// <summary>The clock the suggestion and date filters measure against.</summary>
    internal Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

    /// <summary>The current suggestions, each bound to the rows that exist now.</summary>
    internal IReadOnlyList<UninstallSuggestionViewModel> Suggestions { get; private set; } = [];

    public int SuggestedCount => Suggestions.Count;

    public bool HasSuggestions => SuggestedCount > 0;

    /// <summary>How many suggestions each kind has now, in the order the menu lists them; kinds without one are left out.</summary>
    internal IReadOnlyList<(UninstallSuggestionKind Kind, int Count)> SuggestionKinds =>
        Enum.GetValues<UninstallSuggestionKind>()
            .Select(kind => (Kind: kind, Count: Suggestions.Count(line => line.Suggestion.Kind == kind)))
            .Where(entry => entry.Count > 0)
            .ToList();

    /// <summary>The thin line under the toolbar that says why the list is short.</summary>
    public bool ShowsSuggestedNote => Filter.SuggestedOnly;

    public string SuggestedNoteText => Loc["UninstallerSuggestedNote"];

    /// <summary>Completes when the suggestions of the latest list load are on show; for tests.</summary>
    internal Task SuggestionsReady { get; private set; } = Task.CompletedTask;

    /// <summary>Raised when a suggestion action wants the window to scroll to rows.</summary>
    internal event Action<IReadOnlyList<UninstallRowViewModel>>? RowsRevealRequested;

    /// <summary>How readily a long-unused program is suggested; kept in the settings.</summary>
    internal UninstallSuggestionSensitivity SuggestionSensitivity =>
        Settings is { } settings
            ? Enum.TryParse<UninstallSuggestionSensitivity>(settings.Current.UninstallerSuggestionSensitivity, out var level) && Enum.IsDefined(level)
                ? level
                : UninstallSuggestionSensitivity.Normal
            : _localSensitivity;

    /// <summary>Saves the level and works the suggestions out again from the usage already read.</summary>
    internal void SetSuggestionSensitivity(UninstallSuggestionSensitivity level)
    {
        if (level == SuggestionSensitivity)
            return;

        if (Settings is { } settings)
        {
            settings.Current.UninstallerSuggestionSensitivity = level.ToString();
            settings.SaveDeferred();
        }
        else
        {
            _localSensitivity = level;
        }

        RebuildSuggestions();
    }

    private List<string> DismissedKeys => Settings?.Current.UninstallSuggestionsDismissed ?? _dismissedLocal;

    /// <summary>Works the suggestions out again for the rows on show: the usage read runs off the UI thread, the rules are pure.</summary>
    private void RefreshSuggestions()
    {
        var version = ++_suggestionVersion;
        var listings = _all.Where(row => row.IsVerified).Select(row => row.Listing).ToList();
        var reader = UsageReader;
        if (reader is null)
        {
            ApplySuggestions(version, listings, new Dictionary<string, DateTime>());
            return;
        }

        var entries = listings.Select(listing => listing.Entry).ToList();
        var post = PostToUi ?? DispatcherPost();
        SuggestionsReady = Task.Run(() =>
        {
            IReadOnlyDictionary<string, DateTime> usage;
            try
            {
                usage = reader(entries, CancellationToken.None);
            }
            catch (Exception ex)
            {
                // No usage data is the safe answer: nothing is then called unused.
                _logging.Warn($"Uninstaller: reading the program usage failed: {ex.Message}");
                usage = new Dictionary<string, DateTime>();
            }

            post(() => ApplySuggestions(version, listings, usage));
        });
    }

    private void ApplySuggestions(int version, IReadOnlyList<UninstallListing> listings, IReadOnlyDictionary<string, DateTime> usage)
    {
        if (version != _suggestionVersion)
            return;

        _suggestionListings = listings;
        _usage = usage;
        ApplyLastUsed();
        RebuildSuggestions();
    }

    private void ApplyLastUsed()
    {
        foreach (var row in _all)
            row.LastUsedUtc = _usage.TryGetValue(row.Entry.Key, out var lastUsed) ? lastUsed : null;

        if (SortColumn == "lastused")
            Refresh();
    }

    private void RebuildSuggestions()
    {
        _suggestions = UninstallSuggestions.Build(_suggestionListings, _usage, DismissedKeys, UtcNow(), SuggestionSensitivity);
        SuggestedKeys = _suggestions.SelectMany(suggestion => suggestion.Entries)
            .Select(copy => copy.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (Filter.SuggestedOnly)
            Refresh();

        ShowSuggestions();
    }

    /// <summary>Binds the suggestions to the rows that exist now.</summary>
    private void ShowSuggestions()
    {
        var rows = new Dictionary<string, UninstallRowViewModel>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in _all)
            rows.TryAdd(row.Entry.Key, row);

        var lines = new List<UninstallSuggestionViewModel>();
        foreach (var suggestion in _suggestions)
        {
            var concerned = suggestion.Entries.Select(copy => rows.GetValueOrDefault(copy.Key)).OfType<UninstallRowViewModel>().ToList();
            if (concerned.Count == suggestion.Entries.Count)
                lines.Add(new UninstallSuggestionViewModel(suggestion, concerned));
        }

        Suggestions = lines;
        OnPropertyChanged(nameof(Suggestions));
        OnPropertyChanged(nameof(SuggestedCount));
        OnPropertyChanged(nameof(HasSuggestions));
        OnPropertyChanged(nameof(SuggestionKinds));
    }

    /// <summary>A program is ticked; a duplicate (where the user must compare) is only revealed and highlighted.</summary>
    internal void SelectSuggestion(UninstallSuggestionViewModel? line)
    {
        if (line is null)
            return;

        if (!line.IsShowAction)
        {
            foreach (var row in line.Rows)
                row.IsSelected = true;
        }

        Reveal(line.Rows, highlight: line.IsShowAction);
    }

    /// <summary>Does for every suggestion of a kind what <see cref="SelectSuggestion"/> does for one, then reveals all their rows at once.</summary>
    internal void SelectSuggestionKind(UninstallSuggestionKind kind)
    {
        var lines = Suggestions.Where(line => line.Suggestion.Kind == kind).ToList();
        if (lines.Count == 0)
            return;

        foreach (var line in lines.Where(line => !line.IsShowAction))
        {
            foreach (var row in line.Rows)
                row.IsSelected = true;
        }

        Reveal(lines.SelectMany(line => line.Rows).ToList(), highlight: lines[0].IsShowAction);
    }

    /// <summary>Hides one suggestion for good: its key goes to the settings and the next one takes its place.</summary>
    internal void DismissSuggestion(UninstallSuggestionViewModel? line)
    {
        if (line is null)
            return;

        AddDismissKey(line);
        Settings?.SaveDeferred();
        RebuildSuggestions();
    }

    /// <summary>Hides every current suggestion of a kind for good, with the same keys a single dismissal stores.</summary>
    internal void HideSuggestionKind(UninstallSuggestionKind kind)
    {
        var lines = Suggestions.Where(line => line.Suggestion.Kind == kind).ToList();
        if (lines.Count == 0)
            return;

        foreach (var line in lines)
            AddDismissKey(line);

        Settings?.SaveDeferred();
        RebuildSuggestions();
    }

    private void AddDismissKey(UninstallSuggestionViewModel line)
    {
        var keys = DismissedKeys;
        if (!keys.Contains(line.Suggestion.DismissKey, StringComparer.OrdinalIgnoreCase))
            keys.Add(line.Suggestion.DismissKey);
    }

    /// <summary>Switches to the tab of the first row (clearing a search that hides the rows), asks the window to scroll to them and flashes them when asked.</summary>
    private void Reveal(IReadOnlyList<UninstallRowViewModel> rows, bool highlight)
    {
        if (rows.Count == 0)
            return;

        if (Sections.FirstOrDefault(section => section.Kind == SectionOf(rows[0])) is { } section)
        {
            ActiveSection = section;
            if (rows.Any(row => !section.Rows.Contains(row)) && SearchText.Length > 0)
                SearchText = string.Empty;
        }

        _highlightCts?.Cancel();
        foreach (var row in _all.Where(row => row.IsHighlighted))
            row.IsHighlighted = false;

        if (highlight)
        {
            foreach (var row in rows)
                row.IsHighlighted = true;

            var cts = _highlightCts = new CancellationTokenSource();
            var post = PostToUi ?? DispatcherPost();
            _ = Task.Delay(HighlightTime, cts.Token).ContinueWith(
                _ => post(() =>
                {
                    foreach (var row in rows)
                        row.IsHighlighted = false;
                }),
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnRanToCompletion,
                TaskScheduler.Default);
        }

        RowsRevealRequested?.Invoke(rows);
    }

    private void RefreshSuggestionText() => OnPropertyChanged(nameof(SuggestedNoteText));
}
