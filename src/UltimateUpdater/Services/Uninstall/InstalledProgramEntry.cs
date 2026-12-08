namespace UltimateUpdater.Services.Uninstall;

/// <summary>
/// One installed program or Store app as the uninstaller lists it. Every text here comes from the registry or
/// from a tool and is untrusted: nothing is run or opened from it before the removal planner has checked it.
/// </summary>
public sealed record InstalledProgramEntry
{
    /// <summary>
    /// The stable identity of the entry: the full registry key path ("HKLM\...\Uninstall\&lt;name&gt;") for a
    /// program, "appx:&lt;package full name&gt;" for a Store app.
    /// </summary>
    public required string Key { get; init; }

    public UninstallEntryKind Kind { get; init; } = UninstallEntryKind.Program;

    public required string Name { get; init; }

    public string Publisher { get; init; } = string.Empty;

    public string Version { get; init; } = string.Empty;

    public DateOnly? InstallDate { get; init; }

    /// <summary>The size the entry itself states (EstimatedSize), in bytes; null when it states none. A missing
    /// size is measured lazily from <see cref="InstallLocation"/> by <see cref="InstalledProgramSize"/>.</summary>
    public long? SizeBytes { get; init; }

    public string InstallLocation { get; init; } = string.Empty;

    public UninstallScope Scope { get; init; } = UninstallScope.Machine;

    /// <summary>The registry's QuietUninstallString, verbatim.</summary>
    public string QuietUninstallString { get; init; } = string.Empty;

    /// <summary>The registry's UninstallString, verbatim.</summary>
    public string UninstallString { get; init; } = string.Empty;

    /// <summary>The registry's ModifyPath, verbatim: the command that opens the program's own change or repair window. Empty when the entry has none (always for a Store app).</summary>
    public string ModifyPath { get; init; } = string.Empty;

    /// <summary>The registry's NoModify flag is 1: the program says it cannot be changed, whatever <see cref="ModifyPath"/> holds.</summary>
    public bool NoModify { get; init; }

    /// <summary>The registry's NoRepair flag is 1: the program says it cannot be repaired.</summary>
    public bool NoRepair { get; init; }

    /// <summary>The MSI product code ("{GUID}") when one of the uninstall strings is an msiexec call.</summary>
    public string? MsiProductCode { get; init; }

    /// <summary>The DisplayIcon value, verbatim; the icon itself comes from the icon cache.</summary>
    public string DisplayIcon { get; init; } = string.Empty;

    /// <summary>The winget package id, set only on an exact name and version match against `winget list`.</summary>
    public string? WingetId { get; init; }

    public string? PackageFullName { get; init; }

    public string? PackageFamilyName { get; init; }

    /// <summary>Driver packages only: the names of the present devices that use the package. Empty or null means no
    /// present device uses it. An entry with a value here is listed greyed and is never removed.</summary>
    public string? InUseBy { get; init; }

    /// <summary>Windows updates only: false when Windows does not allow removing the package (permanent, the servicing
    /// stack, a cumulative update, or any doubt). The default leaves every other entry kind unaffected.</summary>
    public bool WindowsAllowsRemoval { get; init; } = true;

    /// <summary>Steam entries only: the install folder exists but holds no file, so the game is most likely not installed any more.
    /// Set by the read (<see cref="UninstallEntryOrigin.MarkEmptyFolders"/>); false for every other entry.</summary>
    public bool InstallFolderEmpty { get; init; }

    /// <summary>True when the entry is a game: a launcher marker or a Store game manifest (<see cref="GameDetector"/>).
    /// Set by the read over the merged list; false for every other entry.</summary>
    public bool IsGame { get; init; }
}
