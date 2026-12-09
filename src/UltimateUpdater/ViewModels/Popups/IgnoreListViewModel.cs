using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace UltimateUpdater.ViewModels.Popups;

/// <summary>Which list an entry of the ignore dialog lives in, in the order the dialog shows them.</summary>
public enum IgnoreKind
{
    /// <summary>One exact available version ("source:id@version" in Excludes).</summary>
    Version,

    /// <summary>A whole package, every version ("source:id" in Excludes).</summary>
    Package,

    /// <summary>"Remind me later": a key of <c>Snoozed</c>, with its due date.</summary>
    Snoozed,

    /// <summary>A package the user wants ticked after every search (<c>AlwaysSelect</c>).</summary>
    Always,
}

/// <summary>Backs the ignore-list dialog: everything the user hid or pinned, in four groups (ignored versions, ignored packages, postponed, always ticked). A name comes from the caller-supplied lookup keyed like <c>MainViewModel.PackageKey</c>, else from the note stored with the ignore (<see cref="Models.Settings.AppSettings.ExcludeInfo"/>), else the raw key; the last case is shown muted (<see cref="IgnoreListEntryViewModel.IsKnownPackage"/> false).</summary>
public sealed partial class IgnoreListViewModel : ObservableObject
{
    private readonly SettingsService _settings;
    private readonly IReadOnlyDictionary<string, string> _packageNames;
    private readonly TimeProvider _clock;

    public LocalizationService Loc => LocalizationService.Instance;

    /// <summary>Every entry, flat, in group order (what <see cref="Groups"/> shows split up).</summary>
    public ObservableCollection<IgnoreListEntryViewModel> Entries { get; } = [];

    /// <summary>The non empty groups, in display order, each with its header.</summary>
    public ObservableCollection<IgnoreListGroupViewModel> Groups { get; } = [];

    public bool HasEntries => Entries.Count > 0;

    public bool HasNoEntries => Entries.Count == 0;

    /// <summary>Ignored versions and packages: the part "remove all" works on.</summary>
    public bool HasExcludes => ExcludeCount > 0;

    private int ExcludeCount => Entries.Count(e => e.Kind is IgnoreKind.Version or IgnoreKind.Package);

    /// <summary>Raised after an entry (or all of them) was removed, so the table can re-read the ignore list
    /// at once instead of when the settings window is eventually closed.</summary>
    public event Action? Changed;

    public IgnoreListViewModel(SettingsService settings, IReadOnlyDictionary<string, string>? packageNames = null, TimeProvider? clock = null)
    {
        _settings = settings;
        _packageNames = packageNames ?? new Dictionary<string, string>(StringComparer.Ordinal);
        _clock = clock ?? TimeProvider.System;
        Rebuild();
    }

    /// <summary>Rebuilt from the live settings lists every time they change.</summary>
    internal void Refresh() => Rebuild();

