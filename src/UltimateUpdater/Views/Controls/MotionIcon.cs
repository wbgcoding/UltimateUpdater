using System.ComponentModel;
using System.Windows;
using System.Windows.Media.Animation;

namespace UltimateUpdater.Views.Controls;

/// <summary>
/// Base of the two moving icons (broom while a cleanup runs, trash can while an uninstall runs): one
/// storyboard started and stopped by <see cref="IsAnimating"/>, held by <see cref="IsHeld"/> and by a
/// hidden or minimised window, and not started at all when Windows has animations off. A subclass only
/// says what moves, in <see cref="BuildMotion"/>.
///
/// The storyboard is begun controllable on this control, so a pause, a resume and a stop each apply to
/// every moving part at once. Its animations address the part ELEMENT with a full property path, never a
/// transform directly (a storyboard target set to a Freezable is accepted and then never applied).
/// </summary>
public abstract class MotionIcon : System.Windows.Controls.UserControl
{
    /// <summary>The frame rate of the endless motion. Ambient, not something to watch frame by frame.</summary>
    protected const int LoopFrameRate = 30;

    /// <summary>The frame rate of the one-shot settle that ends a run.</summary>
    protected const int SettleFrameRate = 60;

    public static readonly DependencyProperty IsAnimatingProperty = DependencyProperty.Register(
        nameof(IsAnimating), typeof(bool), typeof(MotionIcon),
        new PropertyMetadata(false, (d, e) => ((MotionIcon)d).OnIsAnimatingChanged((bool)e.NewValue)));

    public static readonly DependencyProperty IsHeldProperty = DependencyProperty.Register(
        nameof(IsHeld), typeof(bool), typeof(MotionIcon),
        new PropertyMetadata(false, (d, _) => ((MotionIcon)d).ApplyPause()));

    public static readonly DependencyProperty IconSizeProperty = DependencyProperty.Register(
        nameof(IconSize), typeof(double), typeof(MotionIcon),
        new PropertyMetadata(24d, (d, e) =>
        {
            var icon = (MotionIcon)d;
            icon.Width = icon.Height = (double)e.NewValue;
        }));

    private Storyboard? _running;
    private bool _settling;
    private bool _paused;
    private bool _windowHidden;
    private Window? _window;
    private bool _watchingMotionPreference;

    protected MotionIcon()
    {
        Focusable = false;
        IsHitTestVisible = false;
        Width = Height = 24;
        Loaded += (_, _) =>
        {
            WatchMotionPreference();
            AttachWindow();
            SyncWindowVisibility();
            if (IsAnimating)
                StartLoop();
        };
        Unloaded += (_, _) =>
        {
            UnwatchMotionPreference();
            DetachWindow();
            Halt();
        };
    }

    /// <summary>True while the run the icon stands for is going; false lets it settle into its rest pose.</summary>
    public bool IsAnimating
    {
        get => (bool)GetValue(IsAnimatingProperty);
        set => SetValue(IsAnimatingProperty, value);
    }

    /// <summary>True while that run is held on purpose: the icon freezes where it is and carries on from there. Not a stop: nothing settles.</summary>
    public bool IsHeld
    {
        get => (bool)GetValue(IsHeldProperty);
        set => SetValue(IsHeldProperty, value);
    }

    /// <summary>Width and height in device independent pixels; the drawing is a 24 unit box scaled to it.</summary>
    public double IconSize
    {
        get => (double)GetValue(IconSizeProperty);
        set => SetValue(IconSizeProperty, value);
    }

    /// <summary>The running storyboard (the endless motion or the settle), or null when the icon stands at rest.</summary>
    internal Storyboard? Clock => _running;

    /// <summary>True while the one-shot settle runs.</summary>
    internal bool IsSettling => _settling;

    /// <summary>
    /// Builds the storyboard of the moving parts. <paramref name="settle"/> false: the endless motion
    /// (30 fps, forever). True: a one-shot from wherever every part is right now to its rest pose
    /// (60 fps); it is called while the endless motion still holds the parts, so the current values can be
    /// read. Null when nothing needs to move.
    /// </summary>
    protected abstract Storyboard? BuildMotion(bool settle);

    /// <summary>The window hid, minimised or came back. Called by the window's events and directly by tests, which cannot raise a real state change on a window never shown.</summary>
    internal void ApplyWindowVisibility(bool visible)
    {
        _windowHidden = !visible;
        ApplyPause();
    }

