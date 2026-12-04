using System.Net;
using System.Net.Http;
using UltimateUpdater.Models;
using UltimateUpdater.Services.Sources;
using UltimateUpdater.Services.Sources.Runtimes;

namespace UltimateUpdater.Tests;

/// <summary>
/// `uv tool upgrade` keeps to the bound a tool was installed with and answers "nothing to upgrade" with exit
/// 0, so a newest PyPI version outside that bound must not be offered as an update that never lands.
/// </summary>
public class UvToolBoundTests
{
    private sealed class PyPiHandler(string latest) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"info\":{\"version\":\"" + latest + "\"}}"),
            });
    }

    private static readonly IReadOnlyList<OutdatedPackage> Cowsay = [new("cowsay", "cowsay", "5.0", null)];

    private static Task<IReadOnlyList<UpdateItem>> Check(string latest, IReadOnlyDictionary<string, string>? bounds) =>
        new UvToolSource(new LoggingService(), new HttpClient(new PyPiHandler(latest)))
            .CheckAgainstPyPiAsync(Cowsay, CancellationToken.None, bounds);

    [Fact]
    public void The_listing_with_bounds_gives_each_bound_by_normalized_tool_name()
    {
        const string output = """
            actionlint-py v1.7.12.25
            - actionlint
            cowsay v5.0 [required: <6]
            - cowsay
            Some_Tool v2.1 [required: >=2, <3] [latest: 2.9]
            - some-tool
            """;

        var bounds = PackageManagerParsers.ParseUvToolSpecifiers(output);

        Assert.Equal(2, bounds.Count);
        Assert.Equal("<6", bounds["cowsay"]);
        Assert.Equal(">=2, <3", bounds["some-tool"]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("No tools installed")]
    [InlineData("- cowsay")]
    public void A_listing_without_bounds_gives_none(string output) =>
        Assert.Empty(PackageManagerParsers.ParseUvToolSpecifiers(output));

    [Fact]
    public async Task A_newest_version_outside_the_installed_bound_is_not_offered()
    {
        var rows = await Check("6.1", new Dictionary<string, string> { ["cowsay"] = "<6" });

        Assert.Empty(rows);
    }

    [Fact]
    public async Task A_newest_version_inside_the_installed_bound_is_still_offered()
    {
        var rows = await Check("5.4", new Dictionary<string, string> { ["cowsay"] = "<6" });

        var row = Assert.Single(rows);
        Assert.Equal("5.4", row.AvailableVersion);
    }

    [Fact]
    public async Task A_bound_that_cannot_be_read_does_not_hide_the_update()
    {
        var rows = await Check("5.4", new Dictionary<string, string> { ["cowsay"] = "<6, ^junk" });

        Assert.Single(rows);
        Assert.Single(await Check("5.4", new Dictionary<string, string> { ["cowsay"] = "junk" }));
        Assert.Empty(await Check("6.1", new Dictionary<string, string> { ["cowsay"] = "<6, ^junk" }));
    }

    [Fact]
    public async Task A_tool_without_a_bound_is_offered_as_before()
    {
        Assert.Single(await Check("6.1", new Dictionary<string, string>()));
        Assert.Single(await Check("6.1", null));
    }
}
