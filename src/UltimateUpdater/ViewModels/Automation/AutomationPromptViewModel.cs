using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace UltimateUpdater.ViewModels.Automation;

/// <summary>What the small prompt of an automatic run is about.</summary>
public enum PromptKind
{
    Update,
    Cleanup,
    CustomTask,

    /// <summary>An automatic run skipped steps that need administrator rights and offers to run exactly those now.</summary>
    AdminSkipped,
}

/// <summary>How the user answered a prompt. A window that goes away by any other way counts as <see cref="Later"/>.</summary>
public enum PromptChoice
{
    /// <summary>The window's main button: install, clean up, run.</summary>
    Primary,

    /// <summary>"Not now", the close button or the time running out.</summary>
    Later,

    /// <summary>"Open app": show the main window with the listed rows selected.</summary>
    OpenApp,
}

/// <summary>One line of the prompt's list: what it is, a short detail (the version step, the size) and whether it needs admin rights.</summary>
public sealed record PromptLine(string Name, string Detail, bool NeedsAdmin)
{
    /// <summary>What a screen reader announces for the list item: the program name, not the record dump.</summary>
    public override string ToString() => Name;
}

/// <summary>
/// One step an automatic run skipped for want of administrator rights. <paramref name="SourceKey"/> names the part of the
/// app that owns it (updates, a cleanup plan, a custom task) and so whose grant callback runs it; <paramref name="ItemId"/>
/// is that owner's own handle on the step (the package key for an update), so a step that vanished meanwhile can be dropped.
/// </summary>
public sealed record AdminSkippedEntry(string Name, string KindText, string SourceKey, string? ItemId = null);

/// <summary>
/// Backs the small ask-first window of an automatic run (updates found, a cleanup that would free space, a task that
/// is due). It only holds text, the lines and the answer: <see cref="Result"/> completes exactly once, and the window
/// that shows it never decides anything. The prompt closes itself after <see cref="AutoClose"/>, which counts as "not now".
/// The texts are read once, in the app's language at that moment (or the given <c>culture</c>), like any short-lived dialog.
/// </summary>
public sealed partial class AutomationPromptViewModel : ObservableObject, IDisposable
{
    /// <summary>How long the prompt waits for an answer before it counts as "not now".</summary>
    public static readonly TimeSpan AutoClose = TimeSpan.FromMinutes(60);

    private readonly TimeProvider _time;
    private readonly CultureInfo? _culture;
    private readonly DateTimeOffset _deadline;
    private readonly ITimer _timer;
    private readonly object _gate = new();
    private readonly TaskCompletionSource<PromptChoice> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private IReadOnlyList<AdminSkippedEntry> _entries = [];
    private IReadOnlyDictionary<string, Func<IReadOnlyList<AdminSkippedEntry>, Task>> _grants = new Dictionary<string, Func<IReadOnlyList<AdminSkippedEntry>, Task>>();
    private bool _finished;