    /// <summary>Takes the motion off at once, without a settle: every part is back on its own value. For a window closing.</summary>
    internal void Halt()
    {
        if (_running is not null)
        {
            _running.Remove(this);
            _running = null;
        }

        _settling = false;
        _paused = false;
    }

    /// <summary>True while the icon listens for the Windows animation setting: from Loaded to Unloaded, so the static event never keeps an unloaded icon alive.</summary>
    internal bool IsWatchingMotionPreference => _watchingMotionPreference;

    /// <summary>Follows the Windows "Show animations" setting while the icon is up: off takes the motion away at once, on starts it again when a run is going. Called by the system event and directly by tests.</summary>
    internal void ApplyMotionPreference()
    {
        if (!MotionPreference.AnimationsEnabled)
            Halt();
        else if (IsAnimating)
            StartLoop();
    }

    private void WatchMotionPreference()
    {
        if (_watchingMotionPreference)
            return;

        SystemParameters.StaticPropertyChanged += OnSystemParameterChanged;
        _watchingMotionPreference = true;
    }

    private void UnwatchMotionPreference()
    {
        if (!_watchingMotionPreference)
            return;

        SystemParameters.StaticPropertyChanged -= OnSystemParameterChanged;
        _watchingMotionPreference = false;
    }

    internal void OnSystemParameterChanged(object? sender, PropertyChangedEventArgs e)
    {
        // An empty name means "everything may have changed".
        if (!string.IsNullOrEmpty(e.PropertyName) && e.PropertyName != nameof(SystemParameters.ClientAreaAnimation))
            return;

        if (Dispatcher.CheckAccess())
            ApplyMotionPreference();
        else
            Dispatcher.BeginInvoke(ApplyMotionPreference);
    }

    private void OnIsAnimatingChanged(bool animating)
    {
        AttachWindow();

        if (animating)
            StartLoop();
        else
            Settle();
    }

    private void StartLoop()
    {
        // No clock at all with animations off: the static icon carries the state.
        if (!MotionPreference.AnimationsEnabled)
            return;

        if (_running is not null && !_settling)
            return;

        // A settle still running when the next run starts: the new motion takes over from the rest pose.
        Halt();

        var loop = BuildMotion(settle: false);
        if (loop is null)
            return;

        Timeline.SetDesiredFrameRate(loop, LoopFrameRate);
        _running = loop;
        loop.Begin(this, HandoffBehavior.SnapshotAndReplace, isControllable: true);
        _paused = false;
        ApplyPause();
    }

    private void Settle()
    {
        if (_running is null || _settling)
            return;

        var settle = BuildMotion(settle: true);

        // Taken off only after the settle was built: its start values are the loop's current ones.
        Halt();

        if (settle is null)
            return;

        Timeline.SetDesiredFrameRate(settle, SettleFrameRate);
        settle.Completed += (_, _) =>
        {
            if (ReferenceEquals(_running, settle))
                Halt();
        };

        _running = settle;
        _settling = true;
        settle.Begin(this, HandoffBehavior.SnapshotAndReplace, isControllable: true);
        _paused = false;
        ApplyPause();
    }

    /// <summary>One rule for both reasons: held on purpose or window out of sight pauses, and only when neither holds does it resume, so the two never resume each other's pause.</summary>
    private void ApplyPause()
    {
        if (_running is null)
            return;

        var shouldPause = IsHeld || _windowHidden;
        if (shouldPause == _paused)
            return;

        if (shouldPause)
            _running.Pause(this);
        else
            _running.Resume(this);

        _paused = shouldPause;
    }

    private void AttachWindow()
    {
        var window = Window.GetWindow(this);
        if (window is null || ReferenceEquals(window, _window))
            return;

        DetachWindow();
        _window = window;
        window.IsVisibleChanged += OnWindowVisibleChanged;
        window.StateChanged += OnWindowStateChanged;

        // A window that has not been shown yet (the main window started into the tray) is out of sight too: a run starting meanwhile must not animate unseen.
        SyncWindowVisibility();
    }

    private void DetachWindow()
    {
        if (_window is null)
            return;

        _window.IsVisibleChanged -= OnWindowVisibleChanged;
        _window.StateChanged -= OnWindowStateChanged;
        _window = null;
    }

    private void OnWindowVisibleChanged(object? sender, DependencyPropertyChangedEventArgs e) => SyncWindowVisibility();

    private void OnWindowStateChanged(object? sender, EventArgs e) => SyncWindowVisibility();

    private void SyncWindowVisibility()
    {
        if (_window is { } window)
            ApplyWindowVisibility(window.IsVisible && window.WindowState != WindowState.Minimized);
    }
}
