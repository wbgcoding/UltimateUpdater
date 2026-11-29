using UltimateUpdater.Services.Sources;

namespace UltimateUpdater.Tests;

public class NodeEngineRangeTests
{
    [Theory]
    [InlineData("^20.17 || >=22.9", "18.19.0", false)]
    [InlineData("^20.17 || >=22.9", "20.17.0", true)]
    [InlineData("^20.17 || >=22.9", "21.0.0", false)]
    [InlineData("^20.17 || >=22.9", "22.9.0", true)]
    [InlineData(">=18", "18.0.0", true)]
    [InlineData(">=18 <22", "22.1.0", false)]
    [InlineData("~20.1.0", "20.1.9", true)]
    [InlineData("~20.1.0", "20.2.0", false)]
    [InlineData("^0.2.3", "0.2.9", true)]
    [InlineData("^0.2.3", "0.3.0", false)]
    public void Satisfies_follows_the_npm_range_rules(string range, string node, bool expected)
    {
        Assert.Equal(expected, NodeEngineRange.Satisfies(range, node));
    }

    /// <summary>npm reads a bound with fewer than three parts as a range: "20" is 20.x, "20.1" is 20.1.x.</summary>
    [Theory]
    [InlineData("20", "20.11.0", true)]
    [InlineData("20", "21.0.0", false)]
    [InlineData("20.1", "20.1.7", true)]
    [InlineData("20.1", "20.2.0", false)]
    [InlineData("<=22", "22.5.0", true)]
    [InlineData("<=22", "23.0.0", false)]
    [InlineData("<=22.1", "22.1.9", true)]
    [InlineData("<=22.1", "22.2.0", false)]
    [InlineData(">16", "16.5.0", false)]
    [InlineData(">16", "17.0.0", true)]
    [InlineData(">16.2", "16.2.9", false)]
    [InlineData(">16.2", "16.3.0", true)]
    [InlineData("~20", "20.11.0", true)]
    [InlineData("~20", "21.0.0", false)]
    [InlineData("~20.1", "20.1.9", true)]
    [InlineData("~20.1", "20.2.0", false)]
    [InlineData("^0", "0.9.0", true)]
    [InlineData("^0", "1.0.0", false)]
    [InlineData("18 || 20 || >=22", "20.11.0", true)]
    [InlineData(">=18 <=22", "22.5.0", true)]
    [InlineData(">=18 <=22", "23.0.0", false)]
    public void A_partial_version_is_a_range_not_its_zero_padded_point(string range, string node, bool expected)
    {
        Assert.Equal(expected, NodeEngineRange.Satisfies(range, node));
    }

    [Theory]
    [InlineData("1.x", "20.0.0")]
    [InlineData("*", "20.0.0")]
    [InlineData(">=18", "not a version")]
    [InlineData(null, "20.0.0")]
    [InlineData(">=18", null)]
    public void An_unreadable_side_is_unknown_never_unsatisfied(string? range, string? node)
    {
        Assert.Null(NodeEngineRange.Satisfies(range, node));
    }

    /// <summary>A comparator that cannot be read makes the whole alternative unknown, even after an earlier one failed.</summary>
    [Theory]
    [InlineData("14 - 18", "16.20.0")]
    [InlineData(">=14 1.x", "12.0.0")]
    public void An_unreadable_comparator_after_a_failed_one_is_still_unknown(string range, string node)
    {
        Assert.Null(NodeEngineRange.Satisfies(range, node));
    }

    /// <summary>A bound part at int.MaxValue would overflow when a ceiling adds one; it reads as unknown.</summary>
    [Theory]
    [InlineData("~1.2147483647")]
    [InlineData("^2147483647")]
    [InlineData("<=2147483647")]
    [InlineData("^0.0.2147483647")]
    public void A_bound_part_that_would_overflow_is_unknown_not_a_crash(string range)
    {
        Assert.Null(NodeEngineRange.Satisfies(range, "20.0.0"));
    }

    [Fact]
    public void Engine_is_read_from_the_manifest_or_null()
    {
        Assert.Equal(">=18", NodeEngineRange.ParseNodeEngine("""{"engines":{"node":">=18"}}"""));
        Assert.Null(NodeEngineRange.ParseNodeEngine("""{"version":"1.0.0"}"""));
        Assert.Null(NodeEngineRange.ParseNodeEngine("""{"engines":["node"]}"""));
        Assert.Null(NodeEngineRange.ParseNodeEngine("not json"));
    }
}
