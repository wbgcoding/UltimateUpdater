using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Uninstall;
using Binding = System.Windows.Data.Binding;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;
using Separator = System.Windows.Controls.Separator;

namespace UltimateUpdater.Views.Uninstall;

public partial class UninstallerWindow
{
    private void OnFilterButtonClick(object sender, RoutedEventArgs e) =>
        ColumnChooser.ShowMenu(FilterButton, BuildFilterMenu);

    private ContextMenu BuildFilterMenu()
    {
        var menu = new ContextMenu { Style = (Style)FindResource("RowContextMenu") };
        var loc = _viewModel.Loc;

        AddSuggestedEntries(menu);

        var risk = AddFilterSubmenu(menu, loc["UninstallerFilterRisk"]);
        AddRisk(risk, loc["CleanupRiskSafe"], CleanupRiskLevel.Safe);
        AddRisk(risk, loc["CleanupRiskConsidered"], CleanupRiskLevel.Considered);
        AddRisk(risk, loc["CleanupRiskRisky"], CleanupRiskLevel.Risky);

        var kind = AddFilterSubmenu(menu, loc["UninstallerFilterKind"]);
        AddKind(kind, loc["UninstallerFilterKindProgram"], UninstallEntryKind.Program);
        AddKind(kind, loc["UninstallerFilterKindStore"], UninstallEntryKind.StoreApp);

        AddCheck(menu, loc["UninstallerFilterLast30"], _viewModel.Filter.InstalledLast30Days,
            ticked => _viewModel.ApplyFilter(_viewModel.Filter with { InstalledLast30Days = ticked }));

        var size = AddFilterSubmenu(menu, loc["UninstallerFilterMinSize"]);
        var culture = CultureInfo.CurrentUICulture;
        var megabytes = loc["UninstallerFilterSizeMb"];
        var gigabytes = loc["UninstallerFilterSizeGb"];
        AddSizeChoice(size, loc["UninstallerFilterSizeOff"], null);
        AddSizeChoice(size, string.Format(culture, megabytes, 100), 100);
        AddSizeChoice(size, string.Format(culture, megabytes, 500), 500);
        AddSizeChoice(size, string.Format(culture, gigabytes, 1), 1024);
        AddSizeChoice(size, string.Format(culture, gigabytes, 5), 5120);

        menu.Items.Add(new Separator());
        AddSettingToggle(menu, nameof(UninstallerViewModel.HideUnavailableText), nameof(UninstallerViewModel.HideUnavailable));
        AddSettingToggle(menu, nameof(UninstallerViewModel.HideGamesText), nameof(UninstallerViewModel.HideGames));
        AddSettingToggle(menu, nameof(UninstallerViewModel.ShowSystemEntriesText), nameof(UninstallerViewModel.ShowSystemEntries));
        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem { Header = loc["UninstallerFilterClear"], Command = _viewModel.ClearFilterCommand });
        return menu;
    }

    /// <summary>The "Suggested" filter, and under it the clean-ups by kind: tick every suggestion of a kind, or hide the kind for good.</summary>
    private void AddSuggestedEntries(ContextMenu menu)
    {
        var loc = _viewModel.Loc;
        var culture = CultureInfo.CurrentUICulture;
        var kinds = _viewModel.SuggestionKinds;

        // Stays reachable while it is on, even when the last suggestion was just hidden, so it can be switched off.
        if (_viewModel.SuggestedCount > 0 || _viewModel.Filter.SuggestedOnly)
        {
            AddCheck(menu, string.Format(culture, loc["UninstallerFilterSuggested"], _viewModel.SuggestedCount), _viewModel.Filter.SuggestedOnly,
                ticked => _viewModel.ApplyFilter(_viewModel.Filter with { SuggestedOnly = ticked }));
        }

        if (kinds.Count > 0)
        {
            var cleanups = AddFilterSubmenu(menu, loc["UninstallerSuggestCleanups"]);
            foreach (var (kind, count) in kinds)
            {
                var label = string.Format(culture, loc[SuggestionKindKey(kind)], count);
                var select = new MenuItem { Header = label, ToolTip = loc["UninstallerSuggestSelectKind"] };
                select.Click += (_, _) => _viewModel.SelectSuggestionKind(kind);
                cleanups.Items.Add(select);

                var hide = new MenuItem { Header = loc["UninstallerSuggestHideKind"], ToolTip = label };
                hide.Click += (_, _) => _viewModel.HideSuggestionKind(kind);
                cleanups.Items.Add(hide);
                if (kind != kinds[^1].Kind)
                    cleanups.Items.Add(new Separator());
            }
        }

        var sensitivity = AddFilterSubmenu(menu, loc["UninstallerSensitivity"]);
        AddSensitivityChoice(sensitivity, loc["UninstallerSensitivityCareful"], UninstallSuggestionSensitivity.Careful);
        AddSensitivityChoice(sensitivity, loc["UninstallerSensitivityNormal"], UninstallSuggestionSensitivity.Normal);
        AddSensitivityChoice(sensitivity, loc["UninstallerSensitivityEager"], UninstallSuggestionSensitivity.Eager);
        menu.Items.Add(new Separator());
    }

    private void AddSensitivityChoice(MenuItem menu, string label, UninstallSuggestionSensitivity level)
    {
        var item = NewCheckItem();
        item.Header = label;
        item.IsChecked = _viewModel.SuggestionSensitivity == level;
        item.Click += (_, _) =>
        {
            _viewModel.SetSuggestionSensitivity(level);
            foreach (var choice in menu.Items.OfType<MenuItem>())
                choice.IsChecked = ReferenceEquals(choice, item);
        };
        menu.Items.Add(item);
    }

    private static string SuggestionKindKey(UninstallSuggestionKind kind) => kind switch
    {
        UninstallSuggestionKind.DuplicateInstall => "UninstallerSuggestKindDuplicate",
        UninstallSuggestionKind.EmptyEntry => "UninstallerSuggestKindEmpty",
        _ => "UninstallerSuggestKindUnused",
    };

    private MenuItem AddFilterSubmenu(ContextMenu menu, string title)
    {
        var item = new MenuItem { Header = title, Style = (Style)FindResource("RowSubmenuItem") };
        menu.Items.Add(item);
        return item;
    }

    private void AddRisk(MenuItem menu, string label, CleanupRiskLevel risk) =>
        AddCheck(menu, label, _viewModel.Filter.Risks.Contains(risk),
            ticked => _viewModel.ApplyFilter(_viewModel.Filter with { Risks = WithCheck(_viewModel.Filter.Risks, risk, ticked) }));

    private void AddKind(MenuItem menu, string label, UninstallEntryKind kind) =>
        AddCheck(menu, label, _viewModel.Filter.Kinds.Contains(kind),
            ticked => _viewModel.ApplyFilter(_viewModel.Filter with { Kinds = WithCheck(_viewModel.Filter.Kinds, kind, ticked) }));

    private void AddSizeChoice(MenuItem menu, string label, long? megabytes)
    {
        var item = NewCheckItem();
        item.Header = label;
        item.IsChecked = _viewModel.Filter.MinSizeMegabytes == megabytes;
        item.Click += (_, _) =>
        {
            if (_viewModel.Filter.MinSizeMegabytes != megabytes)
                _viewModel.ApplyFilter(_viewModel.Filter with { MinSizeMegabytes = megabytes });

            foreach (var choice in menu.Items.OfType<MenuItem>())
                choice.IsChecked = ReferenceEquals(choice, item);
        };
        menu.Items.Add(item);
    }

    private void AddSettingToggle(ContextMenu menu, string headerPath, string valuePath)
    {
        var item = NewCheckItem();
        item.SetBinding(HeaderedItemsControl.HeaderProperty, new Binding(headerPath) { Source = _viewModel });
        item.SetBinding(MenuItem.IsCheckedProperty, new Binding(valuePath) { Source = _viewModel, Mode = BindingMode.TwoWay });
        menu.Items.Add(item);
    }

    private static void AddCheck(ItemsControl menu, string label, bool isChecked, Action<bool> apply)
    {
        var item = NewCheckItem();
        item.Header = label;
        item.IsChecked = isChecked;
        item.Click += (_, _) => apply(item.IsChecked);
        menu.Items.Add(item);
    }

    private static MenuItem NewCheckItem() => new() { IsCheckable = true, StaysOpenOnClick = true };

    private static IReadOnlySet<T> WithCheck<T>(IReadOnlySet<T> current, T value, bool ticked)
    {
        var updated = new HashSet<T>(current);
        if (ticked)
            updated.Add(value);
        else
            updated.Remove(value);

        return updated;
    }
}
