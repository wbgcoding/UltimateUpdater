using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using UltimateUpdater.Services.App;
using UltimateUpdater.Services.Uninstall;

namespace UltimateUpdater.Services.Cleanup.CustomTasks;

internal interface ICustomPathProbe
{
    FileAttributes? ReadAttributes(string path);
    DriveType DriveType(string root);
    string? LongPath(string path);
    bool HasLink(string path);
    bool CanListAndDelete(string path);
    bool CanCreateDirectory(string path);
    bool IsOwnPath(string path);
    string? GetFolder(CustomProtectedFolder folder);
    IReadOnlyList<string>? ReadProfileRoots(string windows);

    /// <summary>The profile folders of every account but the one asking, or null when they cannot be read.</summary>
    IReadOnlyList<string>? ReadOtherAccountProfileRoots(string windows);

    /// <summary>The app's own data folders (default, portable, moved), all blocked as paths to clean.</summary>
    IReadOnlyList<string> GetOwnDataRoots() =>
        new[] { GetFolder(CustomProtectedFolder.AppData), GetFolder(CustomProtectedFolder.AppLocalData) }
            .Where(path => !string.IsNullOrWhiteSpace(path)).Select(path => path!).ToList();

    /// <summary>The Store package volume roots (each volume's package folder), or null when they cannot be read.</summary>
    IReadOnlyList<string>? ReadPackageVolumeRoots() => null;
}

internal enum CustomProtectedFolder
{
    Windows, ProgramFiles, ProgramFilesX86, ProgramW6432, CommonProgramFilesX86, ProgramData,
    UserProfiles, Profile, LocalAppData, RoamingAppData, LocalAppDataLow,
    Desktop, Documents, Pictures, Music, Videos, Downloads, OneDrive,
    Install, AppData, AppLocalData, UserQuarantine, MachineQuarantine
}

internal sealed class CustomPathProbe : ICustomPathProbe
{
    private readonly bool _workerMode;
    private readonly (string Roaming, string Local, string Base)? _workerRoots;

    public CustomPathProbe() : this(Elevation.ElevationService.IsElevatedWorkerProcess)
    {
    }

    /// <summary>In worker mode the own data folders never go through <c>AppPaths</c> (see <see cref="CustomOwnDataRoots"/>).</summary>
    internal CustomPathProbe(bool workerMode) => _workerMode = workerMode;

    internal CustomPathProbe(bool workerMode, string roaming, string local, string baseDirectory)
        : this(workerMode) => _workerRoots = (roaming, local, baseDirectory);

    private const uint ListDirectory = 0x00000001;
    private const uint AddSubdirectory = 0x00000004;
    private const uint DeleteChild = 0x00000040;
    private const uint ShareAll = 7;
    private const uint OpenExisting = 3;
    private const uint OpenDirectoryWithoutFollowingLink = 0x02200000;

