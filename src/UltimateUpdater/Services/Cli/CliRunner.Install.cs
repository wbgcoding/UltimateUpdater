using UltimateUpdater.Models;

namespace UltimateUpdater.Services.Cli;

// --install: named ids or "all", through the window's own install queue.
internal sealed partial class CliRunner
{
    /// <summary>What happened to one selected row, as the queue last reported it.</summary>
    private sealed record InstallOutcome(bool Done, string Line, bool Failed);

    private async Task<int> InstallAsync(CliCommand command, CancellationToken cancellationToken)
    {
        var queue = Need(Deps.Queue, "install queue");
        var scan = await ScanAsync(cancellationToken);
        var byKey = scan.Rows.ToDictionary(r => r.Key, StringComparer.Ordinal);

        // A scan nothing came out of says nothing about what is installed: never report that as "0 updated".
        if (scan.AllFailed)
        {
            output.WriteErrorLine("every source failed to scan, nothing was installed");
            return ExitFailed;
        }

        // Every id is checked before anything installs: one wrong name stops the whole call.
        var chosen = new List<CliRow>();
        var namedSkipped = false;
        if (command.All)
        {
            chosen.AddRange(scan.Rows.Where(r => !r.Hidden && !r.HeldBack && (command.IncludeMajor || !r.Major)));
        }
        else
        {
            var unknown = command.Ids.Where(id => !byKey.ContainsKey(id)).ToList();
            if (unknown.Count > 0)
            {
                // An id whose source failed to scan may be missing only for that reason: a failure of the run, not a typo.
                var unexplained = false;
                foreach (var id in unknown)
                {
                    if (scan.SourceFailed(id[..id.IndexOf(':')]))
                    {
                        output.WriteErrorLine($"cannot check id {CliText.Field(id)}: its source failed to scan");
                    }
                    else
                    {
                        unexplained = true;
                        output.WriteErrorLine($"unknown id: {CliText.Field(id)}");
                    }
                }

                return unexplained ? ExitUsage : ExitFailed;
            }

            // A name is not a way around the user's own rules: an update they ignored, snoozed or held back stays out unless
            // --force says it is meant.
            foreach (var id in command.Ids)
            {
                var row = byKey[id];
                var reason = command.Force ? null : NotWithoutForceReason(row);
                if (reason is null)
                {
                    chosen.Add(row);
                    continue;
                }

                output.WriteLine($"skipped {CliText.Field(row.Key)}: {reason}");
                namedSkipped = true;
            }
        }

        // Rows that cannot be installed here are named, not failed.
        var toInstall = new List<CliRow>();
        foreach (var row in chosen)
        {
            // A named row that could not be installed here is not done: the exit code says so (4), a script relies on 0 meaning installed.
            if (row.OwnApp)
            {
                output.WriteLine($"skipped {CliText.Field(row.Key)}: update Ultimate Updater from its window");
                namedSkipped |= !command.All;
            }
            else if (row.OpenYourself)
            {
                output.WriteLine($"skipped {CliText.Field(row.Key)}: opens in {CliText.Field(SourceNames.Display(row.Item.SourceId))}");
                namedSkipped |= !command.All;
            }
            else if (!row.Installable)
            {
                output.WriteLine($"skipped {CliText.Field(row.Key)}: nothing to install here");
                namedSkipped |= !command.All;
            }
            else if (IsAlreadyCurrent(row.Item))
                output.WriteLine($"skipped {CliText.Field(row.Key)}: already up to date");
            else
                toInstall.Add(row);
        }

        var runId = Guid.NewGuid().ToString("N");
        var beforeRunningCheck = toInstall.Count;
        toInstall = await SkipRunningProgramsAsync(toInstall, runId);
        namedSkipped |= !command.All && toInstall.Count < beforeRunningCheck;

        // Done only when everything asked for was done: a named update left out is not a success a script may rely on.
        var leftOut = namedSkipped ? ExitSkipped : ExitDone;
        if (toInstall.Count == 0)
        {
            output.WriteLine("0 updated, 0 failed");
            return leftOut;
        }

        var outcomes = new Dictionary<string, InstallOutcome>(StringComparer.Ordinal);
        var items = toInstall.ToDictionary(r => r.Key, StringComparer.Ordinal);
        var restart = false;
        var gate = new object();

        void OnStatus(InstallItemStatus status)
        {
            // A first attempt that waits for the automatic second one is not the end of that item.
            if (!status.IsTerminal || status.IsAwaitingRetry)
                return;

            var key = $"{status.SourceId}:{status.ItemId}";
            if (!items.TryGetValue(key, out var row))
                return;

            lock (gate)
            {
                restart |= status.RebootRequired;
                if (outcomes.ContainsKey(key))
                    return;

                var outcome = Describe(row, status);
                outcomes[key] = outcome;
                output.WriteLine(outcome.Line);
            }
        }

        queue.StatusChanged += OnStatus;
        try
        {
            await queue.RunAsync([.. toInstall.Select(r => r.Item)], cancellationToken, InstallAction.Install, runId);
        }
        finally
        {
            queue.StatusChanged -= OnStatus;
        }

        // Anything the queue never reported ran into a stop or a crash: said, and counted as failed.
        foreach (var row in toInstall.Where(r => !outcomes.ContainsKey(r.Key)))
        {
            var outcome = new InstallOutcome(false, $"failed {CliText.Field(row.Key)}: it did not run", true);
            outcomes[row.Key] = outcome;
            output.WriteLine(outcome.Line);
        }

        var updated = outcomes.Values.Count(o => o.Done);
        var failed = outcomes.Values.Count(o => o.Failed);
        output.WriteLine($"{updated} updated, {failed} failed");
        if (restart)
            output.WriteLine("A restart is needed to finish.");

        // A named row the queue handed off or found not applicable is neither done nor failed: left out, so exit 4.
        if (!command.All && outcomes.Values.Any(o => !o.Done && !o.Failed))
            leftOut = ExitSkipped;

        return failed > 0 ? ExitFailed : leftOut;
    }

