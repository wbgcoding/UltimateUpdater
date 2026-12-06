using UltimateUpdater.Services.Uninstall;

namespace UltimateUpdater.Tests;

/// <summary>The one Windows spelling of an install folder: backslashes, no doubled or trailing separator, other text untouched.</summary>
public class InstallLocationNormalizeTests
{
    [Theory]
    [InlineData("D:/Ubisoft/Far Cry 5/", @"D:\Ubisoft\Far Cry 5")]
    [InlineData("E:/Riot Games/VALORANT/live", @"E:\Riot Games\VALORANT\live")]
    [InlineData("C:/", @"C:\")]
    [InlineData(@"C:\", @"C:\")]
    [InlineData(@"\\server/share/x", @"\\server\share\x")]
    [InlineData(@"\\server\share\", @"\\server\share")]
    [InlineData("//server/share/x", @"\\server\share\x")]
    [InlineData(@"""C:\A\""", @"C:\A")]
    [InlineData(@"  C:\A\\B//C  ", @"C:\A\B\C")]
    public void A_drive_or_network_path_gets_backslashes_and_no_trailing_separator(string input, string expected) =>
        Assert.Equal(expected, InstallPath.Normalize(input));

    [Theory]
    [InlineData("steam://x")]
    [InlineData("")]
    [InlineData(@"relative/path")]
    [InlineData(@"Tools\App")]
    [InlineData("C:")]
    public void Anything_else_stays_as_it_is(string input) => Assert.Equal(input, InstallPath.Normalize(input));

    [Fact]
    public void Null_gives_an_empty_text() => Assert.Equal(string.Empty, InstallPath.Normalize(null));
}
