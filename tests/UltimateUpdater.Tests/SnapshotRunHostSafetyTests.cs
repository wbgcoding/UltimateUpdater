using System.Text.RegularExpressions;

namespace UltimateUpdater.Tests;

/// <summary>
/// build.bat renders the window snapshots in the background on the machine it runs on, and a test that
/// shows a real window there flashes it on the screen and steals the focus. Such a test carries
/// [Trait("Display", "Shown")], and the snapshot runner leaves that trait out; it runs on the VM only.
/// </summary>
public partial class SnapshotRunHostSafetyTests
{
    private static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "UltimateUpdater.slnx")))
            directory = directory.Parent;

        Assert.True(directory is not null, "the repository root is not above the test binaries any more");
        return directory!.FullName;
    }

    [GeneratedRegex(@"^ {4}(public|private|internal|protected)\b[^=;]*\(")]
    private static partial Regex MethodDeclaration();

    /// <summary>The test classes the snapshot runner takes: the layout renders and the two style checks.</summary>
    private static IEnumerable<string> SnapshotSources(string root)
    {
        var tests = Path.Combine(root, "tests", "UltimateUpdater.Tests");
        return Directory.EnumerateFiles(tests, "WindowLayoutTests*.cs")
            .Concat([Path.Combine(tests, "LiveButtonContrastTests.cs"), Path.Combine(tests, "PressedPixelTests.cs")]);
    }

    [Fact]
    public void A_snapshot_test_that_shows_a_real_window_is_marked_for_the_vm_only()
    {
        var unmarked = new List<string>();
        foreach (var file in SnapshotSources(RepoRoot()))
        {
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                if (!Regex.IsMatch(lines[i], @"^\s*[A-Za-z_.]+\.Show\(\);"))
                    continue;

                var declaration = i;
                while (declaration >= 0 && !MethodDeclaration().IsMatch(lines[declaration]))
                    declaration--;

                var marked = false;
                for (var a = declaration - 1; a >= 0 && lines[a].TrimStart().StartsWith('['); a--)
                    marked |= lines[a].Replace(" ", "").Contains("Trait(\"Display\",\"Shown\")");

                if (!marked)
                    unmarked.Add($"{Path.GetFileName(file)}:{i + 1}");
            }
        }

        Assert.True(unmarked.Count == 0,
            "These tests show a real window but lack [Trait(\"Display\", \"Shown\")]: " + string.Join(", ", unmarked));
    }

    private static bool HasShownTrait(string[] lines, int declaration)
    {
        for (var a = declaration - 1; a >= 0 && lines[a].TrimStart().StartsWith('['); a--)
            if (lines[a].Replace(" ", "").Contains("Trait(\"Display\",\"Shown\")"))
                return true;
        return false;
    }

    /// <summary>
    /// The gate in build.bat runs on the host too. Any other test class that calls Show() on a window needs
    /// the trait on the test method or on its class, or the window flashes on the screen during a build.
    /// The harness placeholder window is shown off-screen, without activation, and hidden at once.
    /// </summary>
    [Fact]
    public void Any_test_that_shows_a_real_window_is_marked_for_the_vm_only()
    {
        var tests = Path.Combine(RepoRoot(), "tests", "UltimateUpdater.Tests");
        var snapshots = SnapshotSources(RepoRoot()).Select(Path.GetFileName).ToHashSet();
        var unmarked = new List<string>();
        foreach (var file in Directory.EnumerateFiles(tests, "*.cs", SearchOption.AllDirectories))
        {
            var name = Path.GetFileName(file);
            if (snapshots.Contains(name) || name is "WpfHarness.cs" or "SnapshotRunHostSafetyTests.cs"
                || file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)
                || file.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar))
                continue;

            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                if (!Regex.IsMatch(lines[i], @"^\s*[A-Za-z_.]+\.Show\(\);"))
                    continue;

                var method = i;
                while (method >= 0 && !MethodDeclaration().IsMatch(lines[method]))
                    method--;
                var type = i;
                while (type >= 0 && !Regex.IsMatch(lines[type], @"^(public|internal)\b.*\b(class|record)\b"))
                    type--;

                if (!HasShownTrait(lines, method) && !HasShownTrait(lines, type))
                    unmarked.Add($"{name}:{i + 1}");
            }
        }

        Assert.True(unmarked.Count == 0,
            "These tests show a real window but lack [Trait(\"Display\", \"Shown\")] on the test or its class: "
            + string.Join(", ", unmarked));
    }

    [Fact]
    public void The_build_gate_leaves_out_tests_that_show_a_real_window()
    {
        var script = File.ReadAllText(Path.Combine(RepoRoot(), "build.bat"));
        var filterRun = script.Split('\n').Single(l => l.TrimStart().StartsWith("dotnet test", StringComparison.Ordinal));

        Assert.Contains("Display!=Shown", filterRun);
    }

    [Fact]
    public void The_snapshot_runner_leaves_out_tests_that_show_a_real_window()
    {
        var script = File.ReadAllText(Path.Combine(RepoRoot(), "tools", "run-snapshots.cmd"));
        var filterRun = script.Split('\n').Single(l => l.TrimStart().StartsWith("dotnet test", StringComparison.Ordinal));

        Assert.Contains("Display!=Shown", filterRun);
    }
}
