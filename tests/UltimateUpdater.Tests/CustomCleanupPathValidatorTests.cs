using System.IO;
using UltimateUpdater.Services.Cleanup.CustomTasks;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

public class CustomCleanupPathValidatorTests
{
    private static readonly FakeProbe Probe = new();

    [Theory]
    [InlineData(@"C:\", "CustomTaskPathBlocked")]
    [InlineData(@"D:\", "CustomTaskPathBlocked")]
    [InlineData(@"C:\Windows", "CustomTaskPathBlocked")]
    [InlineData(@"c:\WINDOWS\system32", "CustomTaskPathBlocked")]
    [InlineData(@"C:\Windows\Temp", "CustomTaskPathBlocked")]
    [InlineData(@"C:\Program Files\App", "CustomTaskPathBlocked")]
    [InlineData(@"C:\PROGRA~1", "CustomTaskPathBlocked")]
    [InlineData(@"C:\ProgramData", "CustomTaskPathBlocked")]
    [InlineData(@"C:\ProgramData\UltimateUpdater\service\users", "CustomTaskPathBlocked")]
    [InlineData(@"C:\ProgramData\Microsoft\Windows Defender", "CustomTaskPathBlocked")]
    [InlineData(@"C:\ProgramData\Package Cache\{00000000}", "CustomTaskPathBlocked")]
    [InlineData(@"C:\ProgramData\regid.1991-06.com.microsoft", "CustomTaskPathBlocked")]
    [InlineData(@"C:\ProgramData\REGID.2010-04.com.vendor\tags", "CustomTaskPathBlocked")]
    [InlineData(@"C:\Users", "CustomTaskPathBlocked")]
    [InlineData(@"C:\Users\Person", "CustomTaskPathBlocked")]
    [InlineData(@"C:\Users\Default\x", "CustomTaskPathBlocked")]
    [InlineData(@"\\server\share\x", "CustomTaskPathNotLocal")]
    [InlineData(@"\\?\C:\x", "CustomTaskPathNotLocal")]
    [InlineData(@"\\.\C:\x", "CustomTaskPathNotLocal")]
    [InlineData(@"\??\C:\x", "CustomTaskPathNotLocal")]
    [InlineData(@"//?/C:/x", "CustomTaskPathNotLocal")]
    [InlineData(@"N:\Archive", "CustomTaskPathNotLocal")]
    [InlineData(@"R:\Archive", "CustomTaskPathNotLocal")]
    [InlineData(null, "CustomTaskPathNotAbsolute")]
    [InlineData(" ", "CustomTaskPathNotAbsolute")]
    [InlineData(@"C:\x\*", "CustomTaskPathNotAbsolute")]
    [InlineData(@"relative\x", "CustomTaskPathNotAbsolute")]
    [InlineData(@"C:\x\..\Windows", "CustomTaskPathNotAbsolute")]
    [InlineData(@"D:\$Recycle.Bin\x", "CustomTaskPathBlocked")]
    [InlineData(@"D:\App", "CustomTaskPathBlocked")]
    [InlineData(@"D:\Profiles", "CustomTaskPathBlocked")]
    [InlineData(@"D:\OwnParent\Own", "CustomTaskPathBlocked")]
    [InlineData(@"D:\OwnParent", "CustomTaskPathBlocked")]
    [InlineData(@"D:\Admin", "CustomTaskPathNeedsAdmin")]
    [InlineData(@"D:\Missing", "CustomTaskPathMissing")]
    [InlineData(@"D:\File", "CustomTaskPathMissing")]
    [InlineData(@"D:\Linked\child", "CustomTaskPathHasLink")]
    public void Unsafe_paths_are_refused(string? path, string reason)
    {
        var result = Check(path);
        Assert.False(result.Allowed);
        Assert.Equal(reason, result.ReasonKey);
        Assert.Null(result.NormalizedPath);
    }

    [Theory]
    [InlineData(@"D:\Archive")]
    [InlineData(@"C:\ProgramData\Tool\Logs")]
    [InlineData(@"C:\Users\Public\Archive")]
    [InlineData(@"C:\Users\Person\AppData\Local\Tool\Logs")]
    [InlineData(@"C:\Users\Person\Downloads\Archive")]
    public void Ordinary_folders_are_allowed(string path) => Assert.True(Check(path).Allowed);

    [Fact]
    public void Filtered_downloads_are_allowed() =>
        Assert.True(CustomCleanupPathValidator.Validate(@"C:\Users\Person\Downloads", CustomPathRole.Source,
            CustomTaskFilterKind.OlderThan, CustomTaskAction.Delete, Probe).Allowed);

    [Theory]
    [InlineData(@"D:\Program Files\App")]
    [InlineData(@"D:\Program Files (x86)")]
    [InlineData(@"E:\WindowsApps")]
    [InlineData(@"D:\WindowsApps\Package")]
    [InlineData(@"D:\WpSystem\S-1-5-21")]
    [InlineData(@"D:\Windows\Temp")]
    [InlineData(@"D:\ProgramData\Tool")]
    [InlineData(@"D:\Users\Someone")]
    [InlineData(@"E:\Store\Apps\Package")]
    public void Elevated_reach_folders_are_refused_on_every_drive(string path)
    {
        var probe = new VolumeProbe(@"E:\Store\Apps");

        var result = CustomCleanupPathValidator.Validate(path, CustomPathRole.Source,
            CustomTaskFilterKind.All, CustomTaskAction.Delete, probe, runElevated: true);

        Assert.Equal("CustomTaskPathBlocked", result.ReasonKey);
    }

    [Fact]
    public void An_unreadable_package_volume_list_adds_nothing()
    {
        Assert.True(CustomCleanupPathValidator.Validate(@"E:\Store\Apps\Package", CustomPathRole.Source,
            CustomTaskFilterKind.All, CustomTaskAction.Delete, new VolumeProbe(null), runElevated: true).Allowed);
    }

    /// <summary>The fake probe plus a fixed answer for the Store package volume roots.</summary>
    private sealed class VolumeProbe(string? volume) : ICustomPathProbe
    {
        private readonly FakeProbe _inner = new();
        public FileAttributes? ReadAttributes(string path) => _inner.ReadAttributes(path);
        public DriveType DriveType(string root) => _inner.DriveType(root);
        public string? LongPath(string path) => _inner.LongPath(path);
        public bool HasLink(string path) => _inner.HasLink(path);
        public bool CanListAndDelete(string path) => _inner.CanListAndDelete(path);
        public bool CanCreateDirectory(string path) => _inner.CanCreateDirectory(path);
        public bool IsOwnPath(string path) => _inner.IsOwnPath(path);
        public string? GetFolder(CustomProtectedFolder folder) => _inner.GetFolder(folder);
        public IReadOnlyList<string>? ReadProfileRoots(string windows) => _inner.ReadProfileRoots(windows);
        public IReadOnlyList<string>? ReadOtherAccountProfileRoots(string windows) => _inner.ReadOtherAccountProfileRoots(windows);
        public IReadOnlyList<string>? ReadPackageVolumeRoots() => volume is null ? null : [volume];
    }

    [Theory]
    [InlineData(@"D:\Archive\Target", @"D:\Archive")]
    [InlineData(@"D:\Archive", @"D:\Archive\Target")]
    [InlineData(@"d:\ARCHIVE\", @"D:\Archive")]
    [InlineData(@"D:\ARCHIV~1\Target", @"D:\Archive")]
    public void Destinations_must_not_overlap_sources(string destination, string source) =>
        Assert.Equal("CustomTaskDestinationInsideSource", Destination(destination, source).ReasonKey);

    [Theory]
    [InlineData(@"D:\Missing\New", null)]
    [InlineData(@"D:\Archive2", null)]
    [InlineData(@"D:\File\New", "CustomTaskPathMissing")]
    [InlineData(@"D:\Admin\New", "CustomTaskPathMissing")]
    [InlineData(@"D:\Dangling\New", "CustomTaskPathHasLink")]
    [InlineData(@"C:\Windows\Temp", "CustomTaskPathBlocked")]
    [InlineData(@"C:\ProgramData\Tool\Logs", "CustomTaskPathBlocked")]
    public void Destination_must_be_a_safe_existing_or_creatable_directory(string path, string? reason)
    {
        var result = Destination(path, @"D:\Archive");
        Assert.Equal(reason, result.ReasonKey);
        Assert.Equal(reason is null, result.Allowed);
    }

    [Fact]
    public void Destination_requires_the_source_path() =>
        Assert.Equal("CustomTaskPathNotAbsolute", Destination(@"D:\Target", null).ReasonKey);

    [Fact]
    public void Destination_expands_an_existing_parent_before_adding_missing_folders()
    {
        var result = Destination(@"D:\ARCHIV~1\Missing\New", @"D:\Source");
        Assert.True(result.Allowed);
        Assert.Equal(@"D:\Archive\Missing\New", result.NormalizedPath);
    }

    [Theory]
    [MemberData(nameof(BlockedRootCases))]
    public void Every_blocked_root_is_refused(string drive, string path, bool includeChildren, bool allDeleteOnly)
    {
        var expected = new CustomBlockedRoot(path, includeChildren, allDeleteOnly);
        // Check the catalogue entry even if a different rule also covers this path.
        Assert.Contains(expected, CustomCleanupPathValidator.BlockedRoots(Probe, drive)!);
        Assert.Equal("CustomTaskPathBlocked", Check(path).ReasonKey);
        if (includeChildren)
            Assert.Equal("CustomTaskPathBlocked", Check(Path.Combine(path, "child")).ReasonKey);
        if (allDeleteOnly)
            Assert.True(CustomCleanupPathValidator.Validate(path, CustomPathRole.Source,
                CustomTaskFilterKind.All, CustomTaskAction.RecycleBin, Probe).Allowed);
    }

    public static IEnumerable<object[]> BlockedRootCases()
    {
        foreach (var drive in new[] { @"C:\", @"D:\" })
        {
            yield return [drive, drive, false, false];
            foreach (var name in new[] { "$Recycle.Bin", "System Volume Information", "Recovery", "Boot", "EFI",
                         "PerfLogs", "$WinREAgent", "Windows.old", "$Windows.~BT", "$Windows.~WS" })
                yield return [drive, Path.Combine(drive, name), true, false];
        }

        foreach (var (path, below) in new (string, bool)[]
        {
            (@"C:\Windows", true), (@"C:\Program Files", true), (@"C:\Program Files (x86)", true),
            (@"C:\NativePrograms", true), (@"C:\SharedPrograms", true), (@"C:\ProgramData", false),
            (@"C:\ProgramData\UltimateUpdater", true), (@"C:\ProgramData\Microsoft", true),
            (@"C:\ProgramData\Package Cache", true), (@"C:\Users", false), (@"C:\Users\Public", false),
            (@"C:\Users\Default", true), (@"C:\Users\Person", false), (@"D:\Profiles\MovedProfile", false),
            (@"C:\Users\Person\AppData", false), (@"C:\Users\Person\AppData\Local", false),
            (@"C:\Users\Person\AppData\Roaming", false), (@"C:\Users\Person\AppData\LocalLow", false),
            (@"D:\RedirectedLocal", false), (@"D:\RedirectedRoaming", false), (@"D:\RedirectedLow", false),
            (@"D:\App", true), (@"D:\AppData", true), (@"D:\AppLocal", true),
            (@"D:\UserQuarantine", true), (@"D:\MachineQuarantine", true)
        })
            yield return [Path.GetPathRoot(path)!, path, below, false];

        foreach (var name in new[] { "Desktop", "Documents", "Pictures", "Music", "Videos", "Downloads", "OneDrive" })
            yield return [@"C:\", Path.Combine(@"C:\Users\Person", name), false, true];
    }

    private static CustomPathVerdict Destination(string path, string? source) =>
        CustomCleanupPathValidator.Validate(path, CustomPathRole.Destination,
            CustomTaskFilterKind.All, CustomTaskAction.Move, Probe, source);

    private static CustomPathVerdict Check(string? path) => CustomCleanupPathValidator.Validate(path,
        CustomPathRole.Source, CustomTaskFilterKind.All, CustomTaskAction.Delete, Probe);

    private static readonly string[] KnownUserFolders =
    [
        @"C:\Users\Person\Documents", @"C:\Users\Person\Pictures", @"C:\Users\Person\Music", @"C:\Users\Person\Videos",
        @"C:\Users\Person\Downloads"
    ];

    [Theory]
    [InlineData(@"C:\")]
    [InlineData(@"C:\Users\Person")]
    [InlineData(@"C:\Users\Person\Documents")]
    [InlineData(@"C:\Users\Person\Downloads")]
    public void A_program_folder_too_broad_to_protect_is_no_blocked_root(string baseDirectory) =>
        Assert.Null(CleanupSafety.InstallFolderToBlock(baseDirectory, KnownUserFolders));

    /// <summary>The folders the program-folder check is fed hold the user's Downloads next to the protected
    /// known folders, so an exe run from Downloads is judged too broad in the real call too.</summary>
    [Fact]
    public void The_folders_judging_the_program_folder_include_the_downloads_folder()
    {
        if (KnownFolderPaths.Downloads() is not { } downloads)
            return; // the shell reports no Downloads folder on this machine

        var folders = CleanupSafety.ResolveBroadFolders();

        Assert.Contains(folders, f => string.Equals(f, Path.TrimEndingDirectorySeparator(downloads), StringComparison.OrdinalIgnoreCase));
        Assert.Null(CleanupSafety.InstallFolderToBlock(downloads, folders));
    }

    [Theory]
    [InlineData(@"D:\Tools\UltimateUpdater")]
    [InlineData(@"C:\Program Files\Ultimate Updater")]
    [InlineData(@"C:\Users\Person\Documents\Portable\UltimateUpdater")]
    public void A_program_folder_of_its_own_stays_a_blocked_root(string baseDirectory) =>
        Assert.Equal(baseDirectory, CleanupSafety.InstallFolderToBlock(baseDirectory, KnownUserFolders));

    /// <summary>The app started from the profile root (a portable copy dropped there, a test rig that pushes the exe
    /// there): the files of the profile must still be offered, while the exe and its data stay protected.</summary>
    [Theory]
    [InlineData(@"C:\Users\Person\Documents\big.iso")]
    [InlineData(@"C:\Users\Person\Documents\Projects\Render\scene.exr")]
    [InlineData(@"C:\Users\Person\Downloads\setup.exe")]
    [InlineData(@"C:\Users\Person\Videos\holiday.mp4")]
    [InlineData(@"C:\LargeStuff\disk.img")]
    public void A_file_of_the_profile_is_offered_while_the_program_runs_from_the_profile_root(string file)
    {
        var verdict = CustomCleanupPathValidator.Validate(Path.GetDirectoryName(file), CustomPathRole.Source,
            CustomTaskFilterKind.LargerThan, CustomTaskAction.Delete, new ProfileRootProbe());

        Assert.True(verdict.Allowed, verdict.ReasonKey);
    }

    [Theory]
    [InlineData(@"C:\Windows\Installer\setup.msi")]
    [InlineData(@"C:\Program Files\App\app.dll")]
    [InlineData(@"C:\Users\Person\data\app.log")]
    [InlineData(@"C:\Users\Person\pagefile.sys")]
    public void System_and_own_places_stay_protected_while_the_program_runs_from_the_profile_root(string file)
    {
        var verdict = CustomCleanupPathValidator.Validate(Path.GetDirectoryName(file), CustomPathRole.Source,
            CustomTaskFilterKind.LargerThan, CustomTaskAction.Delete, new ProfileRootProbe());

        Assert.False(verdict.Allowed);
    }

    private sealed class ProfileRootProbe : FakeProbe
    {
        public override string? GetFolder(CustomProtectedFolder folder) => folder == CustomProtectedFolder.Install
            ? CleanupSafety.InstallFolderToBlock(@"C:\Users\Person", KnownUserFolders)
            : base.GetFolder(folder);

        public override bool IsOwnPath(string path) => path.StartsWith(@"C:\Users\Person\data", StringComparison.OrdinalIgnoreCase);
    }

    internal class FakeProbe : ICustomPathProbe
    {
        public FileAttributes? ReadAttributes(string path) => path switch
        {
            @"D:\File" => FileAttributes.Normal,
            @"D:\Dangling" => FileAttributes.ReparsePoint,
            @"D:\Missing" or @"D:\Missing\New" or @"D:\File\New" or @"D:\Admin\New" or @"D:\Dangling\New"
                or @"D:\ARCHIV~1\Missing" or @"D:\ARCHIV~1\Missing\New" => null,
            _ => FileAttributes.Directory
        };

        public DriveType DriveType(string root) => root switch
        {
            @"N:\" => System.IO.DriveType.Network,
            @"R:\" => System.IO.DriveType.CDRom,
            _ => System.IO.DriveType.Fixed
        };

        public string? LongPath(string path) => path
            .Replace("PROGRA~1", "Program Files", StringComparison.OrdinalIgnoreCase)
            .Replace("ARCHIV~1", "Archive", StringComparison.OrdinalIgnoreCase);

        public bool HasLink(string path) => path.StartsWith(@"D:\Linked", StringComparison.OrdinalIgnoreCase);
        public bool CanListAndDelete(string path) => path != @"D:\Admin";
        public bool CanCreateDirectory(string path) => path != @"D:\Admin";
        public virtual bool IsOwnPath(string path) => path is @"D:\OwnParent" or @"D:\OwnParent\Own";
        public IReadOnlyList<string> ReadProfileRoots(string windows) => [@"D:\Profiles\MovedProfile"];
        public IReadOnlyList<string> ReadOtherAccountProfileRoots(string windows) => [@"C:\Users\Other", @"D:\Profiles\MovedProfile"];

        public virtual string? GetFolder(CustomProtectedFolder folder) => folder switch
        {
            CustomProtectedFolder.Windows => @"C:\Windows",
            CustomProtectedFolder.ProgramFiles => @"C:\Program Files",
            CustomProtectedFolder.ProgramFilesX86 => @"C:\Program Files (x86)",
            CustomProtectedFolder.ProgramW6432 => @"C:\NativePrograms",
            CustomProtectedFolder.CommonProgramFilesX86 => @"C:\SharedPrograms",
            CustomProtectedFolder.ProgramData => @"C:\ProgramData",
            CustomProtectedFolder.UserProfiles => @"C:\Users",
            CustomProtectedFolder.Profile => @"C:\Users\Person",
            CustomProtectedFolder.LocalAppData => @"D:\RedirectedLocal",
            CustomProtectedFolder.RoamingAppData => @"D:\RedirectedRoaming",
            CustomProtectedFolder.LocalAppDataLow => @"D:\RedirectedLow",
            CustomProtectedFolder.Install => @"D:\App",
            CustomProtectedFolder.AppData => @"D:\AppData",
            CustomProtectedFolder.AppLocalData => @"D:\AppLocal",
            CustomProtectedFolder.UserQuarantine => @"D:\UserQuarantine",
            CustomProtectedFolder.MachineQuarantine => @"D:\MachineQuarantine",
            _ => Path.Combine(@"C:\Users\Person", folder.ToString())
        };
    }
}
