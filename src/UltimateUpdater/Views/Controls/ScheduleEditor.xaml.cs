using System.Windows.Input;

namespace UltimateUpdater.Views.Controls;

/// <summary>
/// Edits one automation schedule: kind, interval, weekday, time of day and delay after sign-in. The data context is
/// an <c>AutomationScheduleViewModel</c>; the control holds no state of its own.
/// </summary>
public partial class ScheduleEditor
{
    public ScheduleEditor()
    {
        InitializeComponent();

        // A time typed right before the window closes is committed, not dropped (Escape or a click on the main
        // window closes the settings without any LostFocus).
        Unloaded += (_, _) => CommitTime();
        TimeBox.KeyDown += OnTimeBoxKeyDown;
    }

    private void OnTimeBoxKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Return)
            CommitTime();
    }

    private void CommitTime() => TimeBox.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)?.UpdateSource();
}
