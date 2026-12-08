using System.IO;

namespace UltimateUpdater.Services.Sources.Shared;

/// <summary>
/// The command line an install runs, written the way a person would type it, for the row's hover text.
/// Display only: nothing parses it back and nothing runs it.
/// </summary>
internal static class InstallCommandText
{
    /// <summary>"npm install -g eslint": the tool's name without folder or extension, then the arguments, an argument with a space or a quote in it wrapped in quotes.</summary>
    public static string Join(string executable, IEnumerable<string> arguments) =>
        string.Join(' ', new[] { Path.GetFileNameWithoutExtension(executable) }.Concat(arguments.Select(Quote)));

    private static string Quote(string argument) =>
        argument.Length > 0 && argument.IndexOfAny([' ', '\t', '"']) < 0
            ? argument
            : "\"" + argument.Replace("\"", "\\\"") + "\"";
}
