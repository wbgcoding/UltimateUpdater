namespace UltimateUpdater.Services.Cleanup;

/// <summary>One value of a registry key to put back: the name (empty for the default value), the Win32 type and the raw bytes.</summary>
public sealed class RestoreValueDto
{
    public string Name { get; set; } = string.Empty;

    public uint Type { get; set; }

    public byte[] Data { get; set; } = [];
}

/// <summary>One registry key to put back, in the short hive form this app uses (<c>HKLM\...</c>, <c>HKCU\...</c>), with its own values.</summary>
public sealed class RestoreKeyDto
{
    public string KeyPath { get; set; } = string.Empty;

    public List<RestoreValueDto> Values { get; set; } = [];
}

/// <summary>
/// The payload of the elevated job <c>cleanup-restore-registry</c>: the NAME of the registry backup and the machine
/// (HKLM) key paths to put back from it. No values, no file and no folder travel with it: the elevated worker reads
/// the values itself from the protected machine copy it finds by that name (<see cref="RegistryMachineBackup"/>).
/// </summary>
public sealed class CleanupRestoreRegistryJob
{
    public string BackupName { get; set; } = string.Empty;

    public List<string> KeyPaths { get; set; } = [];
}

/// <summary>The payload of the elevated job <c>cleanup-restore-drivers</c>: the staging folder's NAME, never a path.</summary>
public sealed class CleanupRestoreDriversJob
{
    public string FolderName { get; set; } = string.Empty;
}

/// <summary>What happened to one key (or one driver package) of a restore job.</summary>
public sealed class RestoreItemResult
{
    /// <summary>"restored", "present" (it exists again, left as it is), "refused" or "failed".</summary>
    public string Outcome { get; set; } = string.Empty;

    /// <summary>The key path, or the package's file name for a driver.</summary>
    public string Subject { get; set; } = string.Empty;

    /// <summary>Why it was refused or failed; null for the other two.</summary>
    public string? Reason { get; set; }
}

/// <summary>One line the restore worker sends back: "log" lines carry <see cref="Text"/>, the "result" line the counts and the per-item list.</summary>
public sealed class CleanupRestoreMessage
{
    public string Type { get; set; } = string.Empty;

    public string? Text { get; set; }

    public int Restored { get; set; }

    public int AlreadyPresent { get; set; }

    public int Refused { get; set; }

    public int Failed { get; set; }

    public List<RestoreItemResult> Items { get; set; } = [];
}

/// <summary>The counts of one finished restore, as the history row reports them.</summary>
public readonly record struct CleanupRestoreOutcome(int Restored, int AlreadyPresent, int Refused, int Failed)
{
    /// <summary>The job could not be run at all (no helper, no answer).</summary>
    public static CleanupRestoreOutcome NotRun => new(0, 0, 0, 0);
}
