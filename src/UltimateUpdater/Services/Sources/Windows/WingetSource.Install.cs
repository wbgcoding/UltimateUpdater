using System.IO;
using UltimateUpdater.Models;

namespace UltimateUpdater.Services.Sources.Windows;

public sealed partial class WingetSource
{
    public async Task InstallAsync(UpdateItem item, IProgress<InstallProgress> progress, CancellationToken cancellationToken)
    {
        // package ids come from winget's own output; one starting with '-' would arrive as an option
        if (!ProcessRunner.IsSafePositionalArgument(item.Id, allowCmdMetacharacters: true))
            throw new InvalidOperationException($"winget: refusing to install '{item.Id}'; that is not a plain package id.");

        progress.Report(new InstallProgress { PercentComplete = 0, StatusText = item.Name });

        // A deliberate rollback bypasses the upgrade ladder below: that ladder looks for winget's own idea of
        // the best upgrade, which a pinned downgrade must not do. One hash-verified attempt at the exact
        // requested version; a failure here is a real failure, never escalated further.
        if (item.PinnedVersion is { } pinnedVersion)
        {
            // The rollback target comes from history the unelevated user can edit, and this can run in
            // the elevated worker: a value shaped like an option must never reach winget's command line.
            if (!ProcessRunner.IsSafePositionalArgument(pinnedVersion, allowCmdMetacharacters: true))
                throw new InvalidOperationException($"winget: refusing to install '{item.Id}' at '{pinnedVersion}'; that is not a plain version.");

            var pinnedResult = await ProcessRunner.RunStreamingAsync(
                "winget",
                VersionPinnedInstallArguments(item.Id, pinnedVersion, SafeSource(item)),
                InstallTimeout,
                segment => Report(progress, item.Name, segment),
                cancellationToken,
                stallWatch: StallWatchOptions.ForInstall,
                pseudoConsole: true);

            if (pinnedResult.TimedOut)
                throw new InvalidOperationException($"winget install timed out for '{item.Id}'.");

            if (!IsInstallSuccess(pinnedResult.ExitCode))
                throw new InvalidOperationException(FailureDetail("install", item.Id, pinnedResult));

            progress.Report(new InstallProgress
            {
                PercentComplete = 100,
                StatusText = item.Name,
                RebootRequired = IsRebootRequired(pinnedResult.ExitCode),
            });
            return;
        }

        ProcessResult? last = null;
        string? lastLabel = null;
        var sawDidNothing = false;

        // Every rung's verdict, not just the last: the queue decides retry-unelevated from these codes.
        var attempts = new List<string>();

        // The ladder, not a single command: winget refuses an upgrade for several different reasons and
        // NAMES the remedy in its own message each time. Each rung is tried only when the
        // previous failure is one this rung actually addresses, so an ordinary failure still fails at once.
        foreach (var attempt in InstallLadder(item.Id, SafeSource(item)))
        {
            if (last is not null && !ShouldEscalate(last, lastLabel))
                break;

            cancellationToken.ThrowIfCancellationRequested();

            // Streamed: winget repaints a percentage and a "x MB / y MB" line as it downloads, so the row
            // shows live throughput instead of jumping 0 → 100.
            var result = await RunInstallStepAsync(attempt.Arguments, item.Name, progress, cancellationToken);

            if (result.TimedOut)
                throw new InvalidOperationException($"winget install timed out for '{item.Id}'.");

            if (IsInstallSuccess(result.ExitCode))
            {
                if (last is not null)
                    _logging.Info($"winget: '{item.Id}' went through on the '{attempt.Label}' attempt.");

                progress.Report(new InstallProgress
                {
                    PercentComplete = 100,
                    StatusText = item.Name,
                    RebootRequired = IsRebootRequired(result.ExitCode),
                });

                return;
            }

            last = result;
            lastLabel = attempt.Label;
            sawDidNothing |= DidNothing(result.ExitCode);
            attempts.Add($"[{attempt.Label}] {FailureDetail("install", item.Id, result)}");

            // No rung can help a user-scope package while running elevated; stop and hand the queue the
            // refusal it needs to retry unelevated.
            if (ElevationService.IsElevated && NeedsUserScopeRetry(attempts[^1]))
                break;
        }

        // Every ordinary rung refused with "no applicable upgrade" (0x8A15002B): winget knows a newer
        // version exists but does not consider it a match for THIS installation (architecture, install
        // type, scope, or an installed version it cannot compare). One more try: read the exact version
        // list winget itself offers and pin the install to the newest one, still through winget's normal
        // hash-verified path, never a `--force` fallback, which would reach the same class of package only
        // by disabling the installer hash check. Only while the ladder ended on such a refusal as well:
        // a later rung that genuinely ran and failed an installer is a real failure, not a rerun cue.
        string? offeredVersion = null;
        if (last is not null && sawDidNothing && IsInapplicableOutcome(last.ExitCode))
        {
            var versions = await ListVersionsAsync(item.Id, SafeSource(item), cancellationToken);
            offeredVersion = versions.FirstOrDefault();

            if (offeredVersion is not null)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var pinned = await RunInstallStepAsync(
                    VersionPinnedInstallArguments(item.Id, offeredVersion, SafeSource(item)), item.Name, progress, cancellationToken);

                if (pinned.TimedOut)
                    throw new InvalidOperationException($"winget install timed out for '{item.Id}'.");

                if (IsInstallSuccess(pinned.ExitCode))
                {
                    _logging.Info($"winget: '{item.Id}' went through on the version-pinned attempt ({offeredVersion}).");
                    progress.Report(new InstallProgress
                    {
                        PercentComplete = 100,
                        StatusText = item.Name,
                        RebootRequired = IsRebootRequired(pinned.ExitCode),
                    });
                    return;
                }

                last = pinned;
                attempts.Add($"[install --version {offeredVersion}] {FailureDetail("install", item.Id, pinned)}");
            }
        }

