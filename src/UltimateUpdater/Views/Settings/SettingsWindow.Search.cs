using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using UltimateUpdater.Services.App;
using UltimateUpdater.Views.Behaviors;

namespace UltimateUpdater.Views.Settings;

/// <summary>The search box above the section list: it finds a setting by title or description, with typos
/// forgiven, and jumps to its card.</summary>
public partial class SettingsWindow
{
    private readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private IReadOnlyList<SettingsSearchEntry> _searchEntries = [];

    /// <summary>The entries built by the last <see cref="RebuildSearch"/>.</summary>
    internal IReadOnlyList<SettingsSearchEntry> SearchEntries => _searchEntries;

    private bool? _wideLayout;

    private void InitializeSearch()
    {
        _searchTimer.Tick += OnSearchTimerTick;
        Loaded += OnSearchWindowLoaded;
        Closed += OnSearchWindowClosed;
        PreviewKeyDown += OnSearchWindowKeyDown;
    }

    // The language subscription lives only while the window is shown: the service is a singleton, so a
    // window that never closes (an unshown one in a test, say) must not stay reachable through it.
    private void OnSearchWindowLoaded(object sender, RoutedEventArgs e)
    {
        LocalizationService.Instance.PropertyChanged -= SearchLanguageChanged;
        LocalizationService.Instance.PropertyChanged += SearchLanguageChanged;
        RebuildSearch();
    }

    private void OnSearchWindowClosed(object? sender, EventArgs e)
    {
        _searchTimer.Stop();
        _searchTimer.Tick -= OnSearchTimerTick;
        LocalizationService.Instance.PropertyChanged -= SearchLanguageChanged;
    }

    private void OnSearchTimerTick(object? sender, EventArgs e)
    {
        _searchTimer.Stop();
        // The box lost the focus within the debounce: the popup must not open under a field nobody is typing in.
        if (SettingsSearchBox.IsKeyboardFocusWithin)
            RefreshSearch();
    }

