using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Data;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Models;
using UltimateUpdater.Services.Sources;

namespace UltimateUpdater.ViewModels.Main;

// Install pre-flight: the disk, metered and battery lines, the pre-flight window, and closing the programs that block a batch.
public partial class MainViewModel
{
    /// <summary>Whether the machine has room for the whole candidate list, blocked rows included, before any of it is queued. An installer needs the download plus the unpacked copy, so <see cref="Services.Install.DiskSpaceCheck"/> doubles the known sizes and compares them with the smaller of the system drive's and the temp drive's free space. Null when there is nothing to warn about, including when no size is known: <see cref="Services.Install.DiskSpaceVerdict.IsShort"/> is never true on a guess.</summary>
    private InstallPreflightLineViewModel? BuildDiskSpaceLine(IReadOnlyList<UpdateRowViewModel> candidates)
    {
        // The row's own figure, enrichment included: the source's scan often reports no size.
        var sizes = candidates.Select(row => row.DownloadSizeBytes).ToList();
        var freeSystem = SafeFreeBytes(Path.GetPathRoot(Environment.SystemDirectory));
        var freeTemp = SafeFreeBytes(Path.GetPathRoot(Path.GetTempPath()));
        var verdict = Services.Install.DiskSpaceCheck.Evaluate(sizes, freeSystem, freeTemp);

        if (!verdict.IsShort)
            return null;

        // Unknown sizes are named separately and never folded into the required-bytes figure.
        var text = string.Format(Loc["InstallSpaceShort"], FormatBytes(verdict.FreeBytes), FormatBytes(verdict.RequiredBytes));
        if (verdict.UnknownCount > 0)
            text += " " + string.Format(Loc[verdict.UnknownCount == 1 ? "InstallSpaceUnknownOne" : "InstallSpaceUnknown"], verdict.UnknownCount);

        return new InstallPreflightLineViewModel(
            text, isCritical: true, actionText: Loc["InstallSpaceOpenCleanup"], action: ShowCleanup);
    }

    /// <summary>An unreadable drive (removed root, permissions) must not produce a false "short" warning: treated as unlimited, like every other environment probe here.</summary>
    private static long SafeFreeBytes(string? root)
    {
        if (root is null)
            return long.MaxValue;

        try
        {
            return new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return long.MaxValue;
        }
    }

    /// <summary>Metered with at least one known size above zero warns with the total size; starting stays possible. With no known size there is nothing to quote, so it stays silent.</summary>
    private InstallPreflightLineViewModel? BuildMeteredLine(IReadOnlyList<UpdateRowViewModel> candidates)
    {
        var isMetered = IsMeteredOverride ?? MeteredConnection.IsMetered;
        if (!isMetered())
            return null;

        var knownTotal = candidates.Sum(row => row.DownloadSizeBytes ?? 0L);
        if (knownTotal <= 0)
            return null;

        return new InstallPreflightLineViewModel(string.Format(Loc["InstallMeteredWarn"], FormatBytes(knownTotal)));
    }

    /// <summary>A line only when the battery is low and nothing is plugged in; an unknown line status or percentage never warns (<see cref="Services.Install.PowerPrecondition.ShouldWarn"/>).</summary>
    private InstallPreflightLineViewModel? BuildBatteryLine()
    {
        var (line, percent) = PowerStatusOverride is not null
            ? PowerStatusOverride()
            : (System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus,
               System.Windows.Forms.SystemInformation.PowerStatus.BatteryLifePercent);

        if (!Services.Install.PowerPrecondition.ShouldWarn(line, percent))
            return null;

        var wholePercent = (int)Math.Round(percent * 100);
        return new InstallPreflightLineViewModel(string.Format(Loc["InstallBatteryWarn"], wholePercent));
    }

    /// <summary>Opens the pre-flight window, owned by the active window like <see cref="Dialogs.ShowCore"/>, and returns whether Start was pressed. The test seam wins; with <see cref="Dialogs.SuppressInteractiveDialogs"/> (headless tests) it returns Cancel instead of a window nobody would click.</summary>
    private bool ShowInstallPreflight(InstallPreflightViewModel viewModel)
    {
        if (InstallPreflightOverride is not null)
            return InstallPreflightOverride(viewModel);

        if (Dialogs.SuppressInteractiveDialogs)
            return false;

        var window = new InstallPreflightWindow(viewModel);

        var owner = Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive)
                    ?? Application.Current?.MainWindow;

        if (owner is not null && owner.IsVisible && !ReferenceEquals(owner, window))
            window.Owner = owner;

