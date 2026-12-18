using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>Catalogue rows that are built from what is installed on the machine rather than listed by hand.</summary>
public class CleanupCatalogTests
{
    private static InstalledBrowser Fake(string id, string name, BrowserFamily family) =>
        new(id, name, family, [id], [new BrowserProfile("Default", $@"C:\fake\{id}\Default", $@"C:\fake\{id}\Default")]);

    private static IReadOnlyList<CleanupTarget> BuildWithBrowsers()
    {
        CleanupCatalog.BrowsersForTest.Value =
        [
            Fake("edge", "Microsoft Edge", BrowserFamily.Chromium),
            Fake("firefox", "Firefox", BrowserFamily.Firefox),
        ];
        try
        {
            return CleanupCatalog.Build();
        }
        finally
        {
            CleanupCatalog.BrowsersForTest.Value = null;
        }
    }

    [Fact]
    public void Browser_rows_are_default_off_and_only_the_two_cache_rows_run_unattended_or_in_bulk()
    {
        var rows = BuildWithBrowsers().Where(t => t.Kind == CleanupKind.BrowserData).ToList();

        Assert.NotEmpty(rows);
        Assert.All(rows, row =>
        {
            Assert.False(row.DefaultEnabled, row.Id);
            Assert.False(row.NeedsElevation, row.Id);
            Assert.NotNull(row.Browser);
            Assert.StartsWith("browser:", row.Id, StringComparison.Ordinal);
            Assert.Equal([row.Browser!.Browser.DisplayName], row.TitleArguments);
            var isCache = row.Browser.Kind is BrowserDataKind.Cache or BrowserDataKind.WebsiteCache;
            Assert.Equal(isCache ? CleanupRiskLevel.Safe : CleanupRiskLevel.Considered, row.RiskLevel);
            Assert.True(isCache == CleanupHeadlessRules.AllowsUnattended(row), row.Id);
            Assert.True(isCache == CleanupHeadlessRules.AllowsBulkSelection(row), row.Id);
        });
    }

    [Fact]
    public void Every_kind_a_browser_offers_has_one_row_firefox_has_no_history_and_chromium_no_form_data()
    {
        var ids = BuildWithBrowsers().Select(t => t.Id).ToHashSet();

        foreach (var kind in new[] { "cache", "websitecache", "history", "downloads", "cookies", "sessions" })
            Assert.Contains($"browser:edge:{kind}", ids);

        foreach (var kind in new[] { "cache", "downloads", "cookies", "sessions", "formdata" })
            Assert.Contains($"browser:firefox:{kind}", ids);

        Assert.DoesNotContain("browser:firefox:history", ids);
        Assert.DoesNotContain("browser:firefox:websitecache", ids);
        Assert.DoesNotContain("browser:edge:formdata", ids);
    }

    [Fact]
    public void Browser_rows_sit_in_the_browser_group_after_the_caches()
    {
        foreach (var row in BuildWithBrowsers().Where(t => t.Kind == CleanupKind.BrowserData))
            Assert.Equal(CleanupGroupKey.Browser, CleanupGroups.For(row));

        var order = CleanupGroups.Order.ToList();
        Assert.Equal(order.IndexOf(CleanupGroupKey.Caches) + 1, order.IndexOf(CleanupGroupKey.Browser));
    }

    [Fact]
    public void A_machine_without_browsers_has_no_browser_rows()
    {
        CleanupCatalog.BrowsersForTest.Value = [];
        try
        {
            Assert.DoesNotContain(CleanupCatalog.Build(), t => t.Kind == CleanupKind.BrowserData);
        }
        finally
        {
            CleanupCatalog.BrowsersForTest.Value = null;
        }
    }
}
