using System.IO;
using UltimateUpdater.Models;

namespace UltimateUpdater.Services.Sources.Windows;

public sealed partial class WingetSource
{
    /// <summary>
    /// One plain `winget install` after the old version was removed. Not the ladder: there is nothing
    /// installed to upgrade, and no later rung may fall back to anything else. The id is checked the way
    /// every other winget call here checks it, because this also runs in the elevated worker.
    /// </summary>
    public async Task FreshInstallAsync(UpdateItem item, IProgress<InstallProgress> progress, CancellationToken cancellationToken)
    {
        if (!ProcessRunner.IsSafePositionalArgument(item.Id, allowCmdMetacharacters: true))
            throw new InvalidOperationException($"winget: refusing to install '{item.Id}'; that is not a plain package id.");

        progress.Report(new InstallProgress { PercentComplete = 0, StatusText = item.Name });

        var result = await ProcessRunner.RunStreamingAsync(
            "winget",
            FreshInstallArguments(item.Id, item.InstallScope, SafeSource(item)),
            InstallTimeout,
            segment => Report(progress, item.Name, segment),
            cancellationToken,
            stallWatch: StallWatchOptions.ForInstall,
            pseudoConsole: true);

        if (result.TimedOut)
            throw new InvalidOperationException($"winget install timed out for '{item.Id}'.");

        if (!IsInstallSuccess(result.ExitCode))
            throw new InvalidOperationException(FailureDetail("install", item.Id, result));

        progress.Report(new InstallProgress
        {
            PercentComplete = 100,
            StatusText = item.Name,
            RebootRequired = IsRebootRequired(result.ExitCode),
        });
    }

    /// <summary>The install command of a fresh install. With a known scope it names it, so winget does not pick
    /// the installer by its own preference (per-user first); a value that is not exactly one of the two scopes
    /// names none.</summary>
    internal static IReadOnlyList<string> FreshInstallArguments(string packageId, string? scope = null, string? source = null)
    {
        List<string> args =
        [
            "install", "--id", packageId, "--exact",
            "--silent", "--disable-interactivity",
            "--accept-package-agreements", "--accept-source-agreements",
        ];
        if (InstallScopes.Normalize(scope) is { } known)
            args.AddRange(["--scope", known]);
        args.AddRange(SourceArguments(source));
        return args;
    }

    /// <summary>`winget list --id &lt;id&gt; --exact --scope user|machine`, once per scope. Exactly one of them
    /// listing the package is a known scope; neither, both or any failure is "not known".</summary>
    public async Task<string?> GetInstalledScopeAsync(UpdateItem item, CancellationToken cancellationToken)
    {
        if (!ProcessRunner.IsSafePositionalArgument(item.Id, allowCmdMetacharacters: true))
            return null;

        try
        {
            var inUser = await IsListedInScopeAsync(item.Id, InstallScopes.User, cancellationToken);
            var inMachine = await IsListedInScopeAsync(item.Id, InstallScopes.Machine, cancellationToken);
            return inUser == inMachine ? null : inUser ? InstallScopes.User : InstallScopes.Machine;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            _logging.Warn($"winget: could not read the install scope of '{item.Id}': {ex.Message}");
            return null;
        }
    }

    private static async Task<bool> IsListedInScopeAsync(string id, string scope, CancellationToken cancellationToken)
    {
        var result = await ProcessRunner.RunAsync("winget", ListScopeArguments(id, scope), ShowTimeout, cancellationToken);
        return !result.TimedOut && result.ExitCode == 0
            && WingetUpgradeParser.ParseListVersion(result.StandardOutput, id) is not null;
    }

    internal static IReadOnlyList<string> ListScopeArguments(string packageId, string scope) =>
        ["list", "--id", packageId, "--exact", "--scope", scope, "--disable-interactivity", "--accept-source-agreements"];

    public bool CanUninstall(UpdateItem item) => ProcessRunner.IsSafePositionalArgument(item.Id, allowCmdMetacharacters: true);

    public async Task UninstallAsync(UpdateItem item, IProgress<InstallProgress> progress, CancellationToken cancellationToken)
    {
        if (!ProcessRunner.IsSafePositionalArgument(item.Id, allowCmdMetacharacters: true))
            throw new InvalidOperationException($"winget: refusing to uninstall '{item.Id}'; that is not a plain package id.");

        progress.Report(new InstallProgress { PercentComplete = 0, StatusText = item.Name });

        var result = await ProcessRunner.RunStreamingAsync(
            "winget",
            UninstallArguments(item.Id),
            InstallTimeout,
            segment => Report(progress, item.Name, segment),
            cancellationToken,
            stallWatch: StallWatchOptions.ForUninstall,
            stallIsUninstall: true);

        if (result.TimedOut)
            throw new InvalidOperationException($"winget uninstall timed out for '{item.Id}'.");

        if (!IsInstallSuccess(result.ExitCode))
            throw new InvalidOperationException(FailureDetail("uninstall", item.Id, result));

        // Some uninstallers end with success and remove nothing (an exe flavour of a package whose manifest
        // offers MSI), so the exit code alone cannot be trusted to say the old version is gone.
        if (await StaysListedAsync(ct => IsListedAsync(item.Id, ct), UninstallSettleTime, UninstallSettleStep, cancellationToken))
            throw new InvalidOperationException(
                $"winget reported the uninstall of '{item.Id}' as done, but the package is still installed.");

        progress.Report(new InstallProgress { PercentComplete = 100, StatusText = item.Name });
    }

    // An uninstaller may hand its work to a copy of itself and return at once; the package is given this
    // long to leave the list before it counts as not removed.
    private static readonly TimeSpan UninstallSettleTime = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan UninstallSettleStep = TimeSpan.FromSeconds(3);

    /// <summary>True when <paramref name="isListed"/> still answers yes after <paramref name="settleTime"/>,
    /// asked every <paramref name="step"/>; the first no ends the wait.</summary>
    internal static async Task<bool> StaysListedAsync(
        Func<CancellationToken, Task<bool>> isListed, TimeSpan settleTime, TimeSpan step, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + settleTime;
        while (true)
        {
            if (!await isListed(cancellationToken))
                return false;
            if (DateTime.UtcNow >= deadline)
                return true;
            await Task.Delay(step, cancellationToken);
        }
    }

    // A failed or timed out list call counts as "not listed": the check must never turn a real removal into
    // a reported failure.
    private static async Task<bool> IsListedAsync(string id, CancellationToken cancellationToken)
    {
        try
        {
            var result = await ProcessRunner.RunAsync(
                "winget", ["list", "--id", id, "--exact", "--disable-interactivity", "--accept-source-agreements"],
                ShowTimeout, cancellationToken);
            return !result.TimedOut && result.ExitCode == 0
                && WingetUpgradeParser.ParseListVersion(result.StandardOutput, id) is not null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or UntrustedToolException)
        {
            return false;
        }
    }

    /// <summary>The removal command. <paramref name="scope"/> ("machine" or "user") pins the removal to that
    /// scope: an elevated run without it would also take a per-user install of the same id.</summary>
    internal static IReadOnlyList<string> UninstallArguments(string packageId, string? scope = null)
    {
        List<string> arguments =
        [
            "uninstall", "--id", packageId, "--exact",
            "--silent", "--disable-interactivity", "--accept-source-agreements",
        ];
        if (scope is not null)
            arguments.AddRange(["--scope", scope]);

        return arguments;
    }

}
