namespace UltimateUpdater.Models.Settings;

/// <summary>How often an automation job is due.</summary>
public enum ScheduleKind
{
    /// <summary>Never runs by itself.</summary>
    Off,

    /// <summary>Every <see cref="AutomationSchedule.IntervalHours"/> hours after the last run.</summary>
    Interval,

    /// <summary>Once a day at <see cref="AutomationSchedule.TimeOfDay"/>.</summary>
    Daily,

    /// <summary>Once a week on <see cref="AutomationSchedule.Day"/> at <see cref="AutomationSchedule.TimeOfDay"/>.</summary>
    Weekly,

    /// <summary>Once per Windows sign-in, <see cref="AutomationSchedule.LogonDelayMinutes"/> minutes after it.</summary>
    AtLogon,
}

/// <summary>When one automation job is due. Evaluated by <c>AutomationScheduleCalculator</c>.</summary>
public sealed class AutomationSchedule
{
    public ScheduleKind Kind { get; set; } = ScheduleKind.Off;

    /// <summary>Hours between runs for <see cref="ScheduleKind.Interval"/>; 1 to 720.</summary>
    public int IntervalHours { get; set; } = 24;

    /// <summary>Local time of day, invariant "HH:mm", for Daily and Weekly.</summary>
    public string TimeOfDay { get; set; } = "08:00";

    public DayOfWeek Day { get; set; } = DayOfWeek.Monday;

    /// <summary>Minutes after the sign-in for <see cref="ScheduleKind.AtLogon"/>; 0 to 240.</summary>
    public int LogonDelayMinutes { get; set; } = 10;
}

/// <summary>Whether a due automation asks first or just does its work.</summary>
public enum AutomationMode
{
    Ask,
    Automatic,
}

/// <summary>Conditions every automatic run honours; a run the user starts by hand ignores them.</summary>
public sealed class AutomationConditions
{
    public bool OnlyOnAc { get; set; }

    /// <summary>Skip while the active connection is metered. On by default: that is the connection this matters most for.</summary>
    public bool RespectMetered { get; set; } = true;

    /// <summary>Hold runs and messages back during a full-screen game, a presentation or "do not disturb".</summary>
    public bool QuietWhileBusy { get; set; } = true;
}

/// <summary>Settings of the automatic update run.</summary>
public sealed class AutoUpdateSettings
{
    public bool Enabled { get; set; }
    public AutomationMode Mode { get; set; } = AutomationMode.Ask;

    public AutomationSchedule Schedule { get; set; } = new() { Kind = ScheduleKind.Daily, TimeOfDay = "12:00" };

    /// <summary>Only the packages in <see cref="ListedKeys"/> are updated automatically.</summary>
    public bool OnlyListed { get; set; }

    /// <summary>Package keys in the <c>"{SourceId}:{Id}"</c> form of <c>InstallQueue.Key</c>.</summary>
    public List<string> ListedKeys { get; set; } = [];

    /// <summary>A package whose program is running is left for later.</summary>
    public bool SkipRunning { get; set; } = true;

    public bool OnlyCritical { get; set; }

    /// <summary>Sources taking part; empty means all.</summary>
    public List<string> SourceIds { get; set; } = [];

    /// <summary>Package keys never updated automatically.</summary>
    public List<string> ExcludedKeys { get; set; } = [];
}

/// <summary>A scheduled run of one saved cleanup profile.</summary>
public sealed class CleanupPlan
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string ProfileId { get; set; } = "";

    public AutomationSchedule Schedule { get; set; } = new()
    {
        Kind = ScheduleKind.Weekly,
        Day = DayOfWeek.Sunday,
        TimeOfDay = "10:00",
    };

    public AutomationMode Mode { get; set; } = AutomationMode.Ask;
    public bool Enabled { get; set; } = true;
}

/// <summary>A timer that runs one of the user's own tasks.</summary>
public sealed class CustomTaskTimer
{
    public string TaskId { get; set; } = "";
    public AutomationSchedule Schedule { get; set; } = new();
    public AutomationMode Mode { get; set; } = AutomationMode.Ask;
    public bool Enabled { get; set; } = true;
}

/// <summary>Everything about runs the app starts by itself: scan, updates, cleanup plans and own tasks.</summary>
public sealed class AutomationSettings
{
    /// <summary>Background tasks (the app waking up without its window) are wanted.</summary>
    public bool BackgroundTasks { get; set; }

    /// <summary>Use the app's own Windows service for the wake-up where the install allows it.</summary>
    public bool UseService { get; set; } = true;

    /// <summary>Hash of the service or task configuration last written, so an unchanged one is not rewritten.</summary>
    public string? ServiceConfigHash { get; set; }

    public AutomationConditions Conditions { get; set; } = new();

    public AutomationSchedule ScanSchedule { get; set; } = new() { Kind = ScheduleKind.Interval, IntervalHours = 24 };

    /// <summary>Minutes a tray start waits before its first scan; one of 0, 2, 5, 10, 30.</summary>
    public int StartupDelayMinutes { get; set; } = 2;

    public AutoUpdateSettings Update { get; set; } = new();
    public List<CleanupPlan> CleanupPlans { get; set; } = [];
    public List<CustomTaskTimer> CustomTaskTimers { get; set; } = [];

    /// <summary>The one-time question whether background tasks are wanted has been answered.</summary>
    public bool BackgroundQuestionAsked { get; set; }
}

/// <summary>Settings of the startup manager (other programs' autostart entries); the app's own entry stays <see cref="AppSettings.Autostart"/>.</summary>
public sealed class StartupManagerSettings
{
    public bool HideSystemEntries { get; set; } = true;

    /// <summary>"apps", "services" or "tasks".</summary>
    public string LastTab { get; set; } = "apps";

    public List<StartupPin> Pins { get; set; } = [];
}

/// <summary>An autostart entry the user wants kept switched off (the startup guard undoes a re-enable).</summary>
public sealed class StartupPin
{
    public string Location { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>The full path of the program the entry started when it was pinned; null for a shell or script host, which names no program.</summary>
    public string? ExecutablePath { get; set; }
    public DateTimeOffset PinnedAt { get; set; }
}