        throw LadderException(attempts, last!.ExitCode, offeredVersion);
    }

    private Task<ProcessResult> RunInstallStepAsync(
        IReadOnlyList<string> arguments, string name, IProgress<InstallProgress> progress, CancellationToken cancellationToken) =>
        RunOverride is { } run
            ? run(arguments)
            : ProcessRunner.RunStreamingAsync(
                "winget",
                arguments,
                InstallTimeout,
                segment => Report(progress, name, segment),
                cancellationToken,
                stallWatch: StallWatchOptions.ForInstall,
                pseudoConsole: true);

    /// <summary>The exact versions winget knows about for `id`, newest first, or empty on any failure:
    /// best effort, same fail-closed contract as everywhere else this app shells out to winget.</summary>
    private async Task<IReadOnlyList<string>> ListVersionsAsync(string packageId, string? source, CancellationToken cancellationToken)
    {
        try
        {
            var result = await RunQueryAsync(
                ["show", "--id", packageId, "--exact", "--versions", .. SourceArguments(source), "--disable-interactivity", "--accept-source-agreements"],
                ShowTimeout,
                cancellationToken);

            return result.TimedOut || result.ExitCode != 0
                ? []
                : WingetUpgradeParser.ParseVersionsList(result.StandardOutput);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            _logging.Warn($"winget: could not list versions for '{packageId}': {ex.Message}");
            return [];
        }
    }

    /// <summary>The re-check, one local call, no download: `winget list --id &lt;id&gt; --exact`.</summary>
    public async Task<string?> GetInstalledVersionAsync(UpdateItem item, CancellationToken cancellationToken)
    {
        var id = item.Id;
        if (!ProcessRunner.IsSafePositionalArgument(id, allowCmdMetacharacters: true))
            return null;

        try
        {
            var result = await ProcessRunner.RunAsync(
                "winget",
                ["list", "--id", id, "--exact", "--disable-interactivity", "--accept-source-agreements"],
                ShowTimeout,
                cancellationToken);

            return result.TimedOut || result.ExitCode != 0
                ? null
                : WingetUpgradeParser.ParseListVersion(result.StandardOutput, id);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            _logging.Warn($"winget: could not re-check the installed version of '{id}': {ex.Message}");
            return null;
        }
    }

    /// <summary>Still hash-verified, with no --force.</summary>
    internal static IReadOnlyList<string> VersionPinnedInstallArguments(string packageId, string version, string? source = null) =>
    [
        "install", "--id", packageId, "--exact", "--version", version,
        "--silent", "--disable-interactivity",
        "--accept-package-agreements", "--accept-source-agreements",
        .. SourceArguments(source),
    ];

    /// <summary>
    /// What an exhausted ladder throws. "No applicable upgrade" (0x8A15002B) is NOT a failed install: winget
    /// has no version that fits this installation, nothing was changed and the user did nothing wrong, so it
    /// travels as its own terminal outcome and the row reads "stuck" in caution rather than red. Every other
    /// exit code stays an ordinary failure. Classification is keyed ONLY on the LAST rung's own code: an
    /// earlier rung's 0x8A15002B must not excuse whatever a LATER rung reports (a genuine crash, access
    /// denied), since that later rung is what actually stopped the ladder. See
    /// <see cref="IsInapplicableOutcome"/> for what does count.
    /// </summary>
    internal static Exception LadderException(IReadOnlyList<string> attempts, int lastExitCode, string? offeredVersion = null)
    {
        var message = LadderFailure(attempts, lastExitCode, offeredVersion);

        return IsInapplicableOutcome(lastExitCode)
            ? new NotApplicableException(message)
            : new InvalidOperationException(message);
    }

    /// <summary>
    /// The message a failed ladder reports: EVERY rung, in order, not just the last one. Two readers depend
    /// on it: the queue decides from these codes whether to retry the job without administrator rights, and
    /// the row's Details view shows the user exactly what was attempted. "No applicable upgrade" is spelled
    /// out because on its own it reads like success; when the version-pinned rung also ran, the message names
    /// the exact version winget offered and still refused, so it answers "why" instead of repeating a code.
    /// </summary>
    internal static string LadderFailure(IReadOnlyList<string> attempts, int lastExitCode, string? offeredVersion = null)
    {
        var detail = string.Join(Environment.NewLine, attempts);

        if (!IsInapplicableOutcome(lastExitCode))
            return detail;

        var explanation = offeredVersion is { Length: > 0 }
            ? $"winget offers no version of this package that fits this installation (architecture, install type, or scope); not even version {offeredVersion}, the newest one it knows about, which was tried and refused for the same reason."
            : "winget changed nothing; every variant this app knows how to try was refused.";

        return detail + Environment.NewLine + explanation;
    }

    /// <summary>One way of asking winget to do the upgrade, and what to call it in the log.</summary>
    internal readonly record struct WingetAttempt(string Label, IReadOnlyList<string> Arguments);

    /// <summary>
    /// The attempts, in order. Every one keeps --silent and --disable-interactivity: nothing here may ever
    /// put a window in front of the user in the middle of an unattended batch.
    /// 1. The plain upgrade, WITH --include-unknown: winget's own message asks for exactly that when a
    /// package's installed version cannot be determined. The scan passes it too, so the two agree about
    /// what is upgradable.
    /// 2. The same, pinned to the USER scope: winget reports "a newer version is available but does not
    /// apply to your system" when the version it found does not match the scope the package is installed
    /// in (Bitcoin Core, installed per-user).
    /// 3. install instead of upgrade. Some packages have no upgrade path registered but install cleanly
    /// over themselves; --include-unknown is not valid here and is left off.
    /// `--force`, which winget documents as overriding "the installer hash check as well as any other
    /// checks that might prevent the installer from proceeding", must never become a rung: for a package
    /// whose applicability gate (0x8A15002B) survives every rung above, the cost would be the installer
    /// hash check on every package this ladder reaches. InstallAsync's version-pinned attempt (below the
    /// loop this builds) reaches the same class of package without that trade: it still verifies the hash,
    /// and tells winget exactly which version to install instead of letting its applicability check refuse
    /// an upgrade it cannot place.
    /// </summary>
    private const string UserScopeRungLabel = "upgrade --scope user";

    internal static IReadOnlyList<WingetAttempt> InstallLadder(string packageId, string? source = null) =>
    [
        new("upgrade", InstallArguments(packageId, source)),
        new(UserScopeRungLabel, [.. InstallArguments(packageId, source), "--scope", "user"]),
        new("install", [
            "install", "--id", packageId, "--exact",
            "--silent", "--disable-interactivity",
            "--accept-package-agreements", "--accept-source-agreements",
            .. SourceArguments(source),
        ]),
    ];

    /// <summary>
    /// Whether the next rung is worth trying. Only for refusals another rung can actually address: winget
    /// declining to do anything, or refusing over scope/elevation. A genuine failure (a bad hash, no disk, a
    /// download that died) is reported straight away rather than repeated three times.
    /// </summary>
    private static bool ShouldEscalate(ProcessResult result, string? label) =>
        ShouldEscalate(result.ExitCode, label,
            NeedsUserScopeRetry(ToolOutput.Summarize(result.StandardOutput, result.StandardError, result.ExitCode)));

    /// <summary>The decision itself. The user-scope rung answers 0x8A150014 ("no installed package found")
    /// for a machine-wide package because it looks only at the user scope: that is the rung not applying,
    /// not a verdict on the package, so the next rung still runs.</summary>
    internal static bool ShouldEscalate(int exitCode, string? label, bool needsUserScopeRetry) =>
        DidNothing(exitCode)
        || (label == UserScopeRungLabel && unchecked((uint)exitCode) == 0x8A150014u)
        || needsUserScopeRetry;

    /// <summary>
    /// --id + --exact so a package is never resolved by fuzzy name match; winget verifies the installer hash
    /// from its manifest itself and aborts on mismatch. --silent also keeps the updated
    /// application from opening itself: it hands the vendor's installer its own quiet switch, so no finish
    /// page and no "launch now" box is left ticked. --disable-interactivity stops winget prompting on top
    /// of that. Nothing here may become --interactive, --wait or --open-logs: each puts a window in front
    /// of the user in the middle of an unattended batch.
    /// </summary>
    internal static IReadOnlyList<string> InstallArguments(string packageId, string? source = null) =>
    [
        "upgrade", "--id", packageId, "--exact",
        "--silent", "--disable-interactivity",
        "--accept-package-agreements", "--accept-source-agreements",
        // The scan passes this too; the two commands have to agree about what counts as upgradable,
        // otherwise winget lists packages as upgradable and then refuses to upgrade them ("Die Versionsnummer dieses
        // Pakets kann nicht bestimmt werden…", PokeMMO).
        "--include-unknown",
        .. SourceArguments(source),
    ];

    /// <summary>The one deliberate exception to "never --interactive": a single user-triggered retry,
    /// in-process and unelevated only, no ladder.</summary>
    public async Task InstallInteractiveAsync(UpdateItem item, IProgress<InstallProgress> progress, CancellationToken cancellationToken)
    {
        if (!ProcessRunner.IsSafePositionalArgument(item.Id, allowCmdMetacharacters: true))
            throw new InvalidOperationException($"winget: refusing to install '{item.Id}'; that is not a plain package id.");

        progress.Report(new InstallProgress { PercentComplete = 0, StatusText = item.Name });

        var result = await ProcessRunner.RunStreamingAsync(
            "winget",
            InteractiveInstallArguments(item.Id, SafeSource(item)),
            InstallTimeout,
            segment => Report(progress, item.Name, segment),
            cancellationToken);

        if (result.TimedOut)
            throw new InvalidOperationException($"winget interactive install timed out for '{item.Id}'.");

        if (!IsInstallSuccess(result.ExitCode))
            throw new InvalidOperationException(FailureDetail("install", item.Id, result));

        progress.Report(new InstallProgress
        {
            PercentComplete = 100,
            StatusText = item.Name,
            RebootRequired = IsRebootRequired(result.ExitCode),
        });
    }

    /// <summary>
    /// The normal ladder's first rung, minus --silent and --disable-interactivity, plus --interactive:
    /// built by filtering <see cref="InstallArguments"/> rather than duplicating it, so the two can never
    /// drift apart (proven by <c>WingetInstallLadderTests</c>: no --silent, otherwise identical).
    /// </summary>
    internal static IReadOnlyList<string> InteractiveInstallArguments(string packageId, string? source = null) =>
    [
        .. InstallArguments(packageId, source).Where(arg => arg is not ("--silent" or "--disable-interactivity")),
        "--interactive",
    ];

}
