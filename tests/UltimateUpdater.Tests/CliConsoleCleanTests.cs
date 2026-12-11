using UltimateUpdater.Services.Cli;

namespace UltimateUpdater.Tests;

/// <summary>What a printed line never carries: control characters and the marks that reorder text in a terminal.</summary>
public class CliConsoleCleanTests
{
    [Theory]
    [InlineData("a‏b", "a?b")]
    [InlineData("a‎b", "a?b")]
    [InlineData("a؜b", "a?b")]
    [InlineData("a‮b", "a?b")]
    [InlineData("a⁧b", "a?b")]
    [InlineData("a\x1B[2Jb", "a?[2Jb")]
    [InlineData("a\tb", "a b")]
    [InlineData("plain text", "plain text")]
    public void Clean_replaces_control_and_direction_marks(string line, string expected)
    {
        Assert.Equal(expected, CliConsole.Clean(line));
    }
}
