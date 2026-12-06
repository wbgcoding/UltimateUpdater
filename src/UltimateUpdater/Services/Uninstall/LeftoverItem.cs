namespace UltimateUpdater.Services.Uninstall;

/// <summary>What a leftover is.</summary>
public enum LeftoverKind
{
    /// <summary>A folder (install folder, user data folder, program data folder).</summary>
    Folder,

    /// <summary>A registry key below Software\&lt;publisher&gt;\&lt;program&gt;.</summary>
    RegistryKey,

    /// <summary>A Start menu or desktop shortcut (.lnk) whose target is gone.</summary>
    Shortcut,
}

/// <summary>Who removes a leftover: the app itself, or the elevated worker (machine-wide places).</summary>
public enum LeftoverLane
{
    /// <summary>The user profile and HKCU: removed in-process, unelevated.</summary>
    User,

    /// <summary>Program Files, ProgramData, HKLM and all-users shortcuts: removed by the elevated worker.</summary>
    Machine,
}

/// <summary>Which rule found a leftover. A fixed set chosen by the scanner, never text taken from the folder or key it describes.</summary>
public enum LeftoverReason
{
    /// <summary>Not recorded (an entry made before reasons existed).</summary>
    None,

    /// <summary>The install folder the removed program's own entry named.</summary>
    InstallFolder,

    /// <summary>A folder named like the publisher, holding a folder named like the program.</summary>
    PublisherAndNameFolder,

    /// <summary>A registry key under the publisher's key, named like the program.</summary>
    PublisherAndNameKey,

    /// <summary>A shortcut whose target lay inside the install folder and is gone.</summary>
    ShortcutIntoInstallFolder,

    /// <summary>A shortcut named like the program whose target is gone.</summary>
    ShortcutTargetGone,

    /// <summary>A folder found by the program's name alone.</summary>
    NameOnly,

    /// <summary>Anything else that looks like a trace of the program.</summary>
    Other,
}

/// <summary>
/// One thing a removed program left behind. <see cref="Preselected"/> is true only for a certain match (the
/// install folder, an exact publisher plus name folder or key, a shortcut into the install folder); every other
/// hit is listed unticked. A leftover is a snapshot: whoever removes it judges it again first.
/// <see cref="IsLowerBound"/> is true when the size walk hit its depth or file limit: the real size is larger.
/// </summary>
public sealed record LeftoverItem(
    LeftoverKind Kind,
    LeftoverLane Lane,
    string Path,
    string DisplayName,
    bool Preselected,
    long SizeBytes,
    bool IsLowerBound = false,
    LeftoverReason Reason = LeftoverReason.None);

/// <summary>The removed program the scan looks for traces of. Name and publisher come from the program's
/// registry entry and are untrusted text; they only ever select what to look at, never what to run.</summary>
public sealed record LeftoverSubject(string Key, string Name, string Publisher, string InstallLocation)
{
    public static LeftoverSubject From(InstalledProgramEntry entry) =>
        new(entry.Key, entry.Name, entry.Publisher, entry.InstallLocation);
}
