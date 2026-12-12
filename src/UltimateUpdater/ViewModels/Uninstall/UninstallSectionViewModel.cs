using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace UltimateUpdater.ViewModels.Uninstall;

/// <summary>The table's groups, in display order.</summary>
public enum UninstallSection
{
    /// <summary>Classic programs and Store apps.</summary>
    Programs,

    /// <summary>Packages of the dev package managers.</summary>
    Packages,
    Drivers,
    Updates,
}

/// <summary>
/// One tab of the uninstaller table: its rows as the search and the filter leave them, and how many it holds in all.
/// The tab is hidden while its kind has no entry on the machine at all; a search that empties it keeps it, with 0.
/// A system tab (drivers, Windows updates) also stays hidden until the system entries are shown, unless a row that is
/// ticked or part of a run still sits in it.
/// </summary>
public sealed partial class UninstallSectionViewModel : ObservableObject
{
    public UninstallSectionViewModel(UninstallSection kind, string titleKey)
    {
        Kind = kind;
        TitleKey = titleKey;
    }

    public UninstallSection Kind { get; }

    public string TitleKey { get; }

    public string Title => LocalizationService.Instance[TitleKey];

    /// <summary>The rows shown now: searched, filtered and sorted by the owner.</summary>
    public ObservableCollection<UninstallRowViewModel> Rows { get; } = [];

    public bool HasRows => Rows.Count > 0;

    /// <summary>Every entry of this kind, before search and filter. Set by the owner.</summary>
    public int TotalCount { get; private set; }

    /// <summary>Drivers and Windows updates: the tabs the "show system entries" switch controls.</summary>
    public bool IsSystemSection => Kind is UninstallSection.Drivers or UninstallSection.Updates;

    private bool _systemVisible;
    private bool _wasVisible;

    /// <summary>Whether the tab shows at all: the machine has entries of this kind, and a system tab is switched on or still holds a row in use.</summary>
    public bool IsVisible => TotalCount > 0 && (!IsSystemSection || _systemVisible || Rows.Count > 0);

    /// <summary>Entries of this tab the search matches but the hidden system switch keeps out; offered as a hint, never shown silently.</summary>
    public int HiddenMatchCount { get; private set; }

    /// <summary>The label of this tab's "matches in" button: the shown rows, or the rows the system switch hides.</summary>
    public string OtherMatchText => HiddenMatchCount > 0
        ? string.Format(System.Globalization.CultureInfo.CurrentCulture, LocalizationService.Instance["UninstallerSectionHiddenMatches"], HiddenMatchCount, Title)
        : Header;

    /// <summary>The number on the tab: the rows on show.</summary>
    public string CountText => Rows.Count.ToString(System.Globalization.CultureInfo.CurrentCulture);

    /// <summary>The tab's accessible name: title and count.</summary>
    public string Header => $"{Title} ({Rows.Count})";

    /// <summary>What a screen reader announces for the tab item.</summary>
    public override string ToString() => Header;

    /// <summary>The space the shown rows take together; empty when no row has a known size.</summary>
    public string TotalSizeText
    {
        get
        {
            var total = Rows.Sum(row => row.SizeBytes ?? 0);
            return total > 0 ? Services.Formatting.ByteSize.Format(total) : string.Empty;
        }
    }

    public bool HasTotalSize => TotalSizeText.Length > 0;

    /// <summary>True for the tab on show. Set through the owner's <see cref="UninstallerViewModel.ActiveSection"/>; the tab's radio button writes it too.</summary>
    [ObservableProperty]
    private bool isActive;

    /// <summary>Raised when the user picks this tab (its radio button set <see cref="IsActive"/>).</summary>
    internal Action<UninstallSectionViewModel>? Activated { get; set; }

    partial void OnIsActiveChanged(bool value)
    {
        if (value)
            Activated?.Invoke(this);
    }

    internal void SetTotalCount(int count)
    {
        if (TotalCount == count)
            return;

        TotalCount = count;
        OnPropertyChanged(nameof(TotalCount));
        RaiseVisibility();
    }

    /// <summary>Tells a system tab whether the system entries are switched on; other tabs ignore it.</summary>
    internal void SetSystemVisible(bool visible)
    {
        if (_systemVisible == visible)
            return;

        _systemVisible = visible;
        RaiseVisibility();
    }

    internal void SetHiddenMatchCount(int count)
    {
        if (HiddenMatchCount == count)
            return;

        HiddenMatchCount = count;
        OnPropertyChanged(nameof(HiddenMatchCount));
        OnPropertyChanged(nameof(OtherMatchText));
    }

    private void RaiseVisibility()
    {
        if (_wasVisible == IsVisible)
            return;

        _wasVisible = IsVisible;
        OnPropertyChanged(nameof(IsVisible));
    }

    /// <summary>
    /// Brings the shown rows to the given list by removing, moving and inserting only what differs, so the rows that stay
    /// keep their place (and the table its scroll position) while a fresh read is merged in.
    /// </summary>
    internal void Replace(IEnumerable<UninstallRowViewModel> rows)
    {
        var target = rows.ToList();
        var keep = new HashSet<UninstallRowViewModel>(target, ReferenceEqualityComparer.Instance);
        for (var i = Rows.Count - 1; i >= 0; i--)
        {
            if (!keep.Contains(Rows[i]))
                Rows.RemoveAt(i);
        }

        for (var i = 0; i < target.Count; i++)
        {
            if (i < Rows.Count && ReferenceEquals(Rows[i], target[i]))
                continue;

            var at = Rows.IndexOf(target[i]);
            if (at > i)
                Rows.Move(at, i);
            else
                Rows.Insert(i, target[i]);
        }

        RaiseState();
    }

    private void RaiseState()
    {
        OnPropertyChanged(nameof(HasRows));
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(Header));
        OnPropertyChanged(nameof(TotalSizeText));
        OnPropertyChanged(nameof(HasTotalSize));
        OnPropertyChanged(nameof(OtherMatchText));
        RaiseVisibility();
    }

    public void RefreshText()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Header));
        OnPropertyChanged(nameof(OtherMatchText));
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(TotalSizeText));
    }
}
