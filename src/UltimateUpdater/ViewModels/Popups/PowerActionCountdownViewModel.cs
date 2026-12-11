using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace UltimateUpdater.ViewModels.Popups;

/// <summary>Backs the countdown window: counts <see cref="PowerActionPrompt.Countdown"/> down once a second and raises <see cref="Finished"/> exactly once, with true when the action should run (the time ran out or "now" was clicked) and false when it was cancelled.</summary>
public sealed partial class PowerActionCountdownViewModel : ObservableObject, IDisposable
{
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private DateTimeOffset _deadline;
    private ITimer? _timer;
    private bool _finished;

    /// <summary>Does not tick yet: the clock runs from <see cref="Start"/>, which the window calls once it is on screen, so the time the user sees is the full countdown.</summary>
    public PowerActionCountdownViewModel(PowerAction action, string reason, TimeProvider time)
    {
        Kind = action;
        Reason = reason;
        _time = time;
        _deadline = time.GetUtcNow() + PowerActionPrompt.Countdown;
        Remaining = PowerActionPrompt.Countdown;
    }

    /// <summary>The answer once it is given (true = go ahead, false = cancelled), null while open. A window that subscribes late reads it instead of waiting for an event it missed.</summary>
    public bool? Outcome { get; private set; }

    /// <summary>Sets the deadline to the full countdown from now and starts the one-second clock. Does nothing twice or after an answer.</summary>
    public void Start()
    {
        lock (_gate)
        {
            if (_finished || _timer is not null)
                return;

            _deadline = _time.GetUtcNow() + PowerActionPrompt.Countdown;
            Remaining = PowerActionPrompt.Countdown;
            _timer = _time.CreateTimer(_ => Tick(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        }

        OnPropertyChanged(string.Empty);
    }

    public LocalizationService Loc => LocalizationService.Instance;

    public PowerAction Kind { get; }

    public string Reason { get; }

    /// <summary>Raised once: true = go ahead, false = cancelled. May come from a timer thread; a window marshals it itself.</summary>
    public event Action<bool>? Finished;

    /// <summary>Time left, never negative.</summary>
    public TimeSpan Remaining { get; private set; }

    /// <summary>Minutes and seconds as <c>m:ss</c>, with ASCII digits whatever the UI language, so the number never changes width by script.</summary>
    public string RemainingText
    {
        get
        {
            var seconds = (int)Math.Ceiling(Remaining.TotalSeconds);
            return string.Create(CultureInfo.InvariantCulture, $"{seconds / 60}:{seconds % 60:00}");
        }
    }

    public string TitleText => Loc[Kind == PowerAction.Restart ? "PowerActionTitleRestart" : "PowerActionTitleShutdown"];

    public string BodyText => string.Format(Loc[Kind == PowerAction.Restart ? "PowerActionBodyRestart" : "PowerActionBodyShutdown"], RemainingText);

    public string ReasonText => string.Format(Loc["PowerActionReason"], Reason);

    public string ConfirmText => Loc[Kind == PowerAction.Restart ? "PowerActionRestartNow" : "PowerActionShutdownNow"];

    /// <summary>Recomputes the time left from the clock and finishes at zero. The timer calls it; a review scene calls it by hand after moving its frozen clock.</summary>
    internal void Tick()
    {
        if (_finished)
            return;

        var left = _deadline - _time.GetUtcNow();
        Remaining = left > TimeSpan.Zero ? left : TimeSpan.Zero;
        OnPropertyChanged(string.Empty);

        if (Remaining == TimeSpan.Zero)
            Finish(true);
    }

    [RelayCommand]
    private void ConfirmNow() => Finish(true);

    [RelayCommand]
    private void Cancel() => Finish(false);

    private void Finish(bool execute)
    {
        lock (_gate)
        {
            if (_finished)
                return;

            _finished = true;
            Outcome = execute;
        }

        _timer?.Dispose();
        Finished?.Invoke(execute);
    }

    /// <summary>Stops the clock without answering; a window that closes by any other way calls <see cref="CancelCommand"/> first.</summary>
    public void Dispose() => _timer?.Dispose();
}
