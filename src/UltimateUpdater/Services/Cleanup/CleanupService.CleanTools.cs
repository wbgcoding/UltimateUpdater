using System.IO;

namespace UltimateUpdater.Services.Cleanup;

public partial class CleanupService
{
    /// <summary>
    /// Cleans a Directories target: the file deleter first (it leaves folders that have their own clean command
    /// alone), then those commands. Only a Directories target can carry commands.
    /// </summary>
    private async Task<CleanupOutcome> CleanDirectoriesAsync(
        CleanupTarget target, IProgress<CleanupProgress>? progress, CancellationToken cancellationToken,
        PauseGate? pause, IReadOnlyCollection<string>? excludedEntryPaths, bool recycleInsteadOfDelete)
    {
        var outcome = CleanDirectories(target, progress, cancellationToken, pause, excludedEntryPaths, recycleInsteadOfDelete);
        if (target.Kind != CleanupKind.Directories || target.CleanCommands.Count == 0)
            return outcome;

        var commands = await RunDirectoryCleanCommandsAsync(target, excludedEntryPaths, pause, cancellationToken);
        return outcome with
        {
            FreedBytes = outcome.FreedBytes + commands.FreedBytes,
            DeletedFiles = outcome.DeletedFiles + commands.DeletedFiles,
            SkippedFiles = outcome.SkippedFiles + commands.SkippedFiles,
            SkippedBytes = outcome.SkippedBytes + commands.SkippedBytes,
        };
    }

    /// <summary>How the command-managed folders get their tool resolved; tests replace it.</summary>
    internal Func<string, string?> TrustedToolResolver { get; set; } = ProcessRunner.ResolveTrusted;

    /// <summary>How a folder's clean command is started; tests replace it so no real tool runs.</summary>
    internal Func<string, IReadOnlyList<string>, TimeSpan, CancellationToken, IReadOnlyDictionary<string, string>?, Task<ProcessResult>> ToolRunner { get; set; } =
        (exe, arguments, timeout, token, environment) =>
            ProcessRunner.RunAsync(exe, arguments, timeout, token, environment, killOnTimeout: false);

    /// <summary>The tool for a folder's clean command: the trusted lookup first, then the one fixed fallback
    /// location, accepted only as a plain file reached through no link. Null when neither is usable.</summary>
    private string? ResolveCleanTool(DirectoryCleanCommand command)
    {
        if (!command.FallbackPathOnly && TrustedToolResolver(command.ToolName) is { } resolved)
            return resolved;

        if (command.FallbackPath is not { } fallback || !Path.IsPathFullyQualified(fallback))
            return null;

        try
        {
            var info = new FileInfo(fallback);
            if (!info.Exists || info.LinkTarget is not null || (info.Attributes & FileAttributes.ReparsePoint) != 0
                || info.Directory is null || CleanupSafety.AncestryLeadsThroughLink(info.Directory.FullName))
            {
                return null;
            }

            return info.FullName;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                       or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    /// <summary>
    /// Empties the folders that must go as a whole by running their tool. A folder is only handed to the tool
    /// when every rule that protects the file deleter also holds: the folder passes the safety gate and is
    /// reached through no link, no file in it is younger than the age rule (a tool using the cache right now),
    /// the user left no detail row of it unticked (a whole-folder clean cannot honour that, so it does
    /// nothing), the row is not an elevated one and this is not the elevated worker. Every folder that is not
    /// cleaned counts as not freed. The tool is told the folder explicitly, so neither its own default nor an
    /// environment variable can point it somewhere else.
    /// </summary>
    private async Task<CleanupOutcome> RunDirectoryCleanCommandsAsync(
        CleanupTarget target, IReadOnlyCollection<string>? excludedEntryPaths, PauseGate? pause,
        CancellationToken cancellationToken)
    {
        long freed = 0, skippedBytes = 0;
        int deleted = 0, skipped = 0;

        foreach (var directory in target.Directories.Where(d => target.CleanCommands.ContainsKey(d)))
        {
            pause?.Wait(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            if (!IsTargetDirectorySafe(target, directory))
                continue;

            var command = target.CleanCommands[directory];
            // uv hardlinks cache files into environments, so a name that vanishes can leave its data on disk.
            // Only a file nothing else links to frees its bytes; one that was already in use that way never does.
            var soleOwned = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            var (beforeBytes, beforeFiles, youngFiles) = MeasureFolder(
                directory, AgeCutoffUtc(target, directory, DateTime.UtcNow), cancellationToken, soleOwned);
            var notRun = await TryRunCleanCommandAsync(
                target, directory, command, excludedEntryPaths, youngFiles, cancellationToken);

            if (notRun is not null)
            {
                logging.Warn($"Cleanup: '{directory}' of '{target.Id}' was left as it is; {notRun}.");
                skipped += beforeFiles;
                skippedBytes += beforeBytes;
                continue;
            }

            // What the folder holds now decides what was freed; a tool that said yes but left files behind
            // does not get credit for them.
            var (afterBytes, afterFiles, _) = MeasureFolder(directory, null, cancellationToken);
            foreach (var (file, length) in soleOwned)
            {
                if (!File.Exists(file))
                    freed += length;
            }

            deleted += Math.Max(0, beforeFiles - afterFiles);
            skipped += afterFiles;
            skippedBytes += afterBytes;
        }

        return new CleanupOutcome(freed, deleted, skipped, skippedBytes);
    }

    /// <summary>Runs one folder's clean command. Null when the tool ran and succeeded, otherwise the reason it
    /// did not (for the log).</summary>
    private async Task<string?> TryRunCleanCommandAsync(
        CleanupTarget target, string directory, DirectoryCleanCommand command,
        IReadOnlyCollection<string>? excludedEntryPaths, int youngFiles, CancellationToken cancellationToken)
    {
        if (target.NeedsElevation || ElevationService.IsElevatedWorkerProcess)
            return "an elevated run never starts it";

        // The tool is a user-writable file; an app that itself runs with administrator rights (UAC off, or
        // started as administrator) would start it with those rights.
        if (ElevationService.IsElevated)
            return "this app runs with administrator rights and the tool is a user-writable file";

        if (excludedEntryPaths is not null && excludedEntryPaths.Any(e => IsExcluded(e, [directory])))
            return "a row inside it is unticked and a whole-folder clean cannot keep it";

        if (youngFiles > 0)
            return $"{youngFiles} file(s) in it are younger than {target.MinFileAge}";

        // Released at once: the tool may remove the folder itself, which a held lock would forbid.
        using (var probe = CleanupSafety.TryLockForUse(directory))
        {
            if (probe is null)
                return "it could not be locked for use";
        }

        if (ResolveCleanTool(command) is not { } tool)
            return $"{command.ToolName} was not found";

        var arguments = command.Arguments
            .Select(argument => argument switch
            {
                DirectoryCleanCommand.FolderToken => directory,
                DirectoryCleanCommand.ParentFolderToken => Path.GetDirectoryName(directory) ?? directory,
                _ => argument,
            })
            .ToList();
        try
        {
            var result = await ToolRunner(tool, arguments, command.Timeout, cancellationToken, command.Environment);
            if (result.TimedOut)
                return $"{command.Label} ran past {command.Timeout.TotalSeconds:0} s; it was left to finish on its own";

            return result.ExitCode != 0 ? $"{command.Label} ended with exit code {result.ExitCode}" : null;
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception
                                       or InvalidOperationException or UnauthorizedAccessException)
        {
            return $"{command.Label} could not be started: {ex.Message}";
        }
    }

}
