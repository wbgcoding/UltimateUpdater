using UltimateUpdater.Services.Cleanup.CustomTasks;

namespace UltimateUpdater.Tests;

/// <summary>Every folder is a plain local fixed folder: the store's own safety rules are not what these tests look at.</summary>
internal sealed class AnyFolderPathProbe : ICustomPathProbe
{
    public FileAttributes? ReadAttributes(string path) => FileAttributes.Directory;
    public DriveType DriveType(string root) => System.IO.DriveType.Fixed;
    public string? LongPath(string path) => path;
    public bool HasLink(string path) => false;
    public bool CanListAndDelete(string path) => true;
    public bool CanCreateDirectory(string path) => true;
    public bool IsOwnPath(string path) => false;
    public IReadOnlyList<string> ReadProfileRoots(string windows) => [];
    public IReadOnlyList<string> ReadOtherAccountProfileRoots(string windows) => [];

    public string? GetFolder(CustomProtectedFolder folder) => folder switch
    {
        CustomProtectedFolder.Windows => @"C:\Windows",
        CustomProtectedFolder.ProgramFiles => @"C:\Program Files",
        CustomProtectedFolder.ProgramData => @"C:\ProgramData",
        CustomProtectedFolder.UserProfiles => @"C:\Users",
        CustomProtectedFolder.Profile => @"C:\Users\someone",
        _ => null,
    };
}
