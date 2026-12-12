using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Services.Help;
using UltimateUpdater.Views.Behaviors;

namespace UltimateUpdater.ViewModels.Popups;

/// <summary>
/// Backs the help window: the help prose in the app's language (English or German, English for every other language), the
/// keyboard shortcut sections with the asking window's section first and open, and the buttons at the end. Follows a
/// language switch while the window stays open.
/// </summary>
public sealed partial class HelpViewModel : ObservableObject, IDisposable
{
    /// <summary>The manual in the repository, English only.</summary>
    internal static string ManualUrl => $"{SettingsViewModel.RepositoryUrl}/blob/main/docs/MANUAL.md";

    private readonly HelpTopic _initialTopic;
    private readonly LoggingService _logging;

    public HelpViewModel(HelpTopic initialTopic, LoggingService logging)
    {
        _initialTopic = initialTopic;
        _logging = logging;
        BuildSections();
        LocalizationService.Instance.PropertyChanged += OnLanguageChanged;
    }

    public LocalizationService Loc => LocalizationService.Instance;

    public string StartTitle => HelpLocalization.Get("HelpStartTitle");

    public string StartBody => HelpLocalization.Get("HelpStartBody");

    public string TableTitle => HelpLocalization.Get("HelpTableTitle");

    public string TableBody => HelpLocalization.Get("HelpTableBody");

    public string SourcesTitle => HelpLocalization.Get("HelpSourcesTitle");

    public string SourcesBody => HelpLocalization.Get("HelpSourcesBody");

    public string TipsTitle => HelpLocalization.Get("HelpTipsTitle");

    /// <summary>The tips in order: every <c>HelpTip&lt;n&gt;</c> the help text defines, so a later tip is one more resource entry.</summary>
    public IReadOnlyList<string> Tips
    {
        get
        {
            var tips = new List<string>();
            for (var number = 1; ; number++)
            {
                var key = $"HelpTip{number}";
                var text = HelpLocalization.Get(key);
                if (text == key)
                    return tips;
                tips.Add(text);
            }
        }
    }

    public string KeysTitle => HelpLocalization.Get("HelpKeysTitle");

    public string ProblemTitle => HelpLocalization.Get("HelpProblemTitle");

    public string ProblemBody => HelpLocalization.Get("HelpProblemBody");

    public string OpenManualText => HelpLocalization.Get("HelpOpenManual");

    public string ReportProblemText => Loc["HelpReportProblem"];

    public string SaveDiagnosticsText => Loc["HelpSaveDiagnostics"];

    /// <summary>The "report a problem" button.</summary>
    public bool ReportProblemAvailable => true;

    /// <summary>Where the report text goes; replaced in tests, the real clipboard otherwise.</summary>
    internal Action<string> ClipboardWriter { get; set; } = System.Windows.Clipboard.SetText;

    /// <summary>Opens the new-issue page; replaced in tests, the default browser otherwise.</summary>
    internal Action<string>? UrlOpener { get; set; }

    /// <summary>True once the short report is on the clipboard: the line under the buttons asks to paste it into the issue.</summary>
    [ObservableProperty]
    private bool reportCopied;

    /// <summary>True when the clipboard was held open by another process and the report could not be copied.</summary>
    [ObservableProperty]
    private bool reportCopyFailed;

    /// <summary>The "save diagnostics" button.</summary>
    public bool SaveDiagnosticsAvailable => true;

    /// <summary>Every shortcut section, the asking window's first.</summary>
    public ObservableCollection<HelpShortcutSectionViewModel> ShortcutSections { get; } = [];

    /// <summary>Opens the sections of <paramref name="topic"/> and closes the others, the way a second request from another window asks.</summary>
    public void Expand(HelpTopic topic)
    {
        foreach (var section in ShortcutSections)
            section.IsExpanded = section.Topic == topic;
    }

    [RelayCommand]
    private void ReportProblem()
    {
        var outcome = ProblemReport.Report(ClipboardWriter, UrlOpener ?? (url => UriLauncher.LaunchDetached(url, _logging)));
        ReportCopied = outcome == ProblemReportOutcome.Copied;
        ReportCopyFailed = outcome == ProblemReportOutcome.CopyFailed;
    }

    /// <summary>Opens the diagnostics preview owned by the help window; nothing is written until the user saves there.</summary>
    [RelayCommand]
    private void SaveDiagnostics()
    {
        var owner = Application.Current?.Windows.OfType<Views.Popups.HelpWindow>().FirstOrDefault(open => open.IsLoaded)
                    ?? Application.Current?.MainWindow;
        if (owner is not null)
            _ = Background.Run(DiagnosticsPreviewWindow.ShowForAsync(owner, _logging), _logging, "diagnostics preview");
    }

    [RelayCommand]
    private void OpenManual() => UriLauncher.LaunchDetached(ManualUrl, _logging);

    private void BuildSections()
    {
        var sections = HelpContent.Sections
            .OrderBy(section => section.Topic == _initialTopic ? 0 : 1)
            .Select(section => new HelpShortcutSectionViewModel(section) { IsExpanded = section.Topic == _initialTopic });

        ShortcutSections.Clear();
        foreach (var section in sections)
            ShortcutSections.Add(section);
    }

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        OnPropertyChanged(string.Empty);
        foreach (var section in ShortcutSections)
            section.Refresh();
    }

    public void Dispose() => LocalizationService.Instance.PropertyChanged -= OnLanguageChanged;
}

/// <summary>One expander of the shortcut list. Texts are read on demand, so a language switch only re-raises them.</summary>
public sealed partial class HelpShortcutSectionViewModel(ShortcutSection section) : ObservableObject
{
    /// <summary>One shortcut as shown: the keys and what they do.</summary>
    public sealed record Line(string Keys, string Description)
    {
        /// <summary>What a screen reader announces for the list item.</summary>
        public override string ToString() => $"{Keys}: {Description}";
    }

    public HelpTopic Topic => section.Topic;

    public string Title => LocalizationService.Instance[section.TitleKey];

    /// <summary>What a screen reader announces for the expander item.</summary>
    public override string ToString() => Title;

    public IReadOnlyList<Line> Lines =>
        [.. section.Lines.Select(line => new Line(line.Keys, LocalizationService.Instance[line.DescriptionKey]))];

    [ObservableProperty]
    private bool isExpanded;

    internal void Refresh()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Lines));
    }
}
