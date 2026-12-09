using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.Automation;

namespace UltimateUpdater.ViewModels.Settings;

/// <summary>
/// Edits one <see cref="AutomationSchedule"/> of the settings in place: the kind, the hours of an interval, a time of
/// day, a weekday and the delay after sign-in. Every valid change is written to the model and reported through the
/// callback (which saves); an invalid time of day is shown as an error and never written.
/// </summary>
public sealed class AutomationScheduleViewModel : ObservableObject
{
    /// <summary>The offered interval lengths in hours. A stored length that is not offered is added to the list so the combo can show it.</summary>
    internal static readonly int[] IntervalHourChoices = [1, 3, 6, 12, 24, 48, 72, 168];

    /// <summary>The offered minutes of delay after sign-in.</summary>
    internal static readonly int[] LogonDelayChoices = [0, 5, 10, 15, 30, 60];

    private static readonly string[] TimeFormats = ["H:mm", "HH:mm"];

    private readonly AutomationSchedule _model;
    private readonly Action _changed;
    private readonly Func<DateTimeOffset?> _lastRun;
    private readonly Func<DateTimeOffset> _now;
    private string _timeText;
    private bool _timeInvalid;

    public AutomationScheduleViewModel(
        AutomationSchedule model, Action changed, Func<DateTimeOffset?>? lastRun = null, Func<DateTimeOffset>? now = null)
    {
        _model = model;
        _changed = changed;
        _lastRun = lastRun ?? (() => null);
        _now = now ?? (() => DateTimeOffset.Now);
        _timeText = TryParseTime(model.TimeOfDay, out var time) ? Format(time) : "08:00";

        KindOptions =
        [
            new(ScheduleKind.Off, () => Text("ScheduleKindOff")),
            new(ScheduleKind.Interval, () => Text("ScheduleKindInterval")),
            new(ScheduleKind.Daily, () => Text("ScheduleKindDaily")),
            new(ScheduleKind.Weekly, () => Text("ScheduleKindWeekly")),
            new(ScheduleKind.AtLogon, () => Text("ScheduleKindAtLogon")),
        ];

        IntervalOptions = IntervalHourChoices.Concat([model.IntervalHours]).Distinct().Order()
            .Select(hours => new ChoiceOption<int>(hours, () => IntervalText(hours))).ToList();
        LogonDelayOptions = LogonDelayChoices.Concat([model.LogonDelayMinutes]).Distinct().Order()
            .Select(minutes => new ChoiceOption<int>(minutes, () => LogonDelayText(minutes))).ToList();
        DayOptions = DaysFromFirstDayOfWeek()
            .Select(day => new ChoiceOption<DayOfWeek>(day, () => DayName(day))).ToList();
    }

    /// <summary>The texts of the editor (labels, tooltips) come from the resources; the editor binds them through here.</summary>
    public LocalizationService Loc => LocalizationService.Instance;

    public IReadOnlyList<ChoiceOption<ScheduleKind>> KindOptions { get; }

    public IReadOnlyList<ChoiceOption<int>> IntervalOptions { get; }

    public IReadOnlyList<ChoiceOption<int>> LogonDelayOptions { get; }

    /// <summary>The seven weekdays in the order the culture's calendar starts its week.</summary>
    public IReadOnlyList<ChoiceOption<DayOfWeek>> DayOptions { get; }

    public ScheduleKind Kind
    {
        get => _model.Kind;
        set
        {
            if (_model.Kind == value)
                return;

            _model.Kind = value;
            OnPropertyChanged();
            RaiseLayout();
            Saved();
        }
    }

    public int IntervalHours
    {
        get => _model.IntervalHours;
        set
        {
            if (_model.IntervalHours == value || value < 1)
                return;

            _model.IntervalHours = value;
            OnPropertyChanged();
            Saved();
        }
    }

    public DayOfWeek Day
    {
        get => _model.Day;
        set
        {
            if (_model.Day == value)
                return;

            _model.Day = value;
            OnPropertyChanged();
            Saved();
        }
    }

    public int LogonDelayMinutes
    {
        get => _model.LogonDelayMinutes;
        set
        {
            if (_model.LogonDelayMinutes == value || value < 0)
                return;

            _model.LogonDelayMinutes = value;
            OnPropertyChanged();
            Saved();
        }
    }

    /// <summary>The time of day as typed. A valid entry ("8:30" or "08:30") is stored as "HH:mm" and shown that way; anything else only raises <see cref="TimeInvalid"/>.</summary>
    public string TimeText
    {
        get => _timeText;
        set
        {
            value ??= string.Empty;
            if (!TryParseTime(value, out var time))
            {
                _timeText = value;
                OnPropertyChanged();
                SetTimeInvalid(true);
                return;
            }

            var formatted = Format(time);
            var changed = !string.Equals(_model.TimeOfDay, formatted, StringComparison.Ordinal);
            _timeText = formatted;
            _model.TimeOfDay = formatted;
            OnPropertyChanged();
            SetTimeInvalid(false);
            if (changed)
                Saved();
        }
    }

