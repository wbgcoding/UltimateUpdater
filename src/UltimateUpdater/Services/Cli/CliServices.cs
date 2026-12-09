using UltimateUpdater.Services.Automation;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Uninstall;

namespace UltimateUpdater.Services.Cli;

/// <summary>
/// What a command line run works with: the same scan, install queue, blockers, profile store and cleanup runner the
/// window uses, handed in so a test can drive the runner with fakes. A member a command does not need may stay null
/// (<c>--list profiles</c> needs no scan); asking for a missing one is a programming error and says so.
/// </summary>
internal sealed class CliServices
{
    public required SettingsService Settings { get; init; }

    public HistoryService? History { get; init; }

    public ScanOrchestrator? Scan { get; init; }

    public InstallQueue? Queue { get; init; }

    public InstallBlockers? Blockers { get; init; }

    public CleanupProfileStore? Profiles { get; init; }

    public IHeadlessCleanupRunner? Cleanup { get; init; }

    /// <summary>Reads the installed programs (<see cref="InstalledProgramInventory.ReadAsync"/> in the app).</summary>
    public Func<CancellationToken, Task<IReadOnlyList<InstalledProgramEntry>>>? ReadPrograms { get; init; }

    /// <summary>The clock for snooze and hold-back checks; a test injects its own.</summary>
    public TimeProvider Time { get; init; } = TimeProvider.System;
}