    /// <summary>Why a named row stays out of the run without <c>--force</c>, or null when it may go ahead.</summary>
    private static string? NotWithoutForceReason(CliRow row)
    {
        if (row.Ignored)
            return "it is on your ignore list, add --force to install it anyway";

        if (row.Snoozed)
            return "it is postponed, add --force to install it anyway";

        if (row.HeldBack)
            return "it is held back, add --force to install it anyway";

        return null;
    }

    private static InstallOutcome Describe(CliRow row, InstallItemStatus status)
    {
        var key = CliText.Field(row.Key);
        if (status.Success == true)
            return new InstallOutcome(true, $"ok {key} {VersionText(row.Item.AvailableVersion)}", false);

        if (status.IsManualHandoff)
            return new InstallOutcome(false, $"skipped {key}: opens in {CliText.Field(SourceNames.Display(row.Item.SourceId))}", false);

        if (status.IsNotApplicable)
            return new InstallOutcome(false, $"skipped {key}: {ReasonOr(status, "no version fits this installation")}", false);

        return new InstallOutcome(false, $"failed {key}: {ReasonOr(status, "it did not finish")}", true);
    }

    private static string ReasonOr(InstallItemStatus status, string fallback)
    {
        var text = CliText.Field(status.Error ?? status.Status);
        return text.Length == 0 ? fallback : text;
    }

    /// <summary>True only when both versions are known and equal; a row with no version info never counts as current.</summary>
    private static bool IsAlreadyCurrent(UpdateItem item) =>
        item.InstalledVersion is not null
        && string.Equals(item.InstalledVersion, item.AvailableVersion, StringComparison.Ordinal);

    /// <summary>
    /// A program the update would overwrite that is running is never closed from here: the row is skipped with its
    /// reason and a cancelled history entry, as an unattended run does, and comes back on the next run.
    /// </summary>
    private async Task<List<CliRow>> SkipRunningProgramsAsync(List<CliRow> rows, string runId)
    {
        var blockers = Deps.Blockers;
        if (blockers is null || rows.Count == 0)
            return rows;

        var running = await Task.Run(blockers.CaptureBatchSnapshot);
        var free = new List<CliRow>(rows.Count);
        foreach (var row in rows)
        {
            var blocker = await Task.Run(() => blockers.Detect(row.Item, running));
            if (blocker is null)
            {
                free.Add(row);
                continue;
            }

            var reason = $"{CliText.Field(blocker.DisplayProgramName)} is running, close it and run the command again";
            output.WriteLine($"skipped {CliText.Field(row.Key)}: {reason}");
            Deps.History?.Append(HistoryEntry.ForItem(
                row.Item, InstallAction.Install, success: false, error: reason, isCancelled: true, runId: runId));
        }

        return free;
    }
}