    private void Rebuild()
    {
        var settings = _settings.Current;
        var now = _clock.GetUtcNow();
        var byKind = new Dictionary<IgnoreKind, List<IgnoreListEntryViewModel>>
        {
            [IgnoreKind.Version] = [],
            [IgnoreKind.Package] = [],
            [IgnoreKind.Snoozed] = [],
            [IgnoreKind.Always] = [],
        };

        foreach (var key in settings.Excludes.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
        {
            var (packageKey, version) = SplitKey(key);
            settings.ExcludeInfo.TryGetValue(key, out var info);
            var kind = version is null ? IgnoreKind.Package : IgnoreKind.Version;
            var dateText = info is null ? null : string.Format(Loc["IgnoreSince"], FormatDate(info.Since));
            byKind[kind].Add(CreateEntry(kind, key, packageKey, version, info?.Name, info?.SourceId, dateText));
        }

        // A snooze past its due date is already gone for the table (it drops lazily), so it is not listed either.
        foreach (var (key, until) in settings.Snoozed.Where(e => e.Value > now).OrderBy(e => e.Key, StringComparer.OrdinalIgnoreCase))
        {
            var (packageKey, version) = SplitKey(key);
            byKind[IgnoreKind.Snoozed].Add(CreateEntry(IgnoreKind.Snoozed, key, packageKey, version, null, null,
                string.Format(Loc["IgnoreUntil"], FormatDate(until))));
        }

        foreach (var key in settings.AlwaysSelect.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
            byKind[IgnoreKind.Always].Add(CreateEntry(IgnoreKind.Always, key, key, null, null, null, null));

        Entries.Clear();
        Groups.Clear();
        foreach (var (kind, header) in new[]
                 {
                     (IgnoreKind.Version, Loc["IgnoreGroupVersions"]), (IgnoreKind.Package, Loc["IgnoreGroupPackages"]),
                     (IgnoreKind.Snoozed, Loc["IgnoreGroupSnoozed"]), (IgnoreKind.Always, Loc["IgnoreGroupAlways"]),
                 })
        {
            if (byKind[kind].Count == 0)
                continue;

            foreach (var entry in byKind[kind])
                Entries.Add(entry);
            Groups.Add(new IgnoreListGroupViewModel(header, byKind[kind]));
        }

        OnPropertyChanged(nameof(HasEntries));
        OnPropertyChanged(nameof(HasNoEntries));
        OnPropertyChanged(nameof(HasExcludes));
    }

    /// <summary>The version follows the LAST "@", and only one past the "source:" prefix: a scoped npm
    /// package ("npm:@angular/cli") starts its own name with one.</summary>
    private static (string PackageKey, string? Version) SplitKey(string key)
    {
        var atIndex = key.LastIndexOf('@');
        if (atIndex <= key.IndexOf(':') + 1)
            atIndex = -1;
        return atIndex >= 0 ? (key[..atIndex], key[(atIndex + 1)..]) : (key, null);
    }

    private IgnoreListEntryViewModel CreateEntry(
        IgnoreKind kind, string key, string packageKey, string? version, string? storedName, string? storedSource, string? dateText)
    {
        var known = _packageNames.TryGetValue(packageKey, out var name);
        var hasStoredName = !known && !string.IsNullOrWhiteSpace(storedName);
        var shownName = known ? name! : hasStoredName ? storedName! : packageKey;

        // The source reads from the key when the note has none ("winget:Git.Git" -> "winget").
        var colon = packageKey.IndexOf(':');
        var source = !string.IsNullOrWhiteSpace(storedSource) ? storedSource : colon > 0 ? packageKey[..colon] : null;
        var detail = string.Join(", ", new[] { source, dateText }.Where(part => !string.IsNullOrEmpty(part)));

        return new IgnoreListEntryViewModel(
            kind, key, shownName, version, known || hasStoredName, detail, kind != IgnoreKind.Always, Remove);
    }

    private static string FormatDate(DateTimeOffset date) =>
        date.ToLocalTime().ToString("d", CultureInfo.CurrentUICulture);

    private void Remove(IgnoreListEntryViewModel entry)
    {
        var settings = _settings.Current;
        var removed = entry.Kind switch
        {
            IgnoreKind.Snoozed => settings.Snoozed.Remove(entry.Key),
            IgnoreKind.Always => settings.AlwaysSelect.Remove(entry.Key),
            _ => settings.RemoveExclude(entry.Key),
        };
        if (!removed)
            return;

        _settings.SaveDeferred();
        Rebuild();
        Changed?.Invoke();
    }

    /// <summary>The confirmation says what removing does (the entries come back on the next search) and
    /// how many, with the button keeping its own short label.</summary>
    internal (string Headline, string Body, string ConfirmText) BuildRemoveAllConfirmation()
    {
        var count = ExcludeCount;
        return (count == 1 ? Loc["IgnoreListRemoveAllHeadlineOne"] : string.Format(Loc["IgnoreListRemoveAllHeadline"], count),
            Loc[count == 1 ? "IgnoreListRemoveAllBodyOne" : "IgnoreListRemoveAllBody"],
            Loc["IgnoreListRemoveAll"]);
    }

    /// <summary>Lifts every ignore (versions and packages). Postponed and always ticked entries are single choices with their own button and stay.</summary>
    [RelayCommand]
    private void RemoveAll()
    {
        if (ExcludeCount == 0)
            return;

        var (headline, body, confirmText) = BuildRemoveAllConfirmation();
        if (!Dialogs.Confirm(headline, body, confirmText: confirmText, destructive: true))
            return;

        _settings.Current.ClearExcludes();
        _settings.SaveDeferred();
        Rebuild();
        Changed?.Invoke();
    }

    /// <summary>One group of the dialog: a header and its rows.</summary>
    public sealed class IgnoreListGroupViewModel(string header, IReadOnlyList<IgnoreListEntryViewModel> entries)
    {
        public string Header { get; } = header;

        public IReadOnlyList<IgnoreListEntryViewModel> Entries { get; } = entries;
    }

    /// <summary>One row: a key of one of the four lists plus its resolved display name. Same
    /// callback-into-the-parent shape as <see cref="SettingsViewModel.ExcludedPathRow"/>.</summary>
    public sealed partial class IgnoreListEntryViewModel : ObservableObject
    {
        private readonly Action<IgnoreListEntryViewModel> _onRemove;

        public IgnoreKind Kind { get; }

        public string Key { get; }

        public string Name { get; }

        private readonly string? _version;

        public bool IsKnownPackage { get; }

        /// <summary>Source and date ("winget, since 5/3/2026"); empty when neither is known.</summary>
        public string DetailText { get; }

        public bool HasDetailText => DetailText.Length > 0;

        /// <summary>False for an "always ticked" entry: it is about the package, a version line would only mislead.</summary>
        public bool ShowVersion { get; }

        /// <summary>The exact version this entry covers, or the localized "all versions" for a
        /// whole-package entry.</summary>
        public string VersionText => _version ?? LocalizationService.Instance["IgnoreListAllVersions"];

        public IgnoreListEntryViewModel(
            IgnoreKind kind, string key, string name, string? version, bool isKnownPackage, string detailText, bool showVersion,
            Action<IgnoreListEntryViewModel> onRemove)
        {
            Kind = kind;
            Key = key;
            Name = name;
            _version = version;
            IsKnownPackage = isKnownPackage;
            DetailText = detailText;
            ShowVersion = showVersion;
            _onRemove = onRemove;
        }

        [RelayCommand]
        private void Remove() => _onRemove(this);
    }
}
