using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Sources;

namespace UltimateUpdater;

// Hardware tuning: the parallelism defaults derived from this machine's cores and memory.
public partial class App : Application
{
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPhysicallyInstalledSystemMemory(out ulong totalMemoryInKilobytes);

    /// <summary>
    /// Picks starting values for both parallelism sliders from this machine's hardware. Only called while
    /// <see cref="Models.Settings.AppSettings.ParallelismChosenByUser"/> is false. A failed RAM read counts as
    /// 0 bytes, which <see cref="ParallelismAutoTune"/> treats as a low-memory machine (the safe direction).
    /// </summary>
    private static void TuneParallelismForThisMachine(SettingsService settings, LoggingService logging)
    {
        var cores = Environment.ProcessorCount;

        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        var visibleRamBytes = GlobalMemoryStatusEx(ref status) ? (long)status.TotalPhys : 0L;
        var totalRamBytes = ParallelismAutoTune.RamForTuning(
            GetPhysicallyInstalledSystemMemory(out var installedKilobytes) ? (long)installedKilobytes : 0L,
            visibleRamBytes);

        var hasBattery = System.Windows.Forms.SystemInformation.PowerStatus.BatteryChargeStatus
            != System.Windows.Forms.BatteryChargeStatus.NoSystemBattery;

        var result = ParallelismAutoTune.Compute(cores, totalRamBytes, hasBattery);
        settings.Current.Scan.MaxParallelSources = result.MaxParallelSources;
        settings.Current.Install.MaxParallelInstalls = result.MaxParallelInstalls;

        // Deferred, not the blocking Save(): this runs on every start before the user has touched either
        // slider, and the values are already live in settings.Current for this run either way.
        settings.SaveDeferred();

        logging.Event(
            ActivityLog.App,
            $"parallelism auto-tune: {cores} cores, {ByteSize.FormatInvariant(totalRamBytes)} RAM, "
            + $"battery {hasBattery} -> {result.MaxParallelSources} sources / {result.MaxParallelInstalls} installs");
    }
}
