using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Threading;

namespace UltimateUpdater.Views.Behaviors;

/// <summary>
/// The "?" in a window's title bar and the F1 key, both opening the help on the section of that window.
/// Put <c>ShowHelp="True"</c> and <c>behaviors:TitleBarHelp.Topic="Cleanup"</c> on the <c>ui:TitleBar</c>: WPF-UI draws the
/// button left of minimize (a title-bar button, so it shares the others' hover); this names it for the tooltip and for
/// screen readers and opens <see cref="HelpWindow.ShowFor"/> on a click. <see cref="BindF1"/> gives a window the key.
/// </summary>
public static class TitleBarHelp
{
    /// <summary>The name of the help button in WPF-UI's title bar template.</summary>
    internal const string HelpButtonPart = "PART_HelpButton";

    public static readonly DependencyProperty TopicProperty = DependencyProperty.RegisterAttached(
        "Topic", typeof(HelpTopic?), typeof(TitleBarHelp), new PropertyMetadata(null, OnTopicChanged));

    public static HelpTopic? GetTopic(DependencyObject element) => (HelpTopic?)element.GetValue(TopicProperty);

    public static void SetTopic(DependencyObject element, HelpTopic? value) => element.SetValue(TopicProperty, value);

    /// <summary>The help button of a title bar once its template is applied, else null.</summary>
    internal static FrameworkElement? FindHelpButton(Wpf.Ui.Controls.TitleBar bar) =>
        bar.Template?.FindName(HelpButtonPart, bar) as FrameworkElement;

    /// <summary>Makes F1 open the help on <paramref name="topic"/>, unless the window already binds F1 itself.</summary>
    public static void BindF1(Window window, HelpTopic topic)
    {
        if (window.InputBindings.OfType<KeyBinding>().Any(binding => binding.Key == Key.F1))
            return;

        window.InputBindings.Add(new KeyBinding(new OpenHelpCommand(topic), Key.F1, ModifierKeys.None));
    }

    private static void OnTopicChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Wpf.Ui.Controls.TitleBar bar || e.NewValue is not HelpTopic topic)
            return;

        bar.HelpClicked += (_, _) => HelpWindow.ShowFor(topic);

        // The template is applied with the first layout; a real window also reports Loaded. Either one names the button.
        bar.Loaded += (_, _) => Label(bar);
        bar.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => Label(bar));

        // The name follows the language: it is set in code, so it is renewed on a change. The change can be raised
        // on any thread (the elevated worker applies the language off the UI thread), so the bar's own thread renames it.
        System.ComponentModel.PropertyChangedEventHandler? onLanguage = null;
        onLanguage = (_, _) =>
        {
            if (bar.Dispatcher.HasShutdownStarted)
                LocalizationService.Instance.PropertyChanged -= onLanguage;
            else if (bar.Dispatcher.CheckAccess())
                Label(bar);
            else
                bar.Dispatcher.BeginInvoke(DispatcherPriority.Background, () => Label(bar));
        };
        LocalizationService.Instance.PropertyChanged += onLanguage;
        bar.Unloaded += (_, _) => LocalizationService.Instance.PropertyChanged -= onLanguage;
    }

    private static void Label(Wpf.Ui.Controls.TitleBar bar)
    {
        bar.ApplyTemplate();
        if (FindHelpButton(bar) is not { } button)
            return;

        var text = LocalizationService.Instance["HelpButtonTooltip"];
        button.ToolTip = text;
        AutomationProperties.SetName(button, text);
    }

    /// <summary>F1 of a window without a view model command for it: the same call as the title-bar button.</summary>
    private sealed class OpenHelpCommand(HelpTopic topic) : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }

        public bool CanExecute(object? parameter) => true;

        public void Execute(object? parameter) => HelpWindow.ShowFor(topic);
    }
}
