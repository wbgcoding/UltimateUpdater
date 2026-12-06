namespace UltimateUpdater.Services.Cleanup;

/// <summary>How an unattended cleanup may reach the areas that need administrator rights.</summary>
public enum CleanupElevationPolicy
{
    /// <summary>May start the elevated helper, so it can raise the UAC prompt. For a call the user made on purpose (an attended command line).</summary>
    PromptAllowed,

    /// <summary>Uses the elevated helper only when it already runs; never starts it, so never raises a prompt.</summary>
    OnlyIfHelperRunning,

    /// <summary>Never uses the elevated helper: the areas that need administrator rights are skipped.</summary>
    Never,
}

/// <summary>
/// What an unattended cleanup should do. Exactly one of <see cref="ProfileId"/> and <see cref="TargetIds"/> is set.
/// </summary>
/// <param name="ProfileId">A built-in or user profile id (<see cref="CleanupProfileIds"/>); the areas it ticks are cleaned.</param>
/// <param name="TargetIds">Catalogue ids to clean, used instead of a profile.</param>
/// <param name="Elevation">How the areas needing administrator rights are handled.</param>
/// <param name="BackgroundPriority">True when the measuring should run at low priority so the machine stays responsive.</param>
/// <param name="Origin">Free text for the log and the history, for example <c>cli</c> or <c>schedule:&lt;id&gt;</c>.</param>
public sealed record CleanupRunRequest(
    string? ProfileId,
    IReadOnlyCollection<string>? TargetIds,
    CleanupElevationPolicy Elevation,
    bool BackgroundPriority,
    string Origin);

/// <summary>How an unattended cleanup ended.</summary>
public enum CleanupRunOutcome
{
    /// <summary>Every wanted area was cleaned.</summary>
    Completed,

    /// <summary>The run finished, but at least one wanted area was not cleaned (see <see cref="CleanupRunReport.NotDone"/>).</summary>
    CompletedWithSkips,

    /// <summary>Nothing was left to clean after the rules; nothing ran.</summary>
    NothingSelected,

    /// <summary>The profile id names no known profile; nothing ran.</summary>
    ProfileNotFound,

    /// <summary>Another cleanup (the window or an automatic one) holds the run gate; nothing ran.</summary>
    Busy,

    /// <summary>The caller cancelled the run.</summary>
    Stopped,

    /// <summary>The run broke unexpectedly; see the log.</summary>
    Failed,
}

/// <summary>One wanted area that was not cleaned, with the resource key of the reason.</summary>
public sealed record CleanupNotDoneTarget(string TargetId, string ReasonKey);

/// <summary>What an unattended cleanup did.</summary>
/// <param name="Outcome">The overall result.</param>
/// <param name="FreedBytes">What the run freed in total.</param>
/// <param name="SkippedFiles">Files left in place because they were in use or refused.</param>
/// <param name="SkippedBytes">The size of those files.</param>
/// <param name="DoneTargetIds">The areas that were cleaned.</param>
/// <param name="NotDone">The wanted areas that were not cleaned, each with its reason.</param>
/// <param name="Duration">How long the run took, measuring included.</param>
public sealed record CleanupRunReport(
    CleanupRunOutcome Outcome,
    long FreedBytes,
    int SkippedFiles,
    long SkippedBytes,
    IReadOnlyList<string> DoneTargetIds,
    IReadOnlyList<CleanupNotDoneTarget> NotDone,
    TimeSpan Duration);
