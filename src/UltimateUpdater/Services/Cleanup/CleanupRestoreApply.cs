namespace UltimateUpdater.Services.Cleanup;

/// <summary>
/// The validation and write loop of a registry restore, shared by both sides: the elevated worker runs it for the
/// machine hive (<c>HKLM</c>) and the app runs it itself, unelevated, for the user's own hive (<c>HKCU</c>). Every
/// record is checked again here (the caller's filter is never trusted): the path against the Uninstall roots, the hive
/// against the one this run is for, the values against the type and size rules. A refused record writes nothing; the
/// others of the same run still restore.
/// </summary>
internal static class CleanupRestoreApply
{
    /// <summary>
    /// Restores the records of <paramref name="keys"/> that belong to <paramref name="hivePrefix"/>
    /// (<c>HKLM\</c> or <c>HKCU\</c>) through <paramref name="store"/>. A record of the other hive is refused with
    /// <paramref name="otherHiveReason"/>.
    /// </summary>
    internal static CleanupRestoreMessage Run(
        IReadOnlyList<RestoreKeyDto?>? keys, string hivePrefix, string otherHiveReason, IRestoreRegistryStore store,
        LoggingService logging, CancellationToken cancellationToken)
    {
        var result = new CleanupRestoreMessage { Type = "result" };
        if (keys is null)
        {
            Add(result, "refused", "(job)", "the job has no records");
            return result;
        }

        if (keys.Count > CleanupRestoreRules.MaxKeys
            || keys.Sum(k => (long)(k?.Values?.Sum(v => (long)(v?.Data?.Length ?? 0)) ?? 0)) > CleanupRestoreRules.MaxTotalDataBytes)
        {
            Add(result, "refused", "(job)", "the job is larger than a restore may be");
            logging.Warn("Registry restore refused: the job is larger than allowed.");
            return result;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var created = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ordered = keys
            .Where(k => k is not null)
            .OrderBy(k => CleanupRestoreRules.DepthOf(k!.KeyPath ?? string.Empty))
            .ToList();

        foreach (var key in ordered)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = key!.KeyPath ?? string.Empty;
            var subject = path.Length > 300 ? path[..300] : path;

            var refusal = CleanupRestoreRules.KeyPathRefusal(path);
            if (refusal is null && !path.StartsWith(hivePrefix, StringComparison.Ordinal))
                refusal = otherHiveReason;

            if (refusal is null && !seen.Add(path))
                refusal = "the key is listed twice";

            // A key below a program entry is only made inside an entry this run created itself: an entry that
            // exists (or was refused or failed) is never touched, not even by adding a subkey.
            if (refusal is null && CleanupRestoreRules.EntryOf(path) is { } entry
                && !entry.Equals(path, StringComparison.OrdinalIgnoreCase) && !created.Contains(entry))
                refusal = "its program entry was not created by this restore";

            refusal ??= ValuesRefusal(key);
            if (refusal is not null)
            {
                logging.Warn($"Registry restore: '{subject}' refused; {refusal}.");
                Add(result, "refused", subject, refusal);
                continue;
            }

            var outcome = store.Create(key, logging);
            switch (outcome.Kind)
            {
                case RestoreCreateKind.Created:
                    logging.Info($"Registry restore: '{path}' restored.");
                    created.Add(path);
                    Add(result, "restored", path, null);
                    break;
                case RestoreCreateKind.AlreadyPresent:
                    Add(result, "present", path, null);
                    break;
                default:
                    logging.Warn($"Registry restore: '{path}' not restored; {outcome.Reason}.");
                    Add(result, "failed", path, outcome.Reason ?? "it could not be written");
                    break;
            }
        }

        return result;
    }

    private static string? ValuesRefusal(RestoreKeyDto key)
    {
        if (key.Values is null)
            return "the key has no value list";

        if (key.Values.Count > CleanupRestoreRules.MaxValuesPerKey)
            return "the key has too many values";

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var value in key.Values)
        {
            if (value is null || value.Name is null || value.Data is null)
                return "a value is incomplete";

            if (CleanupRestoreRules.ValueRefusal(value) is { } reason)
                return reason;

            if (!names.Add(value.Name))
                return "a value is listed twice";
        }

        return null;
    }

    /// <summary>Counts one outcome into <paramref name="message"/> and lists it.</summary>
    internal static void Add(CleanupRestoreMessage message, string outcome, string subject, string? reason)
    {
        switch (outcome)
        {
            case "restored": message.Restored++; break;
            case "present": message.AlreadyPresent++; break;
            case "refused": message.Refused++; break;
            default: message.Failed++; break;
        }

        message.Items.Add(new RestoreItemResult { Outcome = outcome, Subject = subject, Reason = reason });
    }

    /// <summary>The sum of two restore results (the user hive done by the app, the machine hive by the helper).</summary>
    internal static CleanupRestoreMessage Combine(CleanupRestoreMessage first, CleanupRestoreMessage? second)
    {
        var combined = new CleanupRestoreMessage
        {
            Type = "result",
            Restored = first.Restored + (second?.Restored ?? 0),
            AlreadyPresent = first.AlreadyPresent + (second?.AlreadyPresent ?? 0),
            Refused = first.Refused + (second?.Refused ?? 0),
            Failed = first.Failed + (second?.Failed ?? 0),
        };
        combined.Items.AddRange(first.Items);
        if (second is not null)
            combined.Items.AddRange(second.Items);

        return combined;
    }
}
