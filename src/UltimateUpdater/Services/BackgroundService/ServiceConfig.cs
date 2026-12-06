using UltimateUpdater.Models.Settings;

namespace UltimateUpdater.Services.BackgroundService;

/// <summary>
/// What the service may know about one account's scheduled runs, kept in a folder only administrators can change
/// (never in the user's own settings, which the user can edit freely). Schema 1, at most <see cref="MaxBytes"/> on disk.
/// </summary>
internal sealed class ServiceConfig
{
    internal const int CurrentSchema = 1;
    internal const int MaxBytes = 64 * 1024;

    public int Schema { get; set; } = CurrentSchema;

    /// <summary>Minutes the service waits after a sign-in before it starts that account's jobs.</summary>
    public int StartupDelayMinutes { get; set; } = 2;

    public List<ServiceJob> Jobs { get; set; } = [];

    public ServiceAdminScope AdminScope { get; set; } = new();
}

/// <summary>One scheduled job of the account: which job (the <c>--background</c> id), when, and the conditions the helper re-checks.</summary>
internal sealed class ServiceJob
{
    public string JobId { get; set; } = "";
    public AutomationSchedule Schedule { get; set; } = new();
    public AutomationMode Mode { get; set; } = AutomationMode.Ask;
    public bool OnlyOnAc { get; set; }
    public bool RespectMetered { get; set; } = true;
}

/// <summary>The parts of the account's runs that may use administrator rights when nobody is there to confirm them.</summary>
internal sealed class ServiceAdminScope
{
    /// <summary>Automatic updates in Automatic mode may run rows that need administrator rights.</summary>
    public bool Updates { get; set; }

    /// <summary>Admin rows of the cleanup catalogue that Automatic cleanup plans may run elevated.</summary>
    public List<string> CleanupRowIds { get; set; } = [];

    /// <summary>
    /// Package keys the user ignored or snoozed (<c>source:id</c> or <c>source:id@version</c>) for the sources that need
    /// administrator rights. The settings file is the user's to edit, so the service-started worker reads the list from
    /// here, never from there, and installs none of these. Empty unless <see cref="Updates"/> is on.
    /// </summary>
    public List<string> ExcludedKeys { get; set; } = [];

    /// <summary>The user's own tasks that may run elevated, each pinned by the hash of its definition.</summary>
    public List<AdminTaskEntry> CustomTasks { get; set; } = [];
}

/// <summary>An own task allowed to run elevated: its id and the SHA-256 (hex) of its canonical definition.</summary>
internal sealed class AdminTaskEntry
{
    public string TaskId { get; set; } = "";
    public string Sha256 { get; set; } = "";
}

/// <summary>One account's protected config, keyed by the account's SID string.</summary>
internal sealed record ServiceUserConfig(string Sid, ServiceConfig Config);
