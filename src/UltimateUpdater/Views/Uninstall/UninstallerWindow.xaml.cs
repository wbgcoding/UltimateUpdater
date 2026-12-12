using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace UltimateUpdater.Views.Uninstall;

/// <summary>The uninstaller window. Unowned and independent like the cleanup window (see MainViewModel.ShowUninstaller); deliberately no DismissOnDeactivate, so working in the main window leaves it open.</summary>
public partial class UninstallerWindow
{
    private readonly UninstallerViewModel _viewModel;

    public UninstallerWindow(UninstallerViewModel viewModel)
    {
        InitializeComponent();
        WindowBackdropType = ThemeService.ActiveBackdrop;
        DataContext = viewModel;
        _viewModel = viewModel;
        viewModel.PickCsvPath = PickCsvPath;

        SourceInitialized += (_, _) => RestoreWindowSize();
        Closing += OnWindowClosing;

        void OnLanguageChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => viewModel.RefreshText();
        LocalizationService.Instance.PropertyChanged += OnLanguageChanged;
        Closed += (_, _) => LocalizationService.Instance.PropertyChanged -= OnLanguageChanged;

        Loaded += async (_, _) =>
        {
            try
            {
                if (viewModel.AllRows.Count == 0 && !viewModel.IsLoading)
                    await viewModel.OpenAsync();
            }
            catch (Exception ex)
            {
                // OpenAsync already catches everything it can; this is the second line of defence, since an exception in an async void continuation takes the whole app down.
                viewModel.Logging.Error("Uninstaller: the first list load faulted unexpectedly.", ex);
            }
        };

        void OnTaskbarFlash() { if (!IsActive) Behaviors.TaskbarProgress.Flash(this); }
        viewModel.TaskbarFlashRequested += OnTaskbarFlash;
        Closed += (_, _) => viewModel.TaskbarFlashRequested -= OnTaskbarFlash;

        viewModel.RowsRevealRequested += OnRowsReveal;
        Closed += (_, _) => viewModel.RowsRevealRequested -= OnRowsReveal;
        Closed += (_, _) => viewModel.DetachFromBackend();
        Closed += (_, _) => viewModel.StopWaitingForChange();

        // A run speaks through its progress window while that is open, so a screen reader does not hear it twice.
        void OnAnnouncement(string text, bool important)
        {
            if (!Application.Current.Windows.OfType<UninstallProgressWindow>().Any(w => w.IsLoaded && w.Source == viewModel))
                Announcer.Announce(this, text, important);
        }

        viewModel.Announcement += OnAnnouncement;
        Closed += (_, _) => viewModel.Announcement -= OnAnnouncement;

        DialogKeyboard.CloseOnEscape(this, viewModel.TryClearSearchOnEscape);
        TitleBarHelp.BindF1(this, HelpTopic.Uninstaller);
        PreviewKeyDown += OnWindowKeyDown;
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (e.Cancel)
            return;

        if (Application.Current is not App { IsExiting: true } && !_viewModel.CanCloseWindow())
        {
            e.Cancel = true;
            return;
        }

        SaveWindowSize();
    }

    private void OnHeaderSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged && DataContext is UninstallerViewModel viewModel)
            viewModel.SetTableWidth(e.NewSize.Width);
    }

    /// <summary>Ctrl+F puts the cursor in the search box, from anywhere in the window.</summary>
    private void OnWindowKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
        }
    }

    /// <summary>A suggestion's button asked to see rows: the view model already switched to their tab; scroll the first one into view once the list has laid out.</summary>
    private void OnRowsReveal(IReadOnlyList<UninstallRowViewModel> rows)
    {
        Dispatcher.InvokeAsync(
            () =>
            {
                if (rows.FirstOrDefault(row => RowList.Items.Contains(row)) is { } first)
                    RowList.ScrollIntoView(first);
            },
            System.Windows.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>
    /// A left click anywhere on a row (the box, the name, the empty space) toggles its tick; Shift+click ticks the range
    /// from the last click. Left unhandled, so the list still moves its keyboard focus to the row for Space.
    /// </summary>
    private void OnRowListMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not System.Windows.Controls.ListBox list || e.OriginalSource is not DependencyObject source)
            return;

        // A button inside a row (open Windows Settings) is its own click, not a tick of the row.
        if (IsInsideButton(source, list))
            return;

        var item = ItemsControl.ContainerFromElement(list, source) as ListBoxItem;
        if (item?.DataContext is not UninstallRowViewModel row)
            return;

        _viewModel.ClickRow(row, list.Items.OfType<UninstallRowViewModel>().ToList(), (Keyboard.Modifiers & ModifierKeys.Shift) != 0);
    }

    /// <summary>True when the click started inside a push button (the row's check box is no push button) between <paramref name="source"/> and the list.</summary>
    private static bool IsInsideButton(DependencyObject source, DependencyObject list)
    {
        for (DependencyObject? current = source; current is not null && !ReferenceEquals(current, list); current = Parent(current))
        {
            if (current is System.Windows.Controls.Button)
                return true;
        }

        return false;

        static DependencyObject? Parent(DependencyObject element) =>
            element is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                ? System.Windows.Media.VisualTreeHelper.GetParent(element)
                : LogicalTreeHelper.GetParent(element);
    }

    /// <summary>The row menu is about to open: the row re-checks what it can offer (the install folder).</summary>
    private void OnRowMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: UninstallRowViewModel row })
            row.RefreshMenuState();
    }

    /// <summary>Space ticks or unticks the focused row; Ctrl+A works like the header box.</summary>
    private void OnRowListKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (sender is not System.Windows.Controls.ListBox list)
            return;

        if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control)
        {
            _viewModel.SelectAllCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (e.Key != Key.Space)
            return;

        var focused = (Keyboard.FocusedElement as FrameworkElement)?.DataContext as UninstallRowViewModel
                      ?? list.SelectedItem as UninstallRowViewModel;
        if (focused is not null)
            _viewModel.ToggleRows([focused]);

        e.Handled = true;
    }
}
