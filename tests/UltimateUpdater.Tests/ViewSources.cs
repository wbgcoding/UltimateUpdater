namespace UltimateUpdater.Tests;

/// <summary>
/// The XAML sources of the app's windows for tests that read markup as text. A big window is split into
/// controls or resource dictionaries beside it (Views/Main for MainWindow, Views/Cleanup for CleanupWindow,
/// Views/Settings for SettingsWindow);
/// every window sits in a feature folder below Views, so a window file is looked up by name. A test that asserts something about "the window's markup" must still see all of it,
/// so these helpers read the window file together with its split parts, and report a part under the name
/// of the window it was split from.
/// </summary>
internal static class ViewSources
{
    private static readonly Dictionary<string, string> WindowOfPartFolder = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Main"] = "MainWindow.xaml",
        ["Cleanup"] = "CleanupWindow.xaml",
        ["Settings"] = "SettingsWindow.xaml",
    };

    /// <summary>Every .xaml under <paramref name="viewsDirectory"/>; a split part carries its window's file name.</summary>
    public static IEnumerable<(string Name, string Path)> AllXaml(string viewsDirectory)
    {
        foreach (var file in Directory.EnumerateFiles(viewsDirectory, "*.xaml", SearchOption.AllDirectories))
        {
            var folder = System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(file)!);
            var name = WindowOfPartFolder.TryGetValue(folder, out var window)
                       && !System.IO.Path.GetFileName(file).EndsWith("Window.xaml", StringComparison.OrdinalIgnoreCase)
                ? window
                : System.IO.Path.GetFileName(file);
            yield return (name, file);
        }
    }

    /// <summary>The path of the XAML file named <paramref name="xamlFile"/> anywhere below <paramref name="viewsDirectory"/>.</summary>
    public static string Find(string viewsDirectory, string xamlFile)
    {
        var matches = Directory.EnumerateFiles(viewsDirectory, xamlFile, SearchOption.AllDirectories).ToList();
        return matches.Count == 1
            ? matches[0]
            : throw new FileNotFoundException($"Expected exactly one {xamlFile} below {viewsDirectory}, found {matches.Count}.");
    }

    /// <summary>The window's own file followed by its split parts, one path each.</summary>
    public static IEnumerable<string> WindowFiles(string viewsDirectory, string windowFile)
    {
        var own = Find(viewsDirectory, windowFile);
        yield return own;
        foreach (var (name, path) in AllXaml(viewsDirectory))
        {
            if (string.Equals(name, windowFile, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(System.IO.Path.GetFullPath(path), System.IO.Path.GetFullPath(own), StringComparison.OrdinalIgnoreCase))
            {
                yield return path;
            }
        }
    }

    /// <summary>The window's markup as one text: its own file plus every split part.</summary>
    public static string ReadWindow(string viewsDirectory, string windowFile) =>
        string.Join(Environment.NewLine, WindowFiles(viewsDirectory, windowFile).Select(File.ReadAllText));

    /// <summary>The stems of every part of the cleanup window's templates (the entry dictionary and the files merged into it).</summary>
    public static readonly string[] CleanupTemplateStems = ["CleanupTemplates", "CleanupStyles", "CleanupCandidateTemplates"];

    /// <summary>The Views directory of the source tree, found from the test output path.</summary>
    public static string FindViewsDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = System.IO.Path.Combine(directory.FullName, "src", "UltimateUpdater", "Views");
            if (Directory.Exists(candidate))
                return candidate;
            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate the Views directory from the test output path.");
    }

    /// <summary>Every file of one control below <paramref name="viewsDirectory"/>: <c>&lt;stem&gt;.xaml</c> and its split parts <c>&lt;stem&gt;.*.xaml</c>.</summary>
    public static IEnumerable<string> ControlFiles(string viewsDirectory, string stem) =>
        Directory.EnumerateFiles(viewsDirectory, "*.xaml", SearchOption.AllDirectories)
            .Where(file =>
            {
                var name = System.IO.Path.GetFileName(file);
                return name.Equals(stem + ".xaml", StringComparison.OrdinalIgnoreCase)
                       || (name.StartsWith(stem + ".", StringComparison.OrdinalIgnoreCase)
                           && name.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase));
            })
            .OrderBy(file => file, StringComparer.OrdinalIgnoreCase);

    /// <summary>All elements of every file of one control, see <see cref="ControlFiles"/>.</summary>
    public static IEnumerable<System.Xml.Linq.XElement> ControlElements(string viewsDirectory, string stem) =>
        ControlFiles(viewsDirectory, stem).SelectMany(file => System.Xml.Linq.XDocument.Load(file).Descendants());

    /// <summary>All elements of every file of several controls, for example <see cref="CleanupTemplateStems"/>.</summary>
    public static IEnumerable<System.Xml.Linq.XElement> ControlElements(string viewsDirectory, IEnumerable<string> stems) =>
        stems.SelectMany(stem => ControlElements(viewsDirectory, stem));
}
