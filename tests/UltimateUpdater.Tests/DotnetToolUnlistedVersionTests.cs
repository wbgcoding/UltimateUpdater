using System.Net;
using System.Net.Http;
using UltimateUpdater.Models;
using UltimateUpdater.Services.Sources.PackageManagers;
using UltimateUpdater.Services.Sources.Shared;

namespace UltimateUpdater.Tests;

/// <summary>
/// The NuGet flat-container index lists unlisted versions too, and `dotnet tool update` never installs one:
/// offering it would bring the row back after every scan. The registration leaf says which are listed.
/// </summary>
public class DotnetToolUnlistedVersionTests
{
    private sealed class NuGetHandler(HashSet<string> unlisted) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString();
            Requests.Add(url);

            if (url.EndsWith("/index.json", StringComparison.Ordinal) && url.Contains("v3-flatcontainer", StringComparison.Ordinal))
                return Task.FromResult(Json("""{"versions":["1.0.0","1.1.0","2.0.0","2.1.0","3.0.0-preview.1"]}"""));

            var version = url[(url.LastIndexOf('/') + 1)..^".json".Length];
            return Task.FromResult(unlisted.Contains(version)
                ? Json("""{"catalogEntry":"https://api.nuget.org/v3/catalog0/x.json","listed":false,"published":"1900-01-01T00:00:00+00:00"}""")
                : Json("""{"catalogEntry":"https://api.nuget.org/v3/catalog0/x.json","listed":true,"published":"2024-05-01T00:00:00+00:00"}"""));
        }

        private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };
    }

    private static readonly IReadOnlyList<OutdatedPackage> Tool = [new("alpha", "alpha", "1.0.0", null)];

    private static async Task<IReadOnlyList<UpdateItem>> Check(params string[] unlisted) =>
        await new DotnetToolSource(new LoggingService(), new HttpClient(new NuGetHandler([.. unlisted])))
            .CheckAgainstNuGetAsync(Tool, CancellationToken.None);

    [Fact]
    public async Task An_unlisted_newest_version_is_not_offered_the_listed_one_before_it_is()
    {
        var rows = await Check("2.1.0");

        Assert.Equal("2.0.0", Assert.Single(rows).AvailableVersion);
    }

    [Fact]
    public async Task When_every_newer_version_is_unlisted_there_is_no_row()
    {
        Assert.Empty(await Check("1.1.0", "2.0.0", "2.1.0"));
    }

    [Fact]
    public async Task A_listed_newest_version_is_offered_as_before()
    {
        Assert.Equal("2.1.0", Assert.Single(await Check()).AvailableVersion);
    }

    [Fact]
    public async Task A_tool_already_on_the_newest_listed_version_asks_nothing_about_listing()
    {
        var handler = new NuGetHandler([]);
        var current = new List<OutdatedPackage> { new("alpha", "alpha", "2.1.0", null) };

        var rows = await new DotnetToolSource(new LoggingService(), new HttpClient(handler))
            .CheckAgainstNuGetAsync(current, CancellationToken.None);

        Assert.Empty(rows);
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData("""{"listed":false,"published":"1900-01-01T00:00:00+00:00"}""", false)]
    [InlineData("""{"listed":false}""", false)]
    [InlineData("""{"catalogEntry":{"listed":false}}""", false)]
    [InlineData("""{"published":"1900-01-01T00:00:00+00:00"}""", false)]
    [InlineData("""{"listed":true,"published":"2024-05-01T00:00:00+00:00"}""", true)]
    [InlineData("""{"catalogEntry":"https://api.nuget.org/v3/catalog0/x.json"}""", true)]
    [InlineData("""{"versions":["1.0.0"]}""", true)]
    [InlineData("not json", true)]
    [InlineData("", true)]
    public void The_leaf_marks_a_version_unlisted_only_when_it_says_so(string json, bool expectedListed) =>
        Assert.Equal(expectedListed, PackageMetadataParsers.ParseNuGetListed(json));

    [Fact]
    public void The_stable_versions_keep_the_feeds_order_and_drop_prereleases()
    {
        var versions = PackageManagerParsers.ParseNuGetStableVersions("""{"versions":["1.0.0","2.0.0-beta","2.0.0",7,"3.0.0-rc.1"]}""");

        Assert.Equal(["1.0.0", "2.0.0"], versions);
    }
}
