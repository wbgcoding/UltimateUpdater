using UltimateUpdater.Services.Security;

namespace UltimateUpdater.Services.BackgroundService;

/// <summary>Why a session start did not happen. Logged by name, never shown to the account.</summary>
internal enum NotStarted
{
    None,
    NoSession,
    BadJobId,
    SidMismatch,
    UntrustedImage,
    UnsafeEnvironment,
    NoAdmin,
    Failed,

    /// <summary>The account already has a worker running, or started one a moment ago (<see cref="WorkerStartLimiter"/>).</summary>
    Busy,
}

/// <summary>Outcome of one start: the new process id, or the reason nothing was started.</summary>
internal readonly record struct LaunchResult(int ProcessId, NotStarted Reason)
{
    internal bool Started => Reason == NotStarted.None && ProcessId > 0;

    internal static LaunchResult Refused(NotStarted reason) => new(0, reason);
}

/// <summary>Which token the process runs under: the account's own, or its linked full-administrator token.</summary>
internal enum SessionToken
{
    User,
    LinkedAdmin,
}

/// <summary>Everything the real start needs, decided by the launcher before any Windows call.</summary>
/// <param name="ExpectedSid">The account the token must belong to; checked again on the real token.</param>
/// <param name="ApplicationName">The service's own image; the command line cannot choose another file.</param>
/// <param name="CheckEnvironment">Refuse when the account's environment names a runtime load variable.</param>
internal sealed record WtsStartRequest(
    uint SessionId, string ExpectedSid, SessionToken Token, string ApplicationName, string CommandLine,
    string WorkingDirectory, bool CheckEnvironment);

/// <summary>The Windows session calls behind <see cref="SessionLauncher"/>; a fake stands in for them in tests.</summary>
internal interface IWtsLayer
{
    /// <summary>Ids of the sessions that are active (a locked session still is).</summary>
    IReadOnlyList<uint> ActiveSessions();

    /// <summary>The session on the physical console, or null when none is attached.</summary>
    uint? ConsoleSession();

    /// <summary>The SID of the account signed in to the session, or null when there is none.</summary>
    string? UserSid(uint sessionId);

    DateTimeOffset? LogonTime(uint sessionId);

    LaunchResult Start(WtsStartRequest request);
}

/// <summary>The names in an environment block, and which of them a launch must refuse.</summary>
internal static class EnvironmentNames
{
    /// <summary>The variable names of "NAME=value" entries; an entry that starts with "=" (drive state) keeps it in the name.</summary>
    internal static IEnumerable<string> Of(IEnumerable<string> entries)
    {
        foreach (var entry in entries)
        {
            var split = entry.IndexOf('=', entry.StartsWith('=') ? 1 : 0);
            yield return split <= 0 ? entry : entry[..split];
        }
    }

    /// <summary>The names <see cref="NativeLoadEnvironment.IsBlocked"/> flags, in the order they appear.</summary>
    internal static IReadOnlyList<string> Blocked(IEnumerable<string> entries) =>
        [.. Of(entries).Where(NativeLoadEnvironment.IsBlocked)];
}
