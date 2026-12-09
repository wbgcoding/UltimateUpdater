using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Data;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Models;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.Sources;

namespace UltimateUpdater.ViewModels.Main;

// Sorting of the main table: the active column, direction, header glyphs and tooltips.
public partial class MainViewModel
{
    /// <summary>Which column the table is sorted by within each category group, and the direction.</summary>
    [ObservableProperty]
    private string sortColumn = "name";

    [ObservableProperty]
    private bool sortDescending;

    /// <summary>Clicking a column header sorts by it; clicking the active column flips the direction. Each column has a default direction: names A to Z, dates and sizes largest or newest first.</summary>
    [RelayCommand]
    private void SortBy(string? column)
    {
        if (string.IsNullOrEmpty(column))
            return;

        if (column == SortColumn)
            SortDescending = !SortDescending;
        else
        {
            SortColumn = column;
            SortDescending = column is "date" or "size";   // newest / largest first by default
        }

        ApplySort();
        RefreshSortGlyphs();
    }

    private void ApplySort()
    {
        var key = SortColumn switch
        {
            "date" => nameof(UpdateRowViewModel.SortDate),
            "size" => nameof(UpdateRowViewModel.SortSize),
            "version" => nameof(UpdateRowViewModel.SortVersion),
            "publisher" => nameof(UpdateRowViewModel.SortPublisher),
            _ => nameof(UpdateRowViewModel.Name),
        };
        var direction = SortDescending ? ListSortDirection.Descending : ListSortDirection.Ascending;

        UpdatesView.SortDescriptions.Clear();
        UpdatesView.SortDescriptions.Add(
            new SortDescription(GroupSortKey, ListSortDirection.Ascending));
        // Ignored rows sink to the bottom of their category (false sorts before true), whatever the column.
        UpdatesView.SortDescriptions.Add(
            new SortDescription(nameof(UpdateRowViewModel.IsIgnored), ListSortDirection.Ascending));
        var hasValue = SortColumn switch
        {
            "date" => nameof(UpdateRowViewModel.HasPublishDate),
            "size" => nameof(UpdateRowViewModel.HasDownloadSize),
            "version" => nameof(UpdateRowViewModel.HasVersions),
            "publisher" => nameof(UpdateRowViewModel.HasPublisher),
            _ => null,
        };
        if (hasValue is not null)
            UpdatesView.SortDescriptions.Add(new SortDescription(hasValue, ListSortDirection.Descending));
        UpdatesView.SortDescriptions.Add(new SortDescription(key, direction));
        // Many rows share a publisher: the name orders them within it.
        if (SortColumn == "publisher")
            UpdatesView.SortDescriptions.Add(new SortDescription(nameof(UpdateRowViewModel.Name), ListSortDirection.Ascending));
    }

    private void RefreshSortGlyphs()
    {
        OnPropertyChanged(nameof(NameSortGlyph));
        OnPropertyChanged(nameof(DateSortGlyph));
        OnPropertyChanged(nameof(PublisherSortGlyph));
        OnPropertyChanged(nameof(SizeSortGlyph));
        OnPropertyChanged(nameof(VersionSortGlyph));
    }

    /// <summary>Only the active column carries a mark; an inactive one stays empty, and the glyph slot keeps its width so the label never shifts.</summary>
    internal string GlyphFor(string column) =>
        SortColumn != column ? string.Empty : SortDescending ? " ▼" : " ▲";

    public string NameSortTooltip => SortTooltip("ColumnName");
    public string DateSortTooltip => SortTooltip("ColumnDate");
    public string PublisherSortTooltip => SortTooltip("ColumnPublisher");
    public string VersionSortTooltip => SortTooltip("ColumnVersion");
    public string SizeSortTooltip => SortTooltip("ColumnSize");

    private string SortTooltip(string columnKey) =>
        string.Format(LocalizationService.Instance["SortByTooltip"], LocalizationService.Instance[columnKey]);

    public string NameSortGlyph => GlyphFor("name");
    public string DateSortGlyph => GlyphFor("date");
    public string PublisherSortGlyph => GlyphFor("publisher");
    public string SizeSortGlyph => GlyphFor("size");
    public string VersionSortGlyph => GlyphFor("version");
}
