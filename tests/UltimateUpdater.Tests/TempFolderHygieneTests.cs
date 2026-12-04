using System.Diagnostics;
using System.Text.RegularExpressions;

namespace UltimateUpdater.Tests;

/// <summary>
/// The restart dialog tests need a settings folder each. They once made it straight in the user's temp
/// folder and left hundreds of wu-reboot-* folders behind. The folder now lives inside the suite's
/// throwaway data folder, which is deleted when the test process exits.
/// </summary>
public partial class TempFolderHygieneTests
{
    [GeneratedRegex("\"wu-reboot-[a-z-]*\"")]
    private static partial Regex ScratchPrefix();

    [Fact]
    public void Restart_dialog_tests_make_their_folders_through_the_throwaway_data_folder()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "UltimateUpdater.slnx")))
            directory = directory.Parent;
        Assert.True(directory is not null, "the repository root is not above the test binaries any more");

        var source = File.ReadAllText(Path.Combine(directory!.FullName, "tests", "UltimateUpdater.Tests", "RebootDialogTests.cs"));
        var prefixes = ScratchPrefix().Matches(source);

        Assert.NotEmpty(prefixes);
        foreach (Match prefix in prefixes)
        {
            var line = source[source.LastIndexOf('\n', prefix.Index)..source.IndexOf('\n', prefix.Index)];
            Assert.Contains("ScratchFolder(", line);
            Assert.DoesNotContain("GetTempPath", line);
        }
    }

    [Fact]
    public void This_test_run_has_left_no_wu_reboot_folder_in_the_temp_folder()
    {
        var started = Process.GetCurrentProcess().StartTime.ToUniversalTime();

        var created = Directory.EnumerateDirectories(Path.GetTempPath(), "wu-reboot-*")
            .Where(folder => Directory.GetCreationTimeUtc(folder) >= started)
            .ToList();

        Assert.True(created.Count == 0, "folders left in the temp folder by this run: " + string.Join(", ", created));
    }
}
