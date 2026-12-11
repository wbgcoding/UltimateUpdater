namespace UltimateUpdater.Tests;

/// <summary>What the diagnostics package hides of the machine and the user before it is shared in a public issue.</summary>
public class DiagnosticsScrubTests
{
    private static readonly string User = Environment.UserName;
    private static readonly string Machine = Environment.MachineName;

    [Theory]
    [InlineData(@"D:\Backup\{u}", @"D:\Backup\%USERNAME%")]
    [InlineData(@"""D:\Data\{u}""", @"""D:\Data\%USERNAME%""")]
    [InlineData(@"D:\Data\{u}\x.txt", @"D:\Data\%USERNAME%\x.txt")]
    [InlineData(@"saved to D:\Data\{u} today", @"saved to D:\Data\%USERNAME% today")]
    [InlineData(@"/home/{u}", @"/home/%USERNAME%")]
    public void The_user_name_is_hidden_wherever_a_path_names_it(string template, string expected)
    {
        Assert.Equal(expected, DiagnosticsBundle.Scrub(template.Replace("{u}", User, StringComparison.Ordinal)));
    }

    [Fact]
    public void A_longer_name_that_only_starts_like_the_user_is_left_alone()
    {
        var text = @"D:\Backup\" + User + "-archive";

        Assert.Equal(text, DiagnosticsBundle.Scrub(text));
    }

    [Theory]
    [InlineData(@"copy \\SERVER\share\x.txt", @"copy \\***\share\x.txt")]
    [InlineData(@"""\\nas.local\media""", @"""\\***\media""")]
    public void The_host_of_a_unc_path_is_hidden(string text, string expected)
    {
        Assert.Equal(expected, DiagnosticsBundle.Scrub(text));
    }

    [Theory]
    [InlineData(@"\\?\C:\Windows\x")]
    [InlineData(@"\\.\pipe\name")]
    [InlineData(@"C:\\Tools\\bin")]
    public void Device_prefixes_and_doubled_backslash_paths_are_not_taken_for_a_host(string text)
    {
        Assert.Equal(text, DiagnosticsBundle.Scrub(text));
    }

    [Fact]
    public void The_machine_name_is_hidden_as_a_word()
    {
        Assert.Equal("host %COMPUTERNAME% refused", DiagnosticsBundle.Scrub($"host {Machine} refused"));
        Assert.Equal($"x{Machine}y", DiagnosticsBundle.Scrub($"x{Machine}y"));
    }
}
