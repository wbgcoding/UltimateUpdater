using System.IO;
using System.Net.Http;
using System.Text.RegularExpressions;
using UltimateUpdater.Models;

namespace UltimateUpdater.Services.Sources.PackageManagers;

public sealed partial class PipSource
{
    protected override IReadOnlyList<string> InstallArguments(UpdateItem item) => InstallArgumentsFor(item);

    internal static IReadOnlyList<string> InstallArgumentsFor(UpdateItem item) =>
        ["-m", "pip", "install", "--upgrade", "--disable-pip-version-check", Requirement(item)];

    private static readonly Regex SafeVersion = new(
        @"^[0-9A-Za-z][0-9A-Za-z.+_!-]{0,63}$", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>
    /// The package pinned to the exact version the scan offered. A plain "--upgrade" makes pip quietly fall
    /// back to the installed version when the newest one cannot be resolved (a dependency without a build
    /// for this Python), and it exits 0 as if the upgrade had worked; the pin turns that into the real
    /// error. A version that is missing or not a plain version string keeps the unpinned name.
    /// The cmd opt-out is for the PEP 440 epoch ('1!2.0'): the interpreter is python.exe, never a batch file,
    /// and <c>SafeVersion</c> already limits the characters.
    /// </summary>
    internal static string Requirement(UpdateItem item)
    {
        var name = PackageName(item);
        var version = item.AvailableVersion;
        return version is not null && SafeVersion.IsMatch(version) && ProcessRunner.IsSafePositionalArgument(version, allowCmdMetacharacters: true)
            ? $"{name}=={version}"
            : name;
    }

    protected override IReadOnlyList<string>? UninstallArguments(UpdateItem item) =>
        ["-m", "pip", "uninstall", "-y", "--disable-pip-version-check", PackageName(item)];

    /// <summary>
    /// A machine-wide Python keeps its site-packages under Program Files, so an unelevated upgrade
    /// there dies with a permission error. Pip's own advice in exactly that case is a per-user install,
    /// so the upgrade is retried with --user; no elevation, landing in the user's own site-packages.
    /// Never applies to the self-upgrade case above, which already runs safely through the interpreter,
    /// nor to a virtual environment, where pip refuses --user outright and the retry would only bury the
    /// real first error.
    /// </summary>
    protected override IReadOnlyList<string>? RetryInstallArguments(UpdateItem item, ProcessResult firstAttempt) =>
        RetryArgumentsFor(item, firstAttempt);

    internal static IReadOnlyList<string>? RetryArgumentsFor(UpdateItem item, ProcessResult firstAttempt) =>
        !IsSelfUpgrade(item) && !IsVirtualEnv(InterpreterPath(item)) && NeedsUserScopeRetry(firstAttempt)
            ? ["-m", "pip", "install", "--upgrade", "--user", "--disable-pip-version-check", Requirement(item)]
            : null;

    /// <summary>A venv marks itself with pyvenv.cfg beside its interpreter (Scripts) or one level above it.</summary>
    internal static bool IsVirtualEnv(string pythonExe)
    {
        try
        {
            var dir = Path.GetDirectoryName(pythonExe);
            if (string.IsNullOrEmpty(dir))
                return false;

            return File.Exists(Path.Combine(dir, "pyvenv.cfg"))
                   || (Path.GetDirectoryName(dir) is { Length: > 0 } parent && File.Exists(Path.Combine(parent, "pyvenv.cfg")));
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>The message detail for a failed install. After a per-user retry that also failed, the first
    /// attempt's output stays in it: that is where the actual reason usually is.</summary>
    internal static string FailureDetail(ProcessResult firstAttempt, ProcessResult? retry)
    {
        var first = ToolOutput.Summarize(firstAttempt.StandardOutput, firstAttempt.StandardError, firstAttempt.ExitCode);
        return retry is null
            ? first
            : $"{first} Retrying as a per-user install also failed: {ToolOutput.Summarize(retry.StandardOutput, retry.StandardError, retry.ExitCode)}";
    }

    internal static bool IsSelfUpgrade(UpdateItem item) =>
        string.Equals(PackageName(item), "pip", StringComparison.OrdinalIgnoreCase);

    private static readonly string[] BrokenPipSignals = ["modulenotfounderror: no module named 'pip'"];

    /// <summary>
    /// A previous broken self-upgrade; can leave pip's own package half-replaced, so EVERY pip command
    /// fails this way until pip itself is repaired, not just a self-upgrade attempt; reproduced live via
    /// a failed 'headroom-ai' install. `python -m ensurepip --upgrade`, run through the SAME interpreter
    /// the failed install itself used, reinstalls pip from Python's own bundled copy, no network needed,
    /// and is the officially documented repair for exactly this. The repair fixes pip, not the package the
    /// user actually asked for, so this reports failure with a clear explanation rather than a false
    /// success; Retry now installs the real target.
    /// </summary>
    public override async Task InstallAsync(UpdateItem item, IProgress<Models.InstallProgress> progress, CancellationToken cancellationToken)
    {
        var packageName = PackageName(item);
        GuardPackageId(packageName);

        progress.Report(new Models.InstallProgress { PercentComplete = 0, StatusText = item.Name });

        var executable = ExecutableFor(item);

        var result = await ProcessRunner.RunStreamingAsync(
            executable, InstallArguments(item), InstallTimeout,
            segment => ReportSegment(progress, item.Name, segment), cancellationToken, Utf8Environment,
            stallWatch: StallWatchOptions.ForInstall);

        var firstAttempt = result;
        ProcessResult? retried = null;
        if (!result.TimedOut && !IsInstallSuccess(result) && RetryInstallArguments(item, result) is { } retryArguments)
        {
            result = retried = await ProcessRunner.RunStreamingAsync(
                executable, retryArguments, InstallTimeout,
                segment => ReportSegment(progress, item.Name, segment), cancellationToken, Utf8Environment,
                stallWatch: StallWatchOptions.ForInstall);
        }

        if (result.TimedOut)
            throw new InvalidOperationException($"{Id}: install timed out for '{packageName}'.");

        if (IsInstallSuccess(result))
        {
            progress.Report(new Models.InstallProgress { PercentComplete = 100, StatusText = item.Name });
            return;
        }

        var detail = FailureDetail(firstAttempt, retried);

        var blocked = PipInstallFailure.Classify(AllOutput(firstAttempt, retried), packageName);
        if (blocked.Kind != PipFailureKind.None)
        {
            var version = item.AvailableVersion ?? string.Empty;
            if (!string.IsNullOrEmpty(version))
                BlockedStore.Add(InterpreterPath(item), packageName, version);

            // Nothing was changed and nothing went wrong on the user's side: this version cannot be
            // installed on this Python, so the row is "stuck", not failed.
            throw new NotApplicableException($"{PipInstallFailure.BuildMessage(packageName, version, blocked)} {detail}");
        }

        if (!IsSelfUpgrade(item) && LooksLikeBrokenPip(detail))
        {
            Logging.Warn($"pip: '{packageName}' failed because pip's own installation is broken; repairing with 'python -m ensurepip --upgrade'.");

            // Starting a process from inside this branch needs its own guard: a missing or unrunnable
            // interpreter throws Win32Exception here, and unguarded that exception would REPLACE the real
            // pip failure the user is waiting to be told about. A repair that cannot even start is simply
            // a repair that did not happen.
            ProcessResult? repair = null;
            try
            {
                repair = await ProcessRunner.RunAsync(executable, ["-m", "ensurepip", "--upgrade"], InstallTimeout, cancellationToken, Utf8Environment);
            }
            catch (Exception repairFailure) when (
                repairFailure is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
            {
                Logging.Warn($"pip: the repair could not be started: {repairFailure.Message}");
            }

            if (repair is { ExitCode: 0 })
            {
                throw new InvalidOperationException(
                    $"{Id}: pip's own installation was broken and has been repaired automatically. Install '{packageName}' again now that pip works.");
            }
        }

        throw new InvalidOperationException($"{Id}: install failed for '{packageName}'. {detail}");
    }

    private static string AllOutput(ProcessResult firstAttempt, ProcessResult? retry) =>
        firstAttempt.StandardError + "\n" + firstAttempt.StandardOutput
        + (retry is null ? "" : "\n" + retry.StandardError + "\n" + retry.StandardOutput);

    internal static bool LooksLikeBrokenPip(string? text) =>
        text is not null && BrokenPipSignals.Any(signal => text.Contains(signal, StringComparison.OrdinalIgnoreCase));

    private static readonly string[] PermissionDeniedSignals =
    [
        "permission denied", "access is denied", "[winerror 5]", "errno 13",
        "could not install packages due to an oserror", "consider using the `--user` option",
    ];

    /// <summary>
    /// A merely LOCKED file reports the same "access is denied" wording, and --user is the wrong answer
    /// there: the location is writable, so the retry would quietly plant a second, shadowing copy in the
    /// user site instead of updating the one that is in use. Measured on a per-user Python whose
    /// site-packages is writable, where the lock came from onnxruntime's native DLLs still being loaded
    /// by another process (rapidocr pulls those in). Closing the process is the only real fix.
    /// </summary>
    private static readonly string[] FileInUseSignals =
    [
        "[winerror 32]", "used by another process",
    ];

    /// <summary>True when pip's failure was a read-only install location that a --user install avoids.</summary>
    internal static bool NeedsUserScopeRetry(ProcessResult result)
    {
        if (result.ExitCode == 0)
            return false;

        var output = result.StandardError + "\n" + result.StandardOutput;

        if (FileInUseSignals.Any(signal => output.Contains(signal, StringComparison.OrdinalIgnoreCase)))
            return false;

        return PermissionDeniedSignals.Any(signal => output.Contains(signal, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Same executable-per-item routing as install; the base class always runs an uninstall
    /// through the source's single fixed <c>Executable</c>, which cannot know which interpreter a
    /// package belongs to.</summary>
    public override async Task UninstallAsync(UpdateItem item, IProgress<Models.InstallProgress> progress, CancellationToken cancellationToken)
    {
        var packageName = PackageName(item);
        GuardPackageId(packageName);

        var arguments = UninstallArguments(item)
            ?? throw new NotSupportedException($"{Id} cannot uninstall '{packageName}'.");

        progress.Report(new Models.InstallProgress { PercentComplete = 0, StatusText = item.Name });

        var result = await ProcessRunner.RunStreamingAsync(
            ExecutableFor(item), arguments, InstallTimeout,
            segment => ReportSegment(progress, item.Name, segment), cancellationToken, Utf8Environment);

        if (result.TimedOut)
            throw new InvalidOperationException($"{Id}: uninstall timed out for '{packageName}'.");

        if (!IsInstallSuccess(result))
        {
            var detail = ToolOutput.Summarize(result.StandardOutput, result.StandardError, result.ExitCode);
            throw new InvalidOperationException($"{Id}: uninstall failed for '{packageName}'. {detail}");
        }

        progress.Report(new Models.InstallProgress { PercentComplete = 100, StatusText = item.Name });
    }
}
