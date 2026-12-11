#if DEBUG
using UltimateUpdater.Review;

namespace UltimateUpdater.Tests;

/// <summary>
/// The review harness is how the cleanup surfaces get looked at on the VM, so every window state the cleanup chapter
/// promises must be registered. A scene that slipped into another lambda once compiled fine and was simply missing.
/// </summary>
public class ReviewCatalogCleanupTests
{
    [Theory]
    [InlineData("cleanup.choosing")]
    [InlineData("cleanup.measured")]
    [InlineData("cleanup.profiles")]
    [InlineData("cleanup.filtered")]
    [InlineData("cleanup.legend")]
    [InlineData("cleanup.browser")]
    [InlineData("cleanup.cleaning")]
    [InlineData("cleanup.finished")]
    [InlineData("cleanup.finished-gain")]
    [InlineData("cleanup.stopped")]
    [InlineData("cleanup.history")]
    [InlineData("cleanup.custom-tasks")]
    [InlineData("cleanup.custom-task-editor")]
    [InlineData("cleanup.large-items")]
    public void Every_cleanup_surface_is_registered_in_the_cleanup_area(string id)
    {
        var surface = Assert.Single(ReviewCatalog.All, s => s.Id == id);

        Assert.Equal("cleanup", surface.Area);
    }
}
#endif
