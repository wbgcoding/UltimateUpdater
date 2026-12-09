using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Services.App;

namespace UltimateUpdater.ViewModels.Main;

/// <summary>What the user picked in the restart question.</summary>
public enum RebootChoice
{
    /// <summary>Closed without an answer: nothing happens, the banner stays, no reminder.</summary>
    Later,

    /// <summary>Open the countdown now.</summary>
    Now,

    /// <summary>Remind in one hour.</summary>
    RemindInHour,

    /// <summary>Remind at 20:00 (tomorrow once it is past 19:00).</summary>
    RemindInEvening,
}

// The restart reminder: "in 1 hour" and "this evening" from the restart dialog and from the banner.
public partial class MainViewModel
{
    private RebootReminder? _rebootReminder;

    /// <summary>Test seam: replaces the three-choice dialog. Null in production, where <see cref="ShowRebootDialog"/> goes through <see cref="Dialogs.ConfirmThreeWay"/>. Wins over <see cref="RebootDialogOverride"/>.</summary>
    internal Func<IReadOnlyList<string>, RebootChoice>? RebootChoiceOverride { get; set; }

    /// <summary>"I will remind you at 20:00." while a reminder is set, empty otherwise; shown in the restart banner.</summary>
    [ObservableProperty]
    private string rebootReminderNote = string.Empty;

    /// <summary>True while the banner has a reminder note to show.</summary>
    public bool HasRebootReminderNote => RebootReminderNote.Length > 0;

    partial void OnRebootReminderNoteChanged(string value) => OnPropertyChanged(nameof(HasRebootReminderNote));

    /// <summary>When the pending reminder is due, null when none is set. For tests and the banner note.</summary>
    internal DateTimeOffset? RebootReminderDueAt => _rebootReminder?.DueAt;

    [RelayCommand]
    private void RemindRebootInHour() => SetRebootReminder(_clock.GetUtcNow() + RebootReminder.Hour);

    [RelayCommand]
    private void RemindRebootInEvening() =>
        SetRebootReminder(RebootReminder.EveningAfter(_clock.GetUtcNow(), _clock.LocalTimeZone));

    /// <summary>Applies the answer of the restart question. "Restart now" goes through the countdown first, the restart itself only follows its go ahead.</summary>
    private void ApplyRebootChoice(RebootChoice choice, IReadOnlyList<string> names)
    {
        switch (choice)
        {
            case RebootChoice.Now:
                _ = Background.Run(RestartNowAsync(names, Application.Current?.MainWindow), _logging, "restart now");
                break;
            case RebootChoice.RemindInHour:
                RemindRebootInHour();
                break;
            case RebootChoice.RemindInEvening:
                RemindRebootInEvening();
                break;
        }
    }

    private void SetRebootReminder(DateTimeOffset due)
    {
        _rebootReminder ??= new RebootReminder(_clock);

        // Not kept across an app restart: Windows itself keeps reminding about a pending restart, so a saved timer would only nag twice.
        _rebootReminder.Schedule(due, OnRebootReminderDue);

        var local = TimeZoneInfo.ConvertTime(due, _clock.LocalTimeZone);
        RebootReminderNote = string.Format(Loc["RebootRemindSet"], local.ToString("t", CultureInfo.CurrentCulture));
    }

    /// <summary>Runs on a timer thread: hops to the UI thread, then says it again.</summary>
    private void OnRebootReminderDue()
    {
        if (_dispatcher.CheckAccess())
            RaiseRebootReminder();
        else
            _dispatcher.BeginInvoke(RaiseRebootReminder);
    }

    private void RaiseRebootReminder()
    {
        RebootReminderNote = string.Empty;
        if (_rebootPendingCount == 0)
            return;

        _notifications.NotifyRebootNeeded(_rebootPendingCount);

        // A visible window shows the banner again; a hidden one gets the balloon only.
        if (IsMainWindowVisible())
            ShowRebootNotice(_rebootPendingCount);
    }
}
