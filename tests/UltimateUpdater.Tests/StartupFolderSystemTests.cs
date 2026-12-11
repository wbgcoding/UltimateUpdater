using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using UltimateUpdater.Services.Elevation;
using UltimateUpdater.Services.Startup;

namespace UltimateUpdater.Tests;

/// <summary>
/// The real file checks of the common startup folder helper, run on a temporary folder in its place.
/// </summary>
[Trait("Layer", "Integration")]
public sealed class StartupFolderSystemTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("wu-startup-system-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private StartupFolderSystem Sut() => new(new LoggingService(), _folder);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetShortPathNameW(string longPath, StringBuilder shortPath, uint length);

    [Fact]
    public void A_file_is_found_by_its_exact_listed_name_in_any_letter_case()
    {
        File.WriteAllText(Path.Combine(_folder, "Chat Client.lnk"), "x");

        Assert.NotNull(Sut().ResolveFile("Chat Client.lnk"));
        Assert.NotNull(Sut().ResolveFile("chat client.LNK"));
    }

    [Fact]
    public void A_missing_file_and_a_name_with_a_folder_part_are_not_found()
    {
        File.WriteAllText(Path.Combine(_folder, "Chat Client.lnk"), "x");

        Assert.Null(Sut().ResolveFile("Other.lnk"));
        Assert.Null(Sut().ResolveFile(@"sub\Chat Client.lnk"));
        Assert.Null(Sut().ResolveFile(@"..\Chat Client.lnk"));
    }

    [Fact]
    public void A_short_8_3_alias_of_a_file_is_not_taken_for_its_name()
    {
        var path = Path.Combine(_folder, "Chat Client Long Name.lnk");
        File.WriteAllText(path, "x");
        var buffer = new StringBuilder(260);
        if (GetShortPathNameW(path, buffer, 260) == 0)
            return;

        var alias = Path.GetFileName(buffer.ToString());
        if (string.Equals(alias, Path.GetFileName(path), StringComparison.OrdinalIgnoreCase))
            return; // this volume makes no short names

        Assert.Null(Sut().ResolveFile(alias));
        Assert.NotNull(Sut().ResolveFile("Chat Client Long Name.lnk"));
    }

    [Theory]
    [InlineData("--min", true)]
    [InlineData("/min", true)]
    [InlineData("", true)]
    [InlineData(null, true)]
    [InlineData(@"--config C:\evil\a.ini", false)]
    [InlineData(@"--config=C:\evil\a.ini", false)]
    [InlineData(@"--config ""C:\evil\a.ini""", false)]
    [InlineData("--config=C:/evil/a.ini", false)]
    [InlineData(@"\\server\share\a.ini", false)]
    [InlineData("--url=https://example.org/a", false)]
    [InlineData(@"--p=%TEMP%\a", false)]
    [InlineData(@"..\a.ini", false)]
    [InlineData(@"--a=1&C:\evil\a.ini", false)]
    [InlineData(@"--a=1;C:\evil\a.ini", false)]
    public void Arguments_may_name_a_place_only_when_it_is_a_trusted_file(string? arguments, bool allowed)
    {
        Assert.Equal(allowed, StartupFolderRules.ArgumentsReferenceOnlyTrustedPaths(arguments, _ => false));
    }

    [Theory]
    [InlineData(@"--config C:\ok\a.ini")]
    [InlineData(@"--config=C:\ok\a.ini")]
    [InlineData(@"--config ""C:\ok\a.ini""")]
    public void A_path_in_the_arguments_passes_when_the_check_trusts_it(string arguments)
    {
        Assert.True(StartupFolderRules.ArgumentsReferenceOnlyTrustedPaths(arguments, p => p == @"C:\ok\a.ini"));
    }

    [Theory]
    [InlineData(@"C:\Program Files\Chat\chat.exe", @"C:\Program Files\Chat\chat.exe", true)]
    [InlineData(@"C:\Program Files\Chat\CHAT.EXE", @"C:\Program Files\Chat\chat.exe", true)]
    [InlineData(@"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe", @"C:\Windows\System32\WindowsPowerShell\v1.0\POWERS~1.EXE", false)]
    [InlineData(@"C:\Windows\System32\cmd.exe", @"C:\Windows\System32\cmd.exe", false)]
    [InlineData(@"C:\Program Files\Git\usr\bin\sh.exe", @"C:\Program Files\Git\usr\bin\sh.exe", false)]
    [InlineData(@"C:\Program Files\Chat\other.exe", @"C:\Program Files\Chat\chat.exe", false)]
    public void The_final_name_of_the_pinned_target_must_be_the_spelled_one_and_not_a_generic_host(
        string finalPath, string target, bool accepted)
    {
        Assert.Equal(accepted, StartupFolderSystem.IsFinalNameAcceptable(finalPath, target));
    }
}
