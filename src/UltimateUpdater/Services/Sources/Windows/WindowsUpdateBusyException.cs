namespace UltimateUpdater.Services.Sources.Windows;

/// <summary>
/// The Windows Update search did not answer within its limit. The call itself cannot be interrupted, and in
/// practice it hangs while Windows is servicing (DISM, a cumulative update, a pending restart): the scan
/// says so plainly instead of waiting for a search that may not return for hours.
/// </summary>
public sealed class WindowsUpdateBusyException(TimeSpan waited)
    : Exception($"Windows Update did not answer within {waited.TotalMinutes:0} minutes.")
{
    public TimeSpan Waited { get; } = waited;
}
