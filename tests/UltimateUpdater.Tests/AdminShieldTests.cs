using UltimateUpdater.Models;
using UltimateUpdater.Services.Sources;

namespace UltimateUpdater.Tests;

/// <summary>The table's admin shield reads the install queue's own elevation rule, never a table of its own.</summary>
[Trait("Layer", "UI")]
public class AdminShieldTests
{
    [Theory]
    [InlineData("winget", "machine", true)]
    [InlineData("winget", "user", true)]
    [InlineData("winget", null, true)]
    [InlineData("pip", "user", false)]
    [InlineData("npm", null, false)]
    [InlineData("windowsupdate", null, true)]
    [InlineData("msstore", null, false)]
    public void Shield_matches_the_queue_rule(string sourceId, string? scope, bool expected)
    {
        var logging = new LoggingService();
        var folder = Directory.CreateTempSubdirectory("wu-shield-test-").FullName;
        try
        {
            var settings = new SettingsService(logging, Path.Combine(folder, "settings.json"));
            var queue = new InstallQueue([], settings, new HistoryService(logging), logging);
            var item = new UpdateItem
            {
                Id = "Example.Widget", SourceId = sourceId, Category = UpdateCategory.Software, Name = "Example Widget",
                InstalledVersion = "1.0", AvailableVersion = "2.0",
            }.WithInstallScope(scope);

            var row = new UpdateRowViewModel(item);

            Assert.Equal(expected, row.NeedsAdmin);
            Assert.Equal(queue.RequiresElevation(item, InstallAction.Install), row.NeedsAdmin);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
