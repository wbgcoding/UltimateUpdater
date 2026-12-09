using System.IO;
using Microsoft.Win32;
using UltimateUpdater.Services.Startup;

namespace UltimateUpdater.Services.Elevation;

/// <summary>
/// The real registry, Service Control Manager and Task Scheduler behind <see cref="StartupWorker"/>. It reads and writes
/// the machine hive only; nothing here looks at HKCU or at a path from the caller.
/// </summary>
internal sealed class StartupSystem : IStartupSystem
{
    private const string ServicesKey = @"SYSTEM\CurrentControlSet\Services";

    public IStartupServiceControl Services { get; } = new StartupServiceControl();

    public IStartupTaskControl Tasks { get; } = new StartupTaskControl();

    public bool RunValueExists(string approvalKey, string name)
    {
        var (view, keys) = approvalKey switch
        {
            "Run" => (RegistryView.Registry64, new[] { "Run", "RunOnce" }),
            "Run32" => (RegistryView.Registry32, new[] { "Run" }),
            _ => (RegistryView.Registry64, Array.Empty<string>()),
        };

        using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
        foreach (var key in keys)
        {
            using var run = root.OpenSubKey(StartupAppReader.CurrentVersion + @"\" + key, writable: false);
            if (run?.GetValue(name) is not null)
                return true;
        }

        return false;
    }

    public bool CommonStartupFileExists(string name)
    {
        if (!StartupChanger.IsPlainFileName(name))
            return false;

        var folder = Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup, Environment.SpecialFolderOption.DoNotVerify);
        if (string.IsNullOrEmpty(folder))
            return false;

        var path = Path.Combine(folder, name);
        return File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;
    }

    public int? ServiceType(string name)
    {
        using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = root.OpenSubKey(ServicesKey + @"\" + name, writable: false);
        return key?.GetValue("Type") is int type ? type : null;
    }

    public void WriteApproved(string approvalKey, string name, bool enabled)
    {
        using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = root.CreateSubKey(StartupAppReader.ApprovedRoot + @"\" + approvalKey, writable: true);
        key.SetValue(name, StartupApprovedCodec.Encode(enabled, DateTime.UtcNow), RegistryValueKind.Binary);
    }
}
