using UltimateUpdater.Services.Uninstall;

namespace UltimateUpdater.Services.Cleanup;

public partial class CleanupService
{
    /// <summary>Finds leftovers of removed programs (see <see cref="AppDataLeftoverDiscovery"/>) without touching
    /// anything. Files carries the candidate count for the row's summary text; Candidates carries the
    /// actual list the UI must show individually.</summary>
    private CleanupScanResult ScanLeftovers(CancellationToken cancellationToken)
    {
        var candidates = AppDataLeftoverDiscovery.DiscoverCandidates(DateTimeOffset.UtcNow, logging, cancellationToken);
        var bytes = candidates.Sum(c => c.SizeBytes);

        return new CleanupScanResult(bytes, candidates.Count, 0) { Candidates = candidates };
    }

    /// <summary>
    /// Moves ONLY the paths the user explicitly ticked into the leftover quarantine, never "everything the last
    /// scan found", which is what every other target's clean means but this one may never mean. Each selected
    /// path is re-judged against a FRESH discovery pass right before it moves: real time passes while the user
    /// reviews the list, same TOCTOU reasoning as the registry cleaner's re-scan-after-backup. A path that stops
    /// looking like a plausible leftover (something now uses it, or a real install appeared) is skipped rather
    /// than moved anyway. The folder is not deleted: it goes into the 14-day quarantine the uninstaller uses
    /// (<see cref="CleanupLeftoverQuarantine"/>), the one thing that makes a wrong judgment recoverable.
    /// Only the user lane is handled here (the app's own profile folders); a pick in Program Files or
    /// ProgramData is the elevated worker's (<see cref="CleanupWorker"/>, "leftovers-quarantine") and is
    /// ignored by this unelevated pass.
    /// </summary>
    private CleanupOutcome CleanLeftovers(IReadOnlyCollection<string>? selectedPaths, CancellationToken cancellationToken)
    {
        if (selectedPaths is not { Count: > 0 })
            return new CleanupOutcome(0, 0, 0);

        var roots = LeftoverRoots.Current();
        var userPicks = selectedPaths
            .Where(path => LeftoverRoots.Full(path) is { } full && roots.LaneOfFolder(full) == LeftoverLane.User)
            .ToList();

        return CleanupLeftoverQuarantine.Move(userPicks, LeftoverLane.User, logging, cancellationToken);
    }
}
