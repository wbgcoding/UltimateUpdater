using System.IO;
using System.Runtime.InteropServices;

namespace UltimateUpdater.Services.Cleanup;

/// <summary>Folders that <see cref="Environment.SpecialFolder"/> has no entry for, asked of the shell by id.</summary>
internal static class KnownFolderPaths
{
    private static readonly Guid LocalAppDataLowId = new("A520A1A4-1780-4FF6-BD18-167343C5AF16");
    private static readonly Guid DownloadsId = new("374DE290-123F-4565-9164-39C4925E467B");

    /// <summary>
    /// The signed-in user's <c>AppData\LocalLow</c>, or null when the shell cannot say. Never derived from the
    /// Local folder by string surgery: a redirected profile keeps the two apart.
    /// </summary>
    internal static string? LocalAppDataLow() => Resolve(LocalAppDataLowId);

    /// <summary>The signed-in user's Downloads folder, or null when the shell cannot say.</summary>
    internal static string? Downloads() => Resolve(DownloadsId);

    /// <summary>The all-users startup folder (<c>FOLDERID_CommonStartup</c>), or null when the shell cannot say.</summary>
    internal static string? CommonStartup() => Resolve(new("82A5EA35-D9CD-47C5-9629-E15D2F714E6E"));

    internal static string? Windows() => Resolve(new("F38BF404-1D43-42F2-9305-67DE0B28FC23"));
    internal static string? ProgramFiles() => Resolve(new("905E63B6-C1BF-494E-B29C-65B732D3D21A"));
    internal static string? ProgramFilesX86() => Resolve(new("7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E"));
    internal static string? ProgramData() => Resolve(new("62AB5D82-FDC1-4DC3-A9DD-070D1D495D97"));
    internal static string? Desktop() => Resolve(new("B4BFCC3A-DB2C-424C-B029-7FE99A87C641"));
    internal static string? Documents() => Resolve(new("FDD39AD0-238F-46AF-ADB4-6C85480369C7"));
    internal static string? Pictures() => Resolve(new("33E28130-4E1E-4676-835A-98395C3BC3BB"));
    internal static string? Music() => Resolve(new("4BD8D571-6D19-48D3-BE97-422220080E43"));
    internal static string? Videos() => Resolve(new("18989B1D-99B5-455B-841C-AB7C74E4DDFC"));
    internal static string? Profile() => Resolve(new("5E6C858F-0E22-4760-9AFE-EA3317B67173"));
    internal static string? UserProfiles() => Resolve(new("0762D272-C50A-4BB0-A382-697DCD729B80"));
    internal static string? OneDrive() => Resolve(new("A52BBA46-E9E1-435F-B3D9-28DAA648C0F6"));

    private static string? Resolve(Guid id)
    {
        var result = SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out var pointer);
        try
        {
            if (result != 0 || pointer == IntPtr.Zero)
                return null;

            var path = Marshal.PtrToStringUni(pointer);
            return string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ? null : path;
        }
        finally
        {
            if (pointer != IntPtr.Zero)
                Marshal.FreeCoTaskMem(pointer);
        }
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(
        ref Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr ppszPath);
}
