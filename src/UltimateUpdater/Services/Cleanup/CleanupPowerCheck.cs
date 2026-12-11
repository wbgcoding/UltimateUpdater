using System.Windows.Forms;

namespace UltimateUpdater.Services.Cleanup;

/// <summary>
/// Is the PC running on its battery alone, and which cleanup steps are long enough for that to matter? Only a
/// machine that really has a battery and no mains cable counts: a desktop, a laptop on its charger and an unknown
/// reading all answer "no", never a guess.
/// </summary>
public static class CleanupPowerCheck
{
    /// <summary>Test seam: replaces the real power reading. Null reads the system.</summary>
    internal static Func<bool>? Override { get; set; }

    /// <summary>True when a battery is present AND the mains cable is unplugged.</summary>
    public static bool IsOnBatteryOnly()
    {
        if (Override is { } fixedAnswer)
            return fixedAnswer();

        try
        {
            var status = SystemInformation.PowerStatus;
            return IsBatteryOnly(status.BatteryChargeStatus, status.PowerLineStatus);
        }
        catch (Exception)
        {
            // An unreadable power state is "not on battery": the hint must never appear on a guess.
            return false;
        }
    }

    /// <summary>The same decision from the three raw readings, so the rule is testable without a battery.</summary>
    internal static bool IsBatteryOnly(BatteryChargeStatus charge, PowerLineStatus line) =>
        charge != BatteryChargeStatus.NoSystemBattery
        && charge != BatteryChargeStatus.Unknown
        && line == PowerLineStatus.Offline;

    /// <summary>Steps that can run for many minutes: system repair, a rotational-disk optimisation, the old Windows folder.</summary>
    public static bool IsLongStep(CleanupTarget target) =>
        target.Kind == CleanupKind.SystemRepair
        || (target.Kind == CleanupKind.Defragmentation && target.MediaType == DriveMediaType.Hdd)
        || target.Id == "windows-old";
}
