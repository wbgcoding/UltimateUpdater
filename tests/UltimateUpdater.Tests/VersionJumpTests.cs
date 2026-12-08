using UltimateUpdater.Services.Scan;

namespace UltimateUpdater.Tests;

public class VersionJumpTests
{
    [Theory]
    [InlineData("3.9.1", "4.0.0", true)]
    [InlineData("v1.2", "v2.0", true)]
    [InlineData("1.2", "v2.0", true)]
    [InlineData("2024.1", "2025.1", false)]
    [InlineData("117", "118", false)]
    [InlineData("1.2", "1.10", false)]
    [InlineData("abc", "2.0", false)]
    [InlineData("1.2", "abc", false)]
    [InlineData("4.0.0", "3.9.1", false)]
    [InlineData("1999.1", "2.0", false)]
    [InlineData("3.0", "2024.1", false)]
    [InlineData(null, "2.0", false)]
    [InlineData("1.0", null, false)]
    [InlineData(" 1.0 ", "2.0", true)]
    public void Only_a_higher_first_number_in_dotted_versions_is_a_major_jump(string? installed, string? available, bool expected) =>
        Assert.Equal(expected, VersionJump.IsMajorJump(installed, available));
}
