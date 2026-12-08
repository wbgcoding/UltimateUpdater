using System.Windows.Input;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Views.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>The cleanup window's keyboard shortcuts, checked on an offscreen window that is never shown.</summary>
[Collection("UiLanguage")]
[Trait("Layer", "UI")]
public class CleanupShortcutTests
{
    private static CleanupViewModel CreateViewModel()
    {
        var logging = new LoggingService();
        var settings = new SettingsService(logging, Path.Combine(TestTempRun.Create("wu-test-settings-"), "settings.json"));
        var history = new CleanupHistoryService(logging, Path.Combine(TestTempRun.Create("wu-test-history-"), "history.json"));
        var viewModel = new CleanupViewModel(new UltimateUpdater.Services.Cleanup.CleanupService(logging), logging, settings, history: history);
        WpfHarness.WaitForCleanupCatalog(viewModel);
        return viewModel;
    }

    private static KeyBinding? BindingFor(CleanupWindow window, Key key, ModifierKeys modifiers) =>
        window.InputBindings.OfType<KeyBinding>().FirstOrDefault(b => b.Key == key && b.Modifiers == modifiers);

    [Fact]
    public void F5_rescans_and_Ctrl_H_and_Ctrl_Enter_have_a_binding()
    {
        WpfHarness.OnUiThread(() =>
        {
            var viewModel = CreateViewModel();
            var window = new CleanupWindow(viewModel);

            // Offscreen, like every render test: the window is laid out, never shown. The XAML bindings of the key gestures resolve then.
            WpfHarness.RenderWindow(window, "cleanup-shortcuts", 900, 700);

            Assert.Same(viewModel.RescanCommand, BindingFor(window, Key.F5, ModifierKeys.None)?.Command);
            Assert.Same(CleanupWindow.ShowHistoryShortcut, BindingFor(window, Key.H, ModifierKeys.Control)?.Command);
            Assert.Same(CleanupWindow.CleanShortcut, BindingFor(window, Key.Return, ModifierKeys.Control)?.Command);
        });
    }

    [Fact]
    public void Ctrl_Enter_asks_for_the_confirmation_and_a_refusal_runs_nothing()
    {
        WpfHarness.OnUiThread(() =>
        {
            var viewModel = CreateViewModel();
            var item = viewModel.Items.First(i => i.Target.Kind != CleanupKind.Directories && i.Target.DefaultVisible);
            foreach (var other in viewModel.Items)
                other.IsSelected = false;

            item.IsSelected = true;
            var window = new CleanupWindow(viewModel);
            Assert.True(viewModel.CanClean);

            // The test harness answers every confirmation with "no".
            Assert.True(Dialogs.SuppressInteractiveDialogs);
            Assert.True(CleanupWindow.CleanShortcut.CanExecute(null, window));
            CleanupWindow.CleanShortcut.Execute(null, window);

            Assert.False(viewModel.IsCleaning);
            Assert.Equal(CleanupPhase.Choosing, viewModel.Phase);
            Assert.True(item.IsSelected);
            Assert.Empty(viewModel.History);
        });
    }

    [Fact]
    public void Ctrl_Enter_does_nothing_while_nothing_can_be_cleaned()
    {
        WpfHarness.OnUiThread(() =>
        {
            var viewModel = CreateViewModel();
            foreach (var item in viewModel.Items)
                item.IsSelected = false;

            var window = new CleanupWindow(viewModel);

            Assert.False(viewModel.CanClean);
            Assert.False(CleanupWindow.CleanShortcut.CanExecute(null, window));
        });
    }
}
