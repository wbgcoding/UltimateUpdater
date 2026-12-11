using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

public class CleanupDriveSpaceTests
{
    private static CleanupTarget Target(CleanupKind kind, IReadOnlyList<string>? directories = null,
        IReadOnlyList<string>? files = null, string? drive = null) =>
        new("t", "x", "y", kind, DefaultEnabled: false, CleanupRiskLevel.Safe, "x")
        {
            Directories = directories ?? [],
            Files = files ?? [],
            DriveLetter = drive,
        };

    private static string System => CleanupDriveSpace.Normalize(CleanupDriveSpace.SystemRoot())!;

    [Fact]
    public void Affected_drives_include_recycle_bin_and_defrag_drives()
    {
        var roots = CleanupDriveSpace.AffectedRoots(
            [
                Target(CleanupKind.Defragmentation, drive: "e:"),
                Target(CleanupKind.RecycleBin),
                Target(CleanupKind.Directories, directories: [@"F:\cache\a", @"F:\cache\b"], files: [@"G:\x.dmp"]),
            ],
            recycleBinRoots: [@"D:\", @"E:\"],
            isLocalFixed: _ => true);

        Assert.Equal([System, @"E:\", @"D:\", @"F:\", @"G:\"], roots);
    }

    [Fact]
    public void The_system_drive_comes_first_and_only_once()
    {
        var roots = CleanupDriveSpace.AffectedRoots(
            [Target(CleanupKind.Directories, directories: [System + @"Windows\Temp"])], isLocalFixed: _ => true);

        Assert.Equal([System], roots);
    }

    [Fact]
    public void Drives_that_are_not_local_fixed_and_paths_without_a_letter_are_left_out()
    {
        var roots = CleanupDriveSpace.AffectedRoots(
            [
                Target(CleanupKind.Directories, directories: [@"\\server\share\cache", @"X:\net", @"relative\path"]),
                Target(CleanupKind.Defragmentation, drive: "H:"),
            ],
            isLocalFixed: root => root == @"H:\");

        Assert.Equal([System, @"H:\"], roots);
    }

    [Fact]
    public void FreeBytes_of_a_root_that_does_not_exist_is_null()
    {
        Assert.Null(CleanupDriveSpace.FreeBytes(@"\\no-such-server-wu\share"));
    }
}