        DialogKeyboard.ShowModal(window);
        return viewModel.Started;
    }

    /// <summary>"Close the program and continue": asks politely first (<c>CloseMainWindow</c>, up to 10 s, polled, never a blocking sleep on a UI-reachable path) and only after a second, separate confirmation kills what is left. True only when no blocking process remains, so a declined kill never lets the install start against an open program.</summary>
    internal static async Task<bool> CloseBlockingProcessesAsync(
        IReadOnlyList<string> processNames,
        Func<string, IReadOnlyList<System.Diagnostics.Process>>? processLookup = null,
        TimeSpan? gracePeriod = null,
        string? onlyInsideFolder = null,
        string? programName = null)
    {
        var stillRunning = new List<System.Diagnostics.Process>();
        try
        {
            return await CloseBlockingProcessesCoreAsync(
                processNames, stillRunning, processLookup ?? SafeProcessesByName, gracePeriod ?? TimeSpan.FromSeconds(10),
                onlyInsideFolder, programName);
        }
        finally
        {
            foreach (var process in stillRunning)
                process.Dispose();
        }
    }

    /// <summary>True when the process image lies under the Windows folder; an unreadable path counts as false.</summary>
    internal static bool RunsFromWindowsFolder(System.Diagnostics.Process process)
    {
        try
        {
            return IsUnderWindowsFolder(ProcessImage.TryGetPath(process.Id), Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>True when the process image lies inside <paramref name="folder"/>; an unreadable path is false.</summary>
    internal static bool RunsFromFolder(System.Diagnostics.Process process, string folder)
    {
        try
        {
            return ProcessImage.TryGetPath(process.Id) is { Length: > 0 } path
                   && Services.Install.InstallBlockers.IsInside(path, folder);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            return false;
        }
    }

    internal static bool IsUnderWindowsFolder(string? path, string? windowsFolder) =>
        !string.IsNullOrEmpty(path) && !string.IsNullOrEmpty(windowsFolder)
        && path.StartsWith(windowsFolder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

    private static async Task<bool> CloseBlockingProcessesCoreAsync(
        IReadOnlyList<string> processNames,
        List<System.Diagnostics.Process> stillRunning,
        Func<string, IReadOnlyList<System.Diagnostics.Process>> processLookup,
        TimeSpan gracePeriod,
        string? onlyInsideFolder,
        string? programName)
    {
        var exempt = new List<System.Diagnostics.Process>();
        foreach (var name in processNames)
        {
            // Checked again here, not only where the names were detected: this step reaches a live process, and a name resolves to whatever runs under it now. Killing this app would abandon the install it is clearing the way for.
            if (Services.Install.InstallBlockers.IsNeverClosed(name))
                continue;

            foreach (var process in processLookup(name))
            {
                // The caller's finally disposes every handle, skipped ones included.
                stillRunning.Add(process);

                if (process.Id == Environment.ProcessId)
                    continue;

                // A short name ("ssh", "bash") also belongs to Windows' own OpenSSH and WSL. Those run from the Windows folder, which no update writes to, so they are never closed.
                if (RunsFromWindowsFolder(process))
                {
                    exempt.Add(process);
                    continue;
                }

                // A Store app is only its own package's processes; a same-named program elsewhere, or one whose image cannot be read, is left alone.
                if (onlyInsideFolder is not null && !RunsFromFolder(process, onlyInsideFolder))
                {
                    exempt.Add(process);
                    continue;
                }

                try
                {
                    if (!process.HasExited)
                        process.CloseMainWindow();
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    // Already gone, or no main window to ask; the wait and force-kill pass below checks HasExited itself.
                }
            }
        }

        // This app's own process is collected for disposal only, never asked to close.
        var closing = stillRunning.Where(p => !IsThisProcess(p) && !exempt.Contains(p)).ToList();
        if (closing.Count == 0)
            return true;

        var deadline = DateTime.UtcNow + gracePeriod;
        while (DateTime.UtcNow < deadline && closing.Any(p => !SafeHasExited(p)))
            await Task.Delay(100);

        var survivors = closing.Where(p => !SafeHasExited(p)).ToList();
        if (survivors.Count == 0)
            return true;

        // The question names the program: it comes seconds after the pre-flight window closed, so without the name it is unclear what would be killed.
        var shownName = ForceKillDisplayName(programName, survivors);
        var forced = Dialogs.Confirm(
            string.Format(LocalizationService.Instance["InstallBlockerForceKillHeadline"], shownName),
            string.Format(LocalizationService.Instance["InstallBlockerForceKillBody"], shownName),
            destructive: true);
        if (!forced)
            return false;

        foreach (var process in survivors)
        {
            try
            {
                if (!process.HasExited)
                    process.Kill();
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // Best effort: a process that exited or refuses to die must not abort the rest of the batch.
            }
        }

        var killDeadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < killDeadline && survivors.Any(p => !SafeHasExited(p)))
            await Task.Delay(100);

        return survivors.All(SafeHasExited);
    }

    /// <summary>The program the force-kill question names: the row's program name, else the surviving processes' names ("TeamViewer, TeamViewer_Service").</summary>
    internal static string ForceKillDisplayName(string? programName, IReadOnlyList<System.Diagnostics.Process> survivors)
    {
        if (!string.IsNullOrWhiteSpace(programName))
            return programName.Trim();

        var names = survivors.Select(SafeProcessName).Where(name => name.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return names.Count > 0 ? string.Join(", ", names) : "?";
    }

    private static string SafeProcessName(System.Diagnostics.Process process)
    {
        try
        {
            return process.ProcessName;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return string.Empty;
        }
    }

    private static bool IsThisProcess(System.Diagnostics.Process process)
    {
        try
        {
            return process.Id == Environment.ProcessId;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private static int CurrentSessionId()
    {
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        return self.SessionId;
    }

    private static int? SessionIdOf(System.Diagnostics.Process process)
    {
        try
        {
            return process.SessionId;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Unreadable: kept in the list, because a program that cannot be inspected must still block.
            return null;
        }
    }

    private static IReadOnlyList<System.Diagnostics.Process> SafeProcessesByName(string name)
    {
        try
        {
            // Every session's processes come back; only this user's session can block an install or be closed by this app, so the rest are released at once.
            var sessionId = CurrentSessionId();
            var mine = new List<System.Diagnostics.Process>();
            foreach (var process in System.Diagnostics.Process.GetProcessesByName(name))
            {
                if (SessionIdOf(process) is not { } id || id == sessionId)
                    mine.Add(process);
                else
                    process.Dispose();
            }

            return mine;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return [];
        }
    }

    private static bool SafeHasExited(System.Diagnostics.Process process) => SafeHasExited(() => process.HasExited);

    internal static bool SafeHasExited(Func<bool> probe)
    {
        try
        {
            return probe();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Cannot ask (access denied, protected process): it may still run, so fail closed and keep the row blocked rather than install over a live program.
            return false;
        }
    }
}