    public AutomationPromptViewModel(
        PromptKind kind,
        string title,
        string text,
        IEnumerable<PromptLine> lines,
        string primaryText,
        TimeProvider? time = null,
        CultureInfo? culture = null,
        string? laterText = null)
    {
        Kind = kind;
        Title = title;
        Text = text;
        PrimaryText = primaryText;
        Lines = new ObservableCollection<PromptLine>(lines);
        _culture = culture;
        LaterText = laterText ?? Resources.Strings.Get("PromptLater", culture);
        OpenAppText = Resources.Strings.Get("PromptOpenApp", culture);
        NeedsAdminText = Resources.Strings.Get("PromptNeedsAdmin", culture);
        _time = time ?? TimeProvider.System;
        _deadline = _time.GetUtcNow() + AutoClose;
        _timer = _time.CreateTimer(_ => Tick(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
    }

    public PromptKind Kind { get; }

    public string Title { get; }

    public string Text { get; }

    public string PrimaryText { get; }

    /// <summary>"Not now".</summary>
    public string LaterText { get; }

    /// <summary>"Open app".</summary>
    public string OpenAppText { get; }

    /// <summary>The note on a line that needs administrator rights.</summary>
    public string NeedsAdminText { get; }

    /// <summary>The "Open app" button; the admin prompt has none, since its answer is only yes or dismiss.</summary>
    public bool ShowOpenApp => Kind != PromptKind.AdminSkipped;

    public ObservableCollection<PromptLine> Lines { get; }

    public bool HasLines => Lines.Count > 0;

    /// <summary>Completes with the user's answer, once.</summary>
    public Task<PromptChoice> Result => _result.Task;

    /// <summary>Whole minutes left (at least 1 while the prompt is open), what the footer shows.</summary>
    public int MinutesLeft => Math.Max(1, (int)Math.Ceiling((_deadline - _time.GetUtcNow()).TotalMinutes));

    /// <summary>The footer sentence; empty in the last minute, when it would only count down to nothing.</summary>
    public string AutoCloseText =>
        MinutesLeft < 2
            ? string.Empty
            : string.Format(_culture ?? CultureInfo.CurrentCulture, Resources.Strings.Get("PromptAutoClose", _culture), MinutesLeft);

    public bool ShowAutoClose => MinutesLeft >= 2;

    /// <summary>Recomputes the time left from the clock and answers "not now" at zero. The timer calls it once a minute.</summary>
    internal void Tick()
    {
        if (_finished)
            return;

        OnPropertyChanged(nameof(MinutesLeft));
        OnPropertyChanged(nameof(AutoCloseText));
        OnPropertyChanged(nameof(ShowAutoClose));

        if (_time.GetUtcNow() >= _deadline)
            Finish(PromptChoice.Later);
    }

    [RelayCommand]
    private void Accept() => Finish(PromptChoice.Primary);

    [RelayCommand]
    private void Postpone() => Finish(PromptChoice.Later);

    [RelayCommand]
    private void OpenApp() => Finish(PromptChoice.OpenApp);

    /// <summary>Answers "not now" (the window closed some other way); does nothing when an answer is already in.</summary>
    internal void Dismiss() => Finish(PromptChoice.Later);

    private void Finish(PromptChoice choice)
    {
        lock (_gate)
        {
            if (_finished)
                return;

            _finished = true;
        }

        _timer.Dispose();
        _result.TrySetResult(choice);
    }

    public void Dispose()
    {
        _timer.Dispose();
        Dismiss();
    }

    private static string Lookup(string key, CultureInfo? culture) => Resources.Strings.Get(key, culture);

    /// <summary>The prompt for updates that match the user's automatic update settings.</summary>
    public static AutomationPromptViewModel ForUpdates(IReadOnlyList<PromptLine> lines, TimeProvider? time = null, CultureInfo? culture = null)
    {
        var text = lines.Count == 1
            ? Lookup("PromptUpdatesTextOne", culture)
            : string.Format(culture ?? CultureInfo.CurrentCulture, Lookup("PromptUpdatesText", culture), lines.Count);
        return new AutomationPromptViewModel(
            PromptKind.Update, Lookup("PromptUpdatesTitle", culture), text, lines, Lookup("PromptInstallNow", culture), time, culture);
    }

    /// <summary>
    /// The prompt for steps an automatic run skipped because they need administrator rights. Every source in
    /// <paramref name="grants"/> runs only the entries carrying its own <see cref="AdminSkippedEntry.SourceKey"/>; an entry
    /// whose source has no grant is listed but runs nothing.
    /// </summary>
    public static AutomationPromptViewModel ForAdminSkipped(
        IReadOnlyList<AdminSkippedEntry> entries,
        IReadOnlyDictionary<string, Func<IReadOnlyList<AdminSkippedEntry>, Task>> grants,
        TimeProvider? time = null,
        CultureInfo? culture = null)
    {
        var text = entries.Count == 1
            ? Lookup("PromptAdminSkippedTextOne", culture)
            : string.Format(culture ?? CultureInfo.CurrentCulture, Lookup("PromptAdminSkippedText", culture), entries.Count);
        var viewModel = new AutomationPromptViewModel(
            PromptKind.AdminSkipped,
            Lookup("PromptAdminSkippedTitle", culture),
            text,
            entries.Select(entry => new PromptLine(entry.Name, entry.KindText, NeedsAdmin: true)),
            Lookup("PromptGrantAdmin", culture),
            time,
            culture,
            laterText: Lookup("PromptDismiss", culture))
        {
            _entries = entries,
            _grants = grants,
        };
        return viewModel;
    }

    /// <summary>
    /// Runs each source's grant with exactly its own entries, one source after the other (they share one elevated worker, so
    /// one Windows prompt covers them all). A source that fails is reported to <paramref name="onError"/> and does not stop the others.
    /// </summary>
    internal async Task RunGrantsAsync(Action<string, Exception>? onError = null)
    {
        foreach (var group in _entries.GroupBy(entry => entry.SourceKey, StringComparer.Ordinal))
        {
            if (!_grants.TryGetValue(group.Key, out var grant))
                continue;

            try
            {
                await grant(group.ToList());
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                onError?.Invoke(group.Key, ex);
            }
        }
    }

    /// <summary>The prompt for a cleanup profile that is due and would free about <paramref name="size"/>.</summary>
    public static AutomationPromptViewModel ForCleanup(
        string profileName, string size, IReadOnlyList<PromptLine> lines, TimeProvider? time = null, CultureInfo? culture = null) =>
        new(
            PromptKind.Cleanup,
            Lookup("PromptCleanupTitle", culture),
            string.Format(culture ?? CultureInfo.CurrentCulture, Lookup("PromptCleanupText", culture), profileName, size),
            lines,
            Lookup("PromptCleanNow", culture),
            time,
            culture);

    /// <summary>The prompt for one of the user's own cleanup tasks that is due.</summary>
    public static AutomationPromptViewModel ForCustomTask(string taskName, TimeProvider? time = null, CultureInfo? culture = null) =>
        new(
            PromptKind.CustomTask,
            Lookup("PromptCustomTaskTitle", culture),
            string.Format(culture ?? CultureInfo.CurrentCulture, Lookup("PromptCustomTaskText", culture), taskName),
            [],
            Lookup("PromptRunNow", culture),
            time,
            culture);
}
