using UltimateUpdater.Services.Uninstall;

namespace UltimateUpdater.Services.Cleanup;

/// <summary>
/// The "leftover programs" row's way of removing a folder: into the shared 14-day quarantine the uninstaller
/// uses (<see cref="QuarantineStore"/>), never the recycle bin, so every pick can be put back with
/// <see cref="QuarantineRestorer"/>. This is not <see cref="LeftoverRemover"/>: that one re-scans for a named
/// removed program, while a cleanup pick has no program. The picks are judged again here by a fresh
/// <see cref="AppDataLeftoverDiscovery"/> pass in the lane that runs this code (a user pick in the app, a
/// machine pick in the elevated worker), so a path that came over a pipe or went stale while the user read the
/// list is skipped, never moved.
/// </summary>
internal static class CleanupLeftoverQuarantine
{
    /// <summary>The program name the quarantine folder's manifest carries for a cleanup pick (folder metadata, not shown text).</summary>
    internal const string ProgramName = "Cleanup";

    /// <summary>
    /// Moves every pick that discovery still offers in <paramref name="lane"/> into a new quarantine folder.
    /// A pick not offered again, outside the lane, or one the quarantine cannot take (a link in the way, another
    /// drive, a locked file) stays where it is and counts as skipped.
    /// </summary>
    internal static CleanupOutcome Move(
        IReadOnlyCollection<string> selectedPaths, LeftoverLane lane, LoggingService logging, CancellationToken ct) =>
        Move(
            selectedPaths, lane, logging, ct,
            () => AppDataLeftoverDiscovery.DiscoverCandidates(DateTimeOffset.UtcNow, logging, ct),
            LeftoverRoots.Current(),
            () => lane == LeftoverLane.User
                ? QuarantineSession.OpenUser(ProgramName, logging)
                : QuarantineSession.OpenMachine(ProgramName, logging),
            () => Prune(lane, logging));

    /// <summary>The same with the discovery, the roots, the quarantine session and the prune supplied (a test points
    /// them at a temp tree). <paramref name="afterMove"/> runs after each pick was handled (a test stops the run there).</summary>
    internal static CleanupOutcome Move(
        IReadOnlyCollection<string> selectedPaths, LeftoverLane lane, LoggingService logging, CancellationToken ct,
        Func<IReadOnlyList<LeftoverCandidate>> discover, LeftoverRoots roots, Func<QuarantineSession?> openSession, Action prune,
        Action<int>? afterMove = null)
    {
        if (selectedPaths is not { Count: > 0 })
            return new CleanupOutcome(0, 0, 0);

        var fresh = new Dictionary<string, LeftoverCandidate>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in discover())
        {
            if (roots.LaneOfFolder(candidate.Path) == lane)
                fresh[candidate.Path] = candidate;
        }

        var picks = new List<LeftoverCandidate>();
        var skipped = 0;
        foreach (var path in selectedPaths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            if (fresh.TryGetValue(path, out var found))
                picks.Add(found);
            else
                skipped++;
        }

        long quarantined = 0;
        var moved = 0;
        var stopped = false;
        var failed = false;
        string? folderName = null;
        if (picks.Count > 0)
        {
            using var session = openSession();
            if (session is null)
            {
                logging.Warn("Cleanup leftovers: no quarantine folder could be made; nothing was moved.");
                skipped += picks.Count;
            }
            else
            {
                // Picks not yet handled: whatever a stop or a failure leaves behind was never tried and counts as skipped.
                var pending = picks.Count;
                foreach (var pick in picks)
                {
                    // A stop part-way keeps what already moved: those folders sit in the quarantine, so the
                    // outcome has to name them (and the prune below still runs).
                    if (ct.IsCancellationRequested)
                    {
                        stopped = true;
                        break;
                    }

                    var item = new LeftoverItem(LeftoverKind.Folder, lane, pick.Path, pick.DisplayName, true, pick.SizeBytes);
                    try
                    {
                        if (session.TryMove(item))
                        {
                            quarantined += pick.SizeBytes;
                            moved++;
                        }
                        else
                        {
                            skipped++;
                        }

                        pending--;
                        afterMove?.Invoke(moved);
                    }
                    catch (OperationCanceledException)
                    {
                        stopped = true;
                        break;
                    }
                    catch (Exception ex)
                    {
                        // What already moved sits in the quarantine: the outcome names it, flagged as failed.
                        logging.Error("Cleanup leftovers: the quarantine failed part-way", ex);
                        failed = true;
                        break;
                    }
                }

                skipped += pending;

                // The handle the history keeps so the folders can be put back; only a folder that holds something is named.
                if (session.HasItems)
                    folderName = session.FolderName;
            }
        }

        // Folders past their 14 days go with every run that touches the quarantine, the same limit the uninstaller keeps.
        prune();

        // A same-drive move frees nothing on the drive for 14 days: the figure is reported as quarantined, never as freed.
        return new CleanupOutcome(
            0, moved, skipped, WasStopped: stopped, QuarantinedBytes: quarantined, Failed: failed,
            QuarantineUserFolder: lane == LeftoverLane.User ? folderName : null,
            QuarantineMachineFolder: lane == LeftoverLane.Machine ? folderName : null);
    }

    private static void Prune(LeftoverLane lane, LoggingService logging)
    {
        if (lane == LeftoverLane.User)
            QuarantineStore.Prune(QuarantineStore.UserRoot(), DateTime.Now, logging);
        else
            QuarantineStore.Prune(QuarantineStore.MachineRoot(), DateTime.Now, logging, requireProtectedAcl: true);
    }
}
