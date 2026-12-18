using System.Windows;
using System.Windows.Media.Animation;

namespace UltimateUpdater.Views.Cleanup;

public partial class CleanupWindow
{
    private readonly CleanupViewModel _viewModel;

    /// <summary>The closing sequence (count-up, ring to success, check mark): one storyboard on <see cref="FinishProgress"/>, begun once the ring has reached its end. Held and let go with the run, and taken off when the dialog closes or a run starts.</summary>
    private Storyboard? _finish;

    /// <summary>Whether the run was going the last time the phase changed, so the end of one can be told from any other phase change.</summary>
    private bool _wasCleaning;

    /// <summary>Set the moment this window closes; checked after the one <c>await</c> in the <c>Loaded</c> handler, so a window closed while its catalogue loaded never starts (or re-triggers elevation for) a scan nobody can see, nor races a fresh window opened onto the same, reused view model.</summary>
    private bool _closed;

    /// <summary>The ring's arc in percent, as drawn. Setting it puts the ring on that value at once (a window opened onto a run under way, a render test); the run itself moves the ring through its target (see <see cref="SyncRing"/>).</summary>
    public double DisplayPercent
    {
        get => Ring.Value;
        set => Ring.Snap(value);
    }

    /// <summary>How far the closing sequence has come, 0-1: the one value the finish storyboard animates. The count-up of the figure, the ring turning green and the check mark drawing all derive from it, so they cannot drift apart. 1 is the settled finished picture, which is also what a window opened onto a finished run shows.</summary>
    public static readonly DependencyProperty FinishProgressProperty = DependencyProperty.Register(
        nameof(FinishProgress), typeof(double), typeof(CleanupWindow),
        new PropertyMetadata(0d, OnFinishProgressChanged));

    public double FinishProgress
    {
        get => (double)GetValue(FinishProgressProperty);
        set => SetValue(FinishProgressProperty, value);
    }