    /// <summary>True while the typed time of day is not a time; the editor then shows <see cref="TimeErrorText"/>.</summary>
    public bool TimeInvalid => _timeInvalid;

    public string TimeErrorText => _timeInvalid ? Text("ScheduleTimeInvalid") : string.Empty;

    public bool ShowInterval => Kind == ScheduleKind.Interval;

    public bool ShowTime => Kind is ScheduleKind.Daily or ScheduleKind.Weekly;

    public bool ShowDay => Kind == ScheduleKind.Weekly;

    public bool ShowLogonDelay => Kind == ScheduleKind.AtLogon;

    /// <summary>"Next run: ..." for every kind but Off; empty for Off.</summary>
    public string NextRunText
    {
        get
        {
            switch (Kind)
            {
                case ScheduleKind.Off:
                    return string.Empty;
                case ScheduleKind.AtLogon:
                    return Text("ScheduleNextRunAtLogon");
            }

            var now = _now();
            if (AutomationScheduleCalculator.NextDue(_model, _lastRun(), now, null) is not { } due)
                return string.Empty;

            return string.Format(Text("ScheduleNextRun"), Display(due < now ? now : due));
        }
    }

    /// <summary>"Last run: ..." or "Not run yet"; empty for Off.</summary>
    public string LastRunText
    {
        get
        {
            if (Kind == ScheduleKind.Off)
                return string.Empty;

            return _lastRun() is { } last
                ? string.Format(Text("ScheduleLastRun"), Display(last))
                : Text("ScheduleNeverRun");
        }
    }

    /// <summary>The one line under the editor: next and last run.</summary>
    public string StatusText
    {
        get
        {
            var next = NextRunText;
            var last = LastRunText;
            return next.Length == 0 ? last : last.Length == 0 ? next : next + "  " + last;
        }
    }

    /// <summary>Re-raises every text that comes from the resources or the culture's calendar, after a language switch.</summary>
    internal void RefreshLocalization()
    {
        foreach (var option in KindOptions)
            option.RefreshDisplay();
        foreach (var option in IntervalOptions)
            option.RefreshDisplay();
        foreach (var option in LogonDelayOptions)
            option.RefreshDisplay();
        foreach (var option in DayOptions)
            option.RefreshDisplay();

        OnPropertyChanged(nameof(TimeErrorText));
        OnPropertyChanged(nameof(NextRunText));
        OnPropertyChanged(nameof(LastRunText));
        OnPropertyChanged(nameof(StatusText));
    }

    /// <summary>The same parsing the editor uses: "H:mm" or "HH:mm", nothing else.</summary>
    internal static bool TryParseTime(string? text, out TimeOnly time) =>
        TimeOnly.TryParseExact(text?.Trim(), TimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out time);

    private static string Format(TimeOnly time) => time.ToString("HH:mm", CultureInfo.InvariantCulture);

    private static string Text(string key) => LocalizationService.Instance[key];

    private static string Display(DateTimeOffset moment) =>
        moment.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);

    private static string IntervalText(int hours) => hours switch
    {
        1 => Text("ScheduleEveryHour"),
        48 => string.Format(Text("ScheduleEveryDays"), 2),
        72 => string.Format(Text("ScheduleEveryDays"), 3),
        168 => string.Format(Text("ScheduleEveryDays"), 7),
        _ => string.Format(Text("ScheduleEveryHours"), hours),
    };

    private static string LogonDelayText(int minutes) =>
        minutes == 0 ? Text("ScheduleLogonNow") : string.Format(Text("ScheduleLogonDelay"), minutes);

    private static string DayName(DayOfWeek day) => CultureInfo.CurrentUICulture.DateTimeFormat.DayNames[(int)day];

    private static IEnumerable<DayOfWeek> DaysFromFirstDayOfWeek()
    {
        var first = (int)CultureInfo.CurrentUICulture.DateTimeFormat.FirstDayOfWeek;
        for (var offset = 0; offset < 7; offset++)
            yield return (DayOfWeek)((first + offset) % 7);
    }

    private void SetTimeInvalid(bool value)
    {
        if (_timeInvalid == value)
            return;

        _timeInvalid = value;
        OnPropertyChanged(nameof(TimeInvalid));
        OnPropertyChanged(nameof(TimeErrorText));
    }

    private void RaiseLayout()
    {
        OnPropertyChanged(nameof(ShowInterval));
        OnPropertyChanged(nameof(ShowTime));
        OnPropertyChanged(nameof(ShowDay));
        OnPropertyChanged(nameof(ShowLogonDelay));
    }

    private void Saved()
    {
        OnPropertyChanged(nameof(NextRunText));
        OnPropertyChanged(nameof(LastRunText));
        OnPropertyChanged(nameof(StatusText));
        _changed();
    }
}
