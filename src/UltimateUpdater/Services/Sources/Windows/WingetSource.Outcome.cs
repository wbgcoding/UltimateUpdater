namespace UltimateUpdater.Services.Sources.Windows;

public sealed partial class WingetSource
{
    /// <summary>
    /// The item installed, but a reboot is needed to finish: winget passes the installer's own
    /// ERROR_SUCCESS_REBOOT_* codes straight through. These still count as success (IsInstallSuccess);
    /// this only tells the user a reboot is pending.
    /// </summary>
    internal static bool IsRebootRequired(int exitCode) =>
        exitCode is 1641 or 3010 || unchecked((uint)exitCode) == 0x8A150109u;

    /// <summary>
    /// winget refuses to touch a package installed for the current user while it is running as an
    /// administrator, and the elevated helper always is. The app catches this and retries in-process, the
    /// one thing that can succeed.
    /// This is NOT only about removing. The winget code for it is
    /// APPINSTALLER_CLI_ERROR_ADMIN_CONTEXT_ACTION_PROHIBITED (0x8A15007D / -1978335107): "the requested
    /// operation is not permitted from an administrator context on packages installed within the user
    /// scope", so an upgrade hits it exactly like an uninstall (Bitcoin Core is installed that way).
    /// APPINSTALLER_CLI_ERROR_INSTALLER_PROHIBITS_ELEVATION (0x8A150056) is the same situation from the
    /// other side: the installer itself refuses to run elevated. The answer is identical.
    /// Matched on the codes in both spellings AND on the stable part of the wording, so a translated
    /// Windows still hits it.
    /// </summary>
    internal static bool NeedsUserScopeRetry(string? output) =>
        output is { Length: > 0 }
        && (output.Contains("0x8A15002B", StringComparison.OrdinalIgnoreCase)
            || output.Contains("0x8A15007D", StringComparison.OrdinalIgnoreCase)
            || output.Contains("-1978335107", StringComparison.Ordinal)
            || output.Contains("0x8A150056", StringComparison.OrdinalIgnoreCase)
            || output.Contains("-1978335146", StringComparison.Ordinal)
            || output.Contains("when running with administrator", StringComparison.OrdinalIgnoreCase)
            || output.Contains("from an administrator context", StringComparison.OrdinalIgnoreCase)
            || output.Contains("cannot be run from an administrator", StringComparison.OrdinalIgnoreCase)
            || output.Contains("installed for user scope", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// ERROR_INSTALL_ALREADY_RUNNING (1618, HRESULT 0x80070652): Windows Installer allows only ONE classic
    /// MSI transaction machine-wide and refuses every other one that starts alongside it. With installs
    /// running concurrently this is an expected outcome whenever two installs land on an MSI-based package
    /// at once, so the queue retries an item refused this way once, serially, instead of reporting a hard
    /// failure. Matched like <see cref="NeedsUserScopeRetry"/>: both numeric spellings winget's
    /// pass-through can produce (<see cref="FailureDetail"/>'s "exit 0x########" text), plus the
    /// installer's own wording, since a vendor installer wrapping MSI can report the condition as plain
    /// text under an unrelated, generic exit code.
    /// </summary>
    internal static bool IsAnotherInstallationRunning(string? output) =>
        output is { Length: > 0 }
        && (output.Contains("exit 0x00000652", StringComparison.OrdinalIgnoreCase)
            || output.Contains("exit 0x80070652", StringComparison.OrdinalIgnoreCase)
            || output.Contains("Another installation is already in progress", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// winget passes an installer's own exit code straight through, and several of those mean success:
    /// 3010/1641 are "installed, reboot needed"; treating them as failures was a large part of why
    /// updates "mostly failed". A reboot-required update IS installed. Everything genuinely wrong still
    /// surfaces, with the real code and output carried back for the row's Details view.
    /// </summary>
    internal static bool IsInstallSuccess(int exitCode) =>
        exitCode is 0
            or 1641                          // ERROR_SUCCESS_REBOOT_INITIATED
            or 3010                          // ERROR_SUCCESS_REBOOT_REQUIRED
            || unchecked((uint)exitCode) is 0x8A150109u;  // reboot required to install (winget code)

    /// <summary>
    /// APPINSTALLER_CLI_ERROR_UPDATE_NOT_APPLICABLE (0x8A15002B): winget did NOTHING. Every command here
    /// names one exact package that the scan had just seen an upgrade for, so "nothing applicable" means
    /// winget and the scan disagree, not that the work is done. Treating it as success let Bitcoin Core
    /// report a successful update while staying at 31.0.0 (the elevated attempt could not act on a
    /// user-scope package and the row went green). It is treated as "retry unelevated once, then say so
    /// plainly".
    /// </summary>
    internal static bool DidNothing(int exitCode) => unchecked((uint)exitCode) is 0x8A15002Bu;

    /// <summary>
    /// Whether a ladder's TERMINAL rung, the one that actually stopped it, reports one of winget's own
    /// "nothing to act on" codes, as opposed to a genuine failure. Broader than <see cref="DidNothing"/> by
    /// exactly one code: APPINSTALLER_CLI_ERROR_NO_APPLICATIONS_FOUND (0x8A150014, "no installed package
    /// found matching input criteria"). A real OpenJDK ladder reported 0x8A15002B on rung 1 and 0x8A150014
    /// on rung 2 (the terminal rung), a differently worded but equally harmless refusal; checking only
    /// rung 1, or only 0x8A15002B on rung 2, both missed it and reported the row red. Still keyed on ONE
    /// rung's own code: scanning every rung would excuse a LATER rung's genuine crash because an EARLIER
    /// one said "not applicable" first.
    /// </summary>
    internal static bool IsInapplicableOutcome(int exitCode) =>
        DidNothing(exitCode) || unchecked((uint)exitCode) is 0x8A150014u;

    /// <summary>
    /// winget's own APPINSTALLER_CLI_ERROR_INSTALL_TECHNOLOGY_DIFFERENT: a newer version is available, but
    /// it packages differently than what is already installed (MSI to MSIX and similar). winget refuses
    /// to upgrade in place, and it comes back on every scan until the old one is removed by hand.
    /// </summary>
    internal static bool IsDifferentInstallTechnology(int exitCode) =>
        unchecked((uint)exitCode) == 0x8A15008Eu;

    /// <summary>
    /// winget's own APPINSTALLER_CLI_ERROR_NO_UNINSTALL_INFO_FOUND (0x8A15002F): the update has to remove the
    /// old version first, and the old version registered no uninstall command, so there is nothing for
    /// winget to run. Only removing the old version by hand helps.
    /// </summary>
    internal static bool IsNoUninstallInfo(int exitCode) =>
        unchecked((uint)exitCode) == 0x8A15002Fu;

    /// <summary>
    /// winget's own APPINSTALLER_CLI_ERROR_INSTALLER_HASH_MISMATCH (0x8A150011): the downloaded installer does
    /// not match the hash in the package source. That happens while the source still lists the old hash of a
    /// file the vendor has since replaced, and clears once the source catches up; nothing on this PC is wrong.
    /// </summary>
    internal static bool IsInstallerHashMismatch(int exitCode) =>
        unchecked((uint)exitCode) == 0x8A150011u;

    /// <summary>
    /// winget passes an installer's own exit code straight through. A genuine OS-killed-the-process NTSTATUS
    /// lives in the narrow 0xC0000000-0xC0000FFF band: FACILITY_NONE, severity "error", the "0xC0000" prefix
    /// every Windows crash code shares (STATUS_ACCESS_VIOLATION 0xC0000005, STATUS_STACK_BUFFER_OVERRUN
    /// 0xC0000409, STATUS_HEAP_CORRUPTION 0xC0000374, STATUS_STACK_OVERFLOW 0xC00000FD, and the real exit
    /// code of a vendor setup that crashed after winget downloaded and hash-verified it). A plain
    /// `&gt;= 0xC0000000` range would also catch every ordinary negative exit code (-1 is 0xFFFFFFFF,
    /// InstallShield's documented -1/-3/-12), misreporting a plain failure as a crash and discarding
    /// winget's real diagnostic text for it (see <see cref="FailureDetail"/>).
    /// One code inside the band is carved back out, like 3010/1641 are carved out of "failure":
    /// STATUS_CONTROL_C_EXIT (0xC000013A) is what a process reports when it was TERMINATED (a stop, a
    /// console close, a parent tearing the tree down), not when it broke; calling that a vendor crash
    /// blames the installer for something the machine did.
    /// </summary>
    internal static bool IsVendorInstallerCrash(int exitCode)
    {
        var code = unchecked((uint)exitCode);
        return code is >= 0xC0000000u and <= 0xC0000FFFu && code != ControlCExitCode;
    }

    /// <summary>STATUS_CONTROL_C_EXIT: killed from outside, not a crash of its own.</summary>
    private const uint ControlCExitCode = 0xC000013Au;

    /// <summary>Raw failure text for Details: the TAIL of winget's output plus exit code, never empty; a
    /// vendor-crash lead-in keeps the tail too.</summary>
    internal static string FailureDetail(string action, string id, ProcessResult result)
    {
        var summary = ToolOutput.Summarize(result.StandardOutput, result.StandardError, result.ExitCode);

        if (IsVendorInstallerCrash(result.ExitCode))
        {
            var crashSentence = string.Format(
                LocalizationService.Instance["WingetVendorInstallerCrashed"], $"0x{result.ExitCode:X8}");
            return $"{crashSentence} {summary}";
        }

        return $"winget {action} failed for '{id}' (exit 0x{result.ExitCode:X8}). {summary}";
    }

}