    public FileAttributes? ReadAttributes(string path)
    {
        try { return File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    public DriveType DriveType(string root) => new DriveInfo(root).DriveType;
    public string? LongPath(string path) => CleanupSafety.LongPathOf(path);
    public bool HasLink(string path)
    {
        if (!CleanupSafety.IsLocalPathWithoutLinks(path))
            return true;

        try
        {
            for (string? current = path; current is not null; current = Path.GetDirectoryName(current))
                if (ReadAttributes(current) is not { } attributes || (attributes & FileAttributes.ReparsePoint) != 0)
                    return true;
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    public bool IsOwnPath(string path) => CleanupSafety.IsOwnPath(path) || CleanupSafety.ContainsOwnPath(path);

    public bool CanListAndDelete(string path)
    {
        using var handle = CreateFileW(path, ListDirectory | DeleteChild, ShareAll, IntPtr.Zero,
            OpenExisting, OpenDirectoryWithoutFollowingLink, IntPtr.Zero);
        return !handle.IsInvalid;
    }

    public bool CanCreateDirectory(string path)
    {
        using var handle = CreateFileW(path, AddSubdirectory, ShareAll, IntPtr.Zero,
            OpenExisting, OpenDirectoryWithoutFollowingLink, IntPtr.Zero);
        return !handle.IsInvalid;
    }

    public string? GetFolder(CustomProtectedFolder folder) => folder switch
    {
        CustomProtectedFolder.Windows => KnownFolderPaths.Windows(),
        CustomProtectedFolder.ProgramFiles => KnownFolderPaths.ProgramFiles(),
        CustomProtectedFolder.ProgramFilesX86 => KnownFolderPaths.ProgramFilesX86(),
        CustomProtectedFolder.ProgramW6432 => Environment.GetEnvironmentVariable("ProgramW6432"),
        CustomProtectedFolder.CommonProgramFilesX86 => Environment.GetEnvironmentVariable("CommonProgramFiles(x86)"),
        CustomProtectedFolder.ProgramData => KnownFolderPaths.ProgramData(),
        CustomProtectedFolder.UserProfiles => KnownFolderPaths.UserProfiles(),
        CustomProtectedFolder.Profile => KnownFolderPaths.Profile(),
        CustomProtectedFolder.LocalAppData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        CustomProtectedFolder.RoamingAppData => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        CustomProtectedFolder.LocalAppDataLow => KnownFolderPaths.LocalAppDataLow(),
        CustomProtectedFolder.Desktop => KnownFolderPaths.Desktop(),
        CustomProtectedFolder.Documents => KnownFolderPaths.Documents(),
        CustomProtectedFolder.Pictures => KnownFolderPaths.Pictures(),
        CustomProtectedFolder.Music => KnownFolderPaths.Music(),
        CustomProtectedFolder.Videos => KnownFolderPaths.Videos(),
        CustomProtectedFolder.Downloads => KnownFolderPaths.Downloads(),
        CustomProtectedFolder.OneDrive => KnownFolderPaths.OneDrive(),
        CustomProtectedFolder.Install => CleanupSafety.InstallFolderToBlock(),
        CustomProtectedFolder.AppData => _workerMode
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "UltimateUpdater")
            : AppPaths.DataDirectory,
        CustomProtectedFolder.AppLocalData => _workerMode
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UltimateUpdater")
            : AppPaths.LocalDirectory,
        CustomProtectedFolder.UserQuarantine => QuarantineStore.UserRoot(),
        CustomProtectedFolder.MachineQuarantine => QuarantineStore.MachineRoot(),
        _ => throw new ArgumentOutOfRangeException(nameof(folder))
    };

    public IReadOnlyList<string> GetOwnDataRoots()
    {
        if (!_workerMode)
            return new[] { AppPaths.DataDirectory, AppPaths.LocalDirectory };

        if (_workerRoots is { } roots)
            return CustomOwnDataRoots.Read(roots.Roaming, roots.Local, roots.Base);

        return CustomOwnDataRoots.Read(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            AppContext.BaseDirectory);
    }

    public IReadOnlyList<string>? ReadPackageVolumeRoots()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Appx\PackageVolumes");
            if (key is null)
                return null;

            var roots = new List<string>();
            foreach (var name in key.GetSubKeyNames())
            {
                using var volume = key.OpenSubKey(name);
                if (volume?.GetValue("SISPath") is string path && Path.IsPathFullyQualified(path))
                    roots.Add(path);
            }
            return roots;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    public IReadOnlyList<string>? ReadProfileRoots(string windows) => ReadProfiles(windows, skipSid: null);

    public IReadOnlyList<string>? ReadOtherAccountProfileRoots(string windows)
    {
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        return identity.User?.Value is { } own ? ReadProfiles(windows, own) : null;
    }

    private static IReadOnlyList<string>? ReadProfiles(string windows, string? skipSid)
    {
        var systemDrive = Path.GetPathRoot(windows)?.TrimEnd('\\');
        using var list = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList");
        if (list is null || string.IsNullOrEmpty(systemDrive))
            return null;

        var roots = new List<string>();
        foreach (var name in list.GetSubKeyNames())
        {
            using var key = list.OpenSubKey(name);
            if (key is null)
                return null;
            if (skipSid is not null && string.Equals(name, skipSid, StringComparison.OrdinalIgnoreCase))
                continue;
            if (key.GetValue("ProfileImagePath", null, RegistryValueOptions.DoNotExpandEnvironmentNames)
                is not string value || string.IsNullOrWhiteSpace(value))
                continue;

            var path = value.Replace("%SystemDrive%", systemDrive, StringComparison.OrdinalIgnoreCase)
                .Replace("%SystemRoot%", windows, StringComparison.OrdinalIgnoreCase);
            if (!Path.IsPathFullyQualified(path))
                return null;
            roots.Add(path);
        }
        return roots;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security,
        uint disposition, uint flags, IntPtr template);
}