    private static void OnFinishProgressChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is CleanupWindow window && e.NewValue is double progress)
            window.ApplyFinishProgress(progress);
    }

    /// <summary>The widest the freed figure may be: a chord of the ring's inside near its middle, with air to the track.</summary>
    private const double FigureMaxWidth = 150;

    private const double FigureMaxFont = 36;

    /// <summary>The text the figure's font size was fitted for, so the fit runs once per result and not once per frame.</summary>
    private string _fittedFor = string.Empty;

    /// <summary>The phase the ring was last told about, so a change of meaning is told apart from a change of value whichever notification arrives first.</summary>
    private CleanupPhase _ringPhase;

    /// <summary>The run has ended but the ring is still on its way to its end: the closing sequence starts when it gets there.</summary>
    private bool _finishPending;

    private void ApplyFinishProgress(double progress)
    {
        progress = Math.Clamp(progress, 0, 1);
        var neutral = _viewModel.FinishedFigureIsNeutral;
        var showsCheck = !neutral && !_viewModel.WasStopped;

        // Staged inside one clock: the figure counts up first, the ring turns to success while it does, the check draws last.
        static double EaseOut(double t) => 1 - Math.Pow(1 - t, 3);
        static double Smooth(double t) => t * t * (3 - 2 * t);

        FitFigure();
        FinishedStack.Opacity = Stage(progress, 0.04, 0.2);
        UpdateCenters(progress);
        ShowFreed((long)Math.Round(_viewModel.FreedBytes * EaseOut(Stage(progress, 0, 0.55))));
        Ring.Completion = neutral ? 0 : Smooth(Stage(progress, 0.1, 0.55));
        FinishedCheck.Progress = showsCheck ? EaseOut(Stage(progress, 0.5, 0.95)) : 0;
    }

    private static double Stage(double p, double from, double to) => Math.Clamp((p - from) / (to - from), 0, 1);

    /// <summary>
    /// The run's centre (broom and percentage) stays up for as long as the run is going and, once it has ended,
    /// until the closing sequence begins: the ring is still catching up to its end then, and the middle must not
    /// stand empty meanwhile. It crossfades out over the first moments of the closing sequence, as the figure
    /// fades in.
    /// </summary>
    private void UpdateCenters(double finishProgress)
    {
        var cleaning = _viewModel.IsCleaning;
        var lingering = _viewModel.IsFinished && Stage(finishProgress, 0, 0.12) < 1;
        RunCenter.Visibility = cleaning || lingering ? Visibility.Visible : Visibility.Collapsed;
        RunCenter.Opacity = cleaning ? 1 : 1 - Stage(finishProgress, 0, 0.12);
    }

    /// <summary>The percentage under the broom is the ring's own drawn value, so the number climbs with the arc instead of jumping to the run's figure. While the run has no percentage yet it stays out rather than reading a false 0%.</summary>
    private void ShowRunPercent()
    {
        var shown = Ring.ShownValue;
        RunPercent.Text = PercentFormat.Format(shown);
        RunPercent.Opacity = Ring.IsIndeterminate && shown < 1 ? 0 : 1;
    }

    /// <summary>Sizes the figure so the longest result it can show ("+1023.9 MB" included) stays inside the ring, in the same tabular face it is drawn in.</summary>
    private void FitFigure()
    {
        var text = CleanupViewModel.FormatFreed(_viewModel.FreedBytes);
        if (text == _fittedFor)
            return;

        _fittedFor = text;
        var shown = FreedNumber.Text;
        FreedNumber.FontSize = FigureMaxFont;
        FreedNumber.Text = text;
        FreedNumber.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        var width = FreedNumber.DesiredSize.Width;
        FreedNumber.FontSize = width <= FigureMaxWidth ? FigureMaxFont : Math.Max(20, FigureMaxFont * FigureMaxWidth / width);
        FreedNumber.Text = shown;
    }

    /// <summary>The freed figure the finished ring shows, in bytes. Its own property so the count-up has something animatable to run on.</summary>
    public static readonly DependencyProperty DisplayFreedProperty = DependencyProperty.Register(
        nameof(DisplayFreed), typeof(double), typeof(CleanupWindow),
        new PropertyMetadata(0d, OnDisplayFreedChanged));

    private static void OnDisplayFreedChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is CleanupWindow window && window.FreedNumber is { } text && e.NewValue is double bytes)
            text.Text = CleanupViewModel.FormatFreed((long)bytes);
    }

    public double DisplayFreed
    {
        get => (double)GetValue(DisplayFreedProperty);
        set => SetValue(DisplayFreedProperty, value);
    }

    /// <summary>Puts a figure on the ring. Written here as well as in the changed callback: a DependencyProperty raises nothing for a value it already holds and this one defaults to 0, so a run that freed nothing (a repair-only run, one stopped at once, one where every target was empty) would otherwise leave the empty XAML default.</summary>
    private void ShowFreed(long bytes)
    {
        DisplayFreed = bytes;

        if (FreedNumber is { } text)
            text.Text = CleanupViewModel.FormatFreed(bytes);
    }

    public CleanupWindow(CleanupViewModel viewModel)
    {
        InitializeComponent();
        Resources.MergedDictionaries.OfType<Cleanup.CleanupTemplates>().Single().Logging = viewModel.Logging;
        WindowBackdropType = ThemeService.ActiveBackdrop;
        DataContext = viewModel;
        _viewModel = viewModel;
        _wasCleaning = viewModel.IsCleaning;
        WireCustomTasks();
        DialogSizing.FitToWorkArea(this);

        // Remembered size and place, else the default clamped to the screen the main window is on. Registered after FitToWorkArea, so it has the last word on the size.
        var declaredSize = new System.Windows.Size(Width, Height);
        SourceInitialized += (_, _) => WindowPlacementRestore.Apply(this, viewModel.Settings.Current.Ui.CleanupWindowPlacement, declaredSize);
        StateChanged += (_, _) =>
        {
            if (WindowState != WindowState.Minimized)
                _lastShownState = WindowState;
        };
        Closing += (_, _) =>
        {
            SavePlacement();
            StopMotion();
        };

        _ringPhase = viewModel.Phase;
        Ring.Snap(viewModel.RingPercent);
        Ring.IsHeld = viewModel.IsPaused;
        Ring.Arrived += OnRingArrived;
        Ring.ValueChanged += (_, _) => ShowRunPercent();
        ShowRunPercent();

        // The result figure is written, not bound, so it needs its starting value here: a window opened onto a finished run shows what it ended on. After that the run's notifications keep it in step and the closing count-up takes over.
        ShowFreed(viewModel.FreedBytes);

        // A window opened onto a finished run shows its settled picture, not the start of the closing sequence.
        FinishProgress = viewModel.IsFinished ? 1 : 0;
        ApplyFinishProgress(FinishProgress);

        // The window shows at once (IsCatalogLoading gates the detail list's loading state in XAML); the scan waits until the catalogue exists.
        Loaded += async (_, _) =>
        {
            try
            {
                await viewModel.CatalogReadyTask;
            }
            catch (Exception ex)
            {
                // CleanupViewModel.LoadCatalogAsync already catches everything; this is the second line of defence, since an exception in an async void continuation takes the whole app down. A gap in that guard degrades to a logged, closed catalogue state.
                viewModel.Logging.Error("Cleanup: the catalogue task faulted unexpectedly.", ex);

                // A window already closed by now may sit on a view model a fresh window reuses (see _closed); that window must not inherit an error state from a run it never saw.
                if (!_closed)
                    viewModel.CatalogLoadFailed = true;

                return;
            }

            OnCatalogReady();
        };

        // The window's first painted frame, catalogue load included; logged once.
        var firstFrameLogged = false;
        ContentRendered += (_, _) =>
        {
            if (firstFrameLogged)
                return;

            firstFrameLogged = true;
            viewModel.LogFirstFrame();
        };

        // Whether per-entry marking in the open detail lists is worth doing. Minimized counts as gone: IsVisible stays true for a minimized window. WindowClosed says the same for good.
        IsVisibleChanged += (_, _) => ReportVisibility();
        StateChanged += (_, _) => ReportVisibility();

        Closed += (_, _) =>
        {
            _closed = true;
            CleaningBroom.Halt();
            StopMotion();
            viewModel.WindowClosed();
        };

        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        Closed += (_, _) => viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        viewModel.ScrollToItemRequested += OnScrollToItemRequested;
        Closed += (_, _) => viewModel.ScrollToItemRequested -= OnScrollToItemRequested;
        HookThemeBrushes(viewModel);

        void OnAnnouncement(string text, bool important) => Announcer.Announce(this, text, important);
        viewModel.Announcement += OnAnnouncement;
        Closed += (_, _) => viewModel.Announcement -= OnAnnouncement;

        // Deliberately no DismissOnDeactivate: this is a window of its own beside the main one (see MainViewModel.ShowCleanup), so working in the main window, a new scan included, leaves it open.
        // Escape clears a search first (a held key must not then close the window), Ctrl+F jumps into the box.
        DialogKeyboard.CloseOnEscape(this, () =>
        {
            if (!viewModel.IsFilterActive || viewModel.SearchText.Length == 0)
                return false;

            viewModel.SearchText = string.Empty;
            return true;
        });
        CommandBindings.Add(new System.Windows.Input.CommandBinding(System.Windows.Input.ApplicationCommands.Find, (_, e) =>
        {
            CleanupSearchBox.Focus();
            CleanupSearchBox.SelectAll();
            e.Handled = true;
        }));
        RegisterShortcuts();
        TitleBarHelp.BindF1(this, HelpTopic.Cleanup);
    }

    /// <summary>Runs once the catalogue is ready, except when the window has already closed (<see cref="_closed"/>): starting a scan, or its elevation prompt, for a window nobody can see is not harmless, and a fresh window on the same reused view model must not race this stale continuation. Split out of <c>Loaded</c> so a test can drive it directly.</summary>
    private void OnCatalogReady()
    {
        if (_closed)
            return;

        // The ring starts where the work already is: it begins empty and only follows a change, so a window opened onto a run in progress would show a bare track.
        _ringPhase = _viewModel.Phase;
        Ring.Snap(_viewModel.RingPercent);
        _wasCleaning = _viewModel.IsCleaning;

        // The scan starts once the catalogue is ready, so figures fill in while the user reads, but not when the window was re-opened onto work already going: re-measuring would fight the deletion for the same files.
        if (_viewModel.IsCleaning)
            return;

        if (_viewModel.IsPrescanRunning)
            _ = FinishAfterPrescanAsync();
        else if (!_viewModel.IsScanning)
            _ = _viewModel.StartOpenScanAsync();
    }

    /// <summary>The window opened while the startup prescan was still measuring: it is left to finish (a second pass would fight it over the same folders), then the rest is measured.</summary>
    private async Task FinishAfterPrescanAsync()
    {
        await _viewModel.WaitForPrescanAsync();

        // Closed meanwhile: nothing to measure for a window nobody can see (see OnCatalogReady).
        if (_closed || _viewModel.IsBusy)
            return;

        await _viewModel.StartOpenScanAsync();
    }

    /// <summary>The state before a minimise, so a window minimised from maximised comes back maximised.</summary>
    private WindowState _lastShownState = WindowState.Normal;

    /// <summary>Remembers size, place and the maximised flag when the window closes; a window that was never shown has nothing to keep.</summary>
    private void SavePlacement()
    {
        if (!IsLoaded || WindowPlacementRestore.Capture(this, _lastShownState == WindowState.Maximized) is not { } placement)
            return;

        _viewModel.Settings.Current.Ui.CleanupWindowPlacement = placement;
        _viewModel.Settings.SaveDeferred();
    }

    private void ReportVisibility()
    {
        var visible = IsVisible && WindowState != WindowState.Minimized;
        _viewModel.IsWindowVisible = visible;
        ApplyFinishVisibility(visible);
    }

    /// <summary>True while the count-up is paused because the window is minimised or hidden, apart from the run's own pause (<see cref="CleanupViewModel.IsPaused"/>), so restoring never resumes an animation the user paused on purpose. The broom pauses itself (<see cref="MotionIcon"/>).</summary>
    private bool _pausedForVisibility;

    /// <summary>The count-up is ambient motion nobody sees while the dialog is minimised or hidden. Pausing never fights the run's own pause, and restoring never resumes a run the user paused (see the IsPaused branch of <see cref="OnViewModelPropertyChanged"/>).</summary>
    private void ApplyFinishVisibility(bool visible)
    {
        // Nobody sees the sweep of a minimised window: the ring stands on its target and takes no clock.
        Ring.IsSuspended = !visible;

        if (visible)
        {
            if (!_pausedForVisibility)
                return;

            _pausedForVisibility = false;

            if (_viewModel.IsPaused)
                return;

            _finish?.Resume(this);
        }
        else
        {
            if (_finish is null || _viewModel.IsPaused || _pausedForVisibility)
                return;

            _finish.Pause(this);
            _pausedForVisibility = true;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        // A held run holds its animation too: a count-up that keeps going while nothing is deleted says the opposite of the dialog. The broom holds itself through its IsHeld binding.
        if (e.PropertyName == nameof(CleanupViewModel.IsPaused))
        {
            Ring.IsHeld = _viewModel.IsPaused;

            if (_viewModel.IsPaused)
            {
                _finish?.Pause(this);
            }
            else if (!_pausedForVisibility)
            {
                // Still minimised or hidden: ApplyFinishVisibility resumes it once the window is visible, and must find the run's pause already lifted.
                _finish?.Resume(this);
            }

            return;
        }

        // The ring follows whichever of Phase and RingPercent is announced first; SyncRing tells a change of value from a change of meaning.
        if (e.PropertyName is nameof(CleanupViewModel.Phase) or nameof(CleanupViewModel.RingPercent) or "")
            SyncRing();

        // The run's own end, which is not the dialog closing: the broom settles through its IsAnimating binding, and once the ring has reached its end the freed figure counts up to its result.
        if (e.PropertyName == nameof(CleanupViewModel.Phase))
        {
            var ended = _wasCleaning && !_viewModel.IsCleaning;
            _wasCleaning = _viewModel.IsCleaning;

            if (_viewModel.IsFinished)
            {
                if (ended && MotionPreference.AnimationsEnabled)
                    PlayFinish();
                else
                    SettleFinish();
            }

            UpdateCenters(FinishProgress);

            // Out of sight: the taskbar button flashes until the window is back in front, and a minimised window gets the notice too.
            if (ended && _viewModel.IsFinished && !IsActive)
            {
                Behaviors.TaskbarProgress.Flash(this);
                _viewModel.NoteRunEndedOutOfSight(WindowState == WindowState.Minimized);
            }

            return;
        }

        if (e.PropertyName is nameof(CleanupViewModel.FreedText) or "")
        {
            // The count-up owns the figure while it runs; otherwise it follows the run.
            if (_finish is null)
                ShowFreed(_viewModel.FreedBytes);
        }
    }

    /// <summary>
    /// Hands the ring what the view model shows. A change of value is followed smoothly; a change of meaning
    /// (a run starting, the finished picture making way for the choice) restarts the ring from empty instead of
    /// letting the arc glide backwards. A run ending on its own end stays one continuous sweep.
    /// </summary>
    private void SyncRing()
    {
        var phase = _viewModel.Phase;
        var target = _viewModel.RingPercent;

        // No percentage yet: the ring shimmers so a long first step does not look stuck.
        Ring.IsIndeterminate = phase == CleanupPhase.Cleaning && target < 0.8;
        Ring.IsHeld = _viewModel.IsPaused;
        ShowRunPercent();

        if (phase != _ringPhase)
        {
            var finishing = _ringPhase == CleanupPhase.Cleaning && phase == CleanupPhase.Finished;
            _ringPhase = phase;

            // A new run, or back to choosing: the finished picture goes, at once and unfinished.
            if (phase != CleanupPhase.Finished)
            {
                StopFinish();
                FinishProgress = 0;
            }

            if (!finishing)
            {
                Ring.Restart(target);
                ShowRunPercent();
                UpdateCenters(FinishProgress);
                return;
            }
        }

        Ring.Target = target;
        UpdateCenters(FinishProgress);
    }

    private void OnRingArrived(object? sender, EventArgs e)
    {
        if (!_finishPending)
            return;

        _finishPending = false;
        BeginFinish();
    }

    /// <summary>Everything that moves for this window stops: the closing sequence and the ring's clock. Safe to call twice, and on a window that closes in the middle of either.</summary>
    private void StopMotion()
    {
        StopFinish();
        Ring.Stop();
    }

    /// <summary>The dialog moves by dragging its header, not just the title bar. Guarded: DragMove throws if the button is already up.</summary>
    private void OnHeaderDrag(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.ButtonState != System.Windows.Input.MouseButtonState.Pressed)
            return;

        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            _viewModel.Logging.Info("Cleanup dialog header drag: DragMove ignored, the button was already up.");
        }

        // The header band and the root both route here; without this the press bubbled to the root and started a second DragMove after the first ended, which throws.
        e.Handled = true;
    }

    /// <summary>The second confirmation. A cleanup never runs without it.</summary>
    private async void OnClean(object sender, RoutedEventArgs e)
    {
        var loc = LocalizationService.Instance;

        // On battery alone with a long step ticked: one question first; declining leaves everything as it was.
        if (!_viewModel.ConfirmBatteryBeforeRun())
            return;

        var (headline, warning) = _viewModel.BuildConfirmationTexts();
        var confirmed = Dialogs.Confirm(
            headline,
            $"{_viewModel.BuildConfirmationDetail()}\n\n{warning}",
            confirmText: loc["CleanupStart"],
            destructive: true);

        if (!confirmed)
            return;

        // A rotational-disk optimisation can run for hours; said before it starts, beside the red confirmation, since it applies only to some runs.
        if (_viewModel.HasSelectedHddDefragTarget)
            Dialogs.Warn(loc["DefragWarningTitle"], loc["DefragWarningBody"]);

        try
        {
            // Not awaited through the window's lifetime: the run belongs to the view model, which outlives this window so cleaning can carry on.
            await _viewModel.RunCleanupAsync();
        }
        catch (Exception ex)
        {
            // An exception in an async void handler would take the process down. The run already survives a single target failing, so anything arriving here is unexpected and belongs in front of the user; logged first so the stack is on record.
            _viewModel.Logging.Error("Cleanup run failed", ex);
            Dialogs.Error(loc["CleanupFailedHeadline"], details: ex.Message);
        }
    }

    /// <summary>Takes the closing sequence off, leaving the picture it was heading for: a finished run settles on its end state, anything else stays as it is.</summary>
    private void StopFinish()
    {
        _finishPending = false;
        _finish?.Stop(this);
        _finish?.Remove(this);
        _finish = null;

        if (_viewModel.IsFinished)
            SettleFinish();
    }

    /// <summary>The finished picture without the motion: the figure at its result, the ring green, the check drawn.</summary>
    private void SettleFinish()
    {
        if (FinishProgress >= 1)
            ApplyFinishProgress(1);
        else
            FinishProgress = 1;
    }

    /// <summary>The closing sequence: one storyboard, one value. It waits for the ring to reach its end, then the figure counts up, the ring turns to success and the check mark draws, in that order. Never two at once, and a run that starts or a window that closes takes it off.</summary>
    private void PlayFinish()
    {
        StopFinish();
        FinishProgress = 0;

        // The ring is still sweeping to its end: the figure appears only once it is there.
        if (!Ring.HasArrived)
        {
            _finishPending = true;
            return;
        }

        BeginFinish();
    }

    private void BeginFinish()
    {
        const int FinishMs = 1300;

        var finish = new Storyboard();
        Timeline.SetDesiredFrameRate(finish, 60);

        var run = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(FinishMs));
        Storyboard.SetTarget(run, this);
        Storyboard.SetTargetProperty(run, new PropertyPath(FinishProgressProperty));
        finish.Children.Add(run);

        finish.Completed += (_, _) =>
        {
            // The animation holds its end value; the local value takes over once it is removed.
            if (ReferenceEquals(_finish, finish))
            {
                FinishProgress = 1;
                StopFinish();
            }
        };

        _finish = finish;
        _finish.Begin(this, isControllable: true);

        // A run finishing while the window is minimised or hidden must not start its flourish unseen.
        if (_pausedForVisibility)
            _finish.Pause(this);
    }

    /// <summary>Opens the earlier-cleanups window on this dialog's own view model, which already holds the history. Non-modal, like HistoryWindow beside the main window.</summary>
    private void OnShowHistory(object sender, RoutedEventArgs e) => ShowHistoryWindow(expandNewest: false);

    /// <summary>The report of the run that just ended: the same window, with the newest entry unfolded.</summary>
    private void OnShowReport(object sender, RoutedEventArgs e) => ShowHistoryWindow(expandNewest: true);

    /// <summary>One history window per cleanup window: a second request brings the open one forward instead of stacking another.</summary>
    internal void ShowHistoryWindow(bool expandNewest)
    {
        var existing = OwnedWindows.OfType<CleanupHistoryWindow>().FirstOrDefault();
        if (existing is not null)
        {
            if (expandNewest)
                existing.ShowNewestRun();

            existing.Activate();
            return;
        }

        new CleanupHistoryWindow(_viewModel, expandNewest) { Owner = this }.Show();
    }
}
