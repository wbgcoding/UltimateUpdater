namespace UltimateUpdater.Tests;

/// <summary>The review catalog lists every window state once; a registration nested in another scene's lambda never shows up.</summary>
public class ReviewCatalogTests
{
#if DEBUG
    [Theory]
    [InlineData("cleanup.history")]
    [InlineData("cleanup.large-items")]
    public void The_catalog_lists_the_cleanup_scene(string id)
    {
        Assert.Contains(Review.ReviewCatalog.All, surface => surface.Id == id);
    }
#else
    [Fact]
    public void The_catalog_does_not_exist_in_a_release_build()
    {
        Assert.Null(typeof(App).Assembly.GetType("UltimateUpdater.Review.ReviewCatalog"));
    }
#endif
}