    // Ctrl+F is handled on the window so it works wherever the focus sits.
    private void OnSearchWindowKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            SettingsSearchBox.Focus();
            SettingsSearchBox.SelectAll();
            e.Handled = true;
        }
    }

    private void SearchLanguageChanged(object? sender, PropertyChangedEventArgs e) =>
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(RebuildSearch));

    /// <summary>The nav list takes its own column from <see cref="NavigationMinWidth"/>; narrower, it is hidden and the
    /// search box moves into a row of its own above the page, spanning the full width.</summary>
    private void ApplyNavigationLayout(double width)
    {
        var wide = width >= NavigationMinWidth;
        if (_wideLayout == wide)
            return;

        _wideLayout = wide;
        SettingsNav.Visibility = wide ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetColumnSpan(SettingsSearchHost, wide ? 1 : 2);
        SettingsSearchHost.Width = wide ? 180 : double.NaN;
        SettingsSearchHost.Margin = wide ? new Thickness(16, 8, 0, 4) : new Thickness(20, 8, 28, 4);
        Grid.SetRow(SettingsScroll, wide ? 1 : 2);
        Grid.SetRowSpan(SettingsScroll, wide ? 2 : 1);
    }

    internal void RebuildSearch()
    {
        _searchEntries = SettingsSearchIndexer.Build((DependencyObject)SettingsScroll.Content);
        if (SettingsSearchPopup.IsOpen)
            RefreshSearch();
    }

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        // Raised once while the XAML is still being loaded, before the popup exists.
        if (SettingsSearchPopup is null)
            return;

        _searchTimer.Stop();
        if (string.IsNullOrWhiteSpace(SettingsSearchBox.Text))
            SettingsSearchPopup.IsOpen = false;
        else
            _searchTimer.Start();
    }

    private void OnSearchLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        _searchTimer.Stop();
        SettingsSearchPopup.IsOpen = false;
    }

    internal void RefreshSearch()
    {
        var query = SettingsSearchBox.Text;
        if (string.IsNullOrWhiteSpace(query))
        {
            SettingsSearchPopup.IsOpen = false;
            return;
        }

        // A card that is not shown (the startup guard card until it ships) cannot be scrolled to.
        var shown = _searchEntries.Where(entry => entry.Anchor is not UIElement { Visibility: Visibility.Collapsed });
        var matches = SettingsSearchIndex.Search(shown, query);
        SettingsSearchResults.ItemsSource = matches;
        SettingsSearchResults.Visibility = matches.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        SettingsSearchEmpty.Visibility = matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SettingsSearchEmpty.Text = string.Format(LocalizationService.Instance["SettingsSearchNoResults"], query.Trim());
        SettingsSearchResults.SelectedIndex = matches.Count > 0 ? 0 : -1;
        SettingsSearchPopup.IsOpen = true;
    }

    /// <summary>Escape order: the open result list first, then the typed text, and only then the window.</summary>
    internal bool HandleSearchEscape()
    {
        _searchTimer.Stop();
        if (SettingsSearchPopup.IsOpen)
        {
            SettingsSearchPopup.IsOpen = false;
            return true;
        }

        if (!string.IsNullOrEmpty(SettingsSearchBox.Text))
        {
            SettingsSearchBox.Clear();
            return true;
        }

        return false;
    }

    private void OnSearchKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key is Key.Down or Key.Up && SettingsSearchPopup.IsOpen && SettingsSearchResults.Items.Count > 0)
        {
            var delta = e.Key == Key.Down ? 1 : -1;
            SettingsSearchResults.SelectedIndex = Math.Clamp(SettingsSearchResults.SelectedIndex + delta, 0, SettingsSearchResults.Items.Count - 1);
            SettingsSearchResults.ScrollIntoView(SettingsSearchResults.SelectedItem);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            // Enter inside the debounce: search now instead of ignoring the key.
            if (_searchTimer.IsEnabled)
            {
                _searchTimer.Stop();
                RefreshSearch();
            }

            if (SettingsSearchPopup.IsOpen)
            {
                OpenSearchResult();
                e.Handled = true;
            }
        }
    }

    private void OnSearchResultClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source
            && ItemsControl.ContainerFromElement(SettingsSearchResults, source) is ListBoxItem { DataContext: SettingsSearchEntry entry })
        {
            SettingsSearchResults.SelectedItem = entry;
            OpenSearchResult();
            e.Handled = true;
        }
    }

    private void OpenSearchResult()
    {
        if (SettingsSearchResults.SelectedItem is not SettingsSearchEntry { Anchor: Border card })
            return;

        SettingsSearchPopup.IsOpen = false;
        // A card inside a collapsed expander has to be opened before it can be brought into view.
        for (DependencyObject? node = card; node is not null; node = LogicalTreeHelper.GetParent(node))
        {
            if (node is Expander expander)
                expander.IsExpanded = true;
        }

        SettingsScroll.UpdateLayout();
        card.BringIntoView();

        // With animations switched off in Windows the card is just brought into view.
        if (SystemParameters.ClientAreaAnimation && AdornerLayer.GetAdornerLayer(card) is { } layer)
        {
            var flash = new SearchFlash(card);
            layer.Add(flash);
            var animation = new DoubleAnimation(1, 0, TimeSpan.FromSeconds(1.5));
            animation.Completed += (_, _) => layer.Remove(flash);
            flash.BeginAnimation(OpacityProperty, animation);
        }
    }

    /// <summary>An accent outline over the card the search jumped to; it fades out and never takes a click.</summary>
    private sealed class SearchFlash : Adorner
    {
        public SearchFlash(UIElement adorned) : base(adorned) => IsHitTestVisible = false;

        protected override void OnRender(DrawingContext drawingContext)
        {
            var brush = TryFindResource("AccentFillColorDefaultBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.DodgerBlue;
            var bounds = new Rect(1.5, 1.5, Math.Max(0, ActualWidth - 3), Math.Max(0, ActualHeight - 3));
            drawingContext.DrawRoundedRectangle(null, new System.Windows.Media.Pen(brush, 3), bounds, 5, 5);
        }
    }
}
