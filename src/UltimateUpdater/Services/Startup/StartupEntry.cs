using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Services.Startup;

public enum StartupKind
{
    App,
    Service,
    Task,
}

public enum StartupLocation
{
    RunUser,
    RunMachine,
    RunMachine32,
    RunOnceUser,
    RunOnceMachine,
    StartupFolderUser,
    StartupFolderCommon,
    StoreApp,
    Service,
    Task,
}

public enum StartupScope
{
    User,
    Machine,
}

public enum StartupServiceStartType
{
    Automatic,
    AutomaticDelayed,
    Manual,
    Disabled,
}

[Flags]
public enum StartupTaskTriggers
{
    None = 0,
    Logon = 1 << 0,
    Boot = 1 << 1,
    Time = 1 << 2,
    Other = 1 << 3,
}

public enum StartupTaskState
{
    Unknown,
    Disabled,
    Queued,
    Ready,
    Running,
}

public enum StartupTaskRunLevel
{
    LeastPrivilege,
    Highest,
}

public enum StartupImpact
{
    NotMeasured,
    None,
    Low,
    Medium,
    High,
}

public enum StartupRiskReason
{
    None,
    SystemCritical,
    Microsoft,
    DriverHelper,
    Security,
    MachineScope,
    BrokenTarget,
}

public sealed record StartupEntry
{
    public string Id => $"{Kind}:{Location}:{Name}".ToLowerInvariant();

    public required StartupKind Kind { get; init; }
    public required StartupLocation Location { get; init; }
    public required StartupScope Scope { get; init; }

    /// <summary>The source name used for identity. It must identify the entry within its location.</summary>
    public required string Name { get; init; }

    public required string DisplayName { get; init; }
    public string? Publisher { get; init; }
    public string? Command { get; init; }
    public string? ExecutablePath { get; init; }
    public bool TargetMissing { get; init; }
    public bool Enabled { get; init; }

    public string? ServiceName { get; init; }
    public StartupServiceStartType? StartType { get; init; }
    public bool IsRunning { get; init; }
    public string? Account { get; init; }
    public string? Description { get; init; }

    public string? TaskPath { get; init; }
    public StartupTaskState TaskState { get; init; }
    public StartupTaskRunLevel? RunLevel { get; init; }
    public bool IsOwn { get; init; }
    public StartupTaskTriggers Triggers { get; init; }
    public DateTime? LastRun { get; init; }
    public DateTime? NextRun { get; init; }
    public string? Author { get; init; }

    public StartupImpact Impact { get; init; }
    public CleanupRiskLevel Risk { get; init; }
    public StartupRiskReason RiskReason { get; init; }
    public bool IsSystem { get; init; }
    public bool Locked { get; init; }
}
