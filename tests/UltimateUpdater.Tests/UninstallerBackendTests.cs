using UltimateUpdater.Services.Uninstall;

namespace UltimateUpdater.Tests;

/// <summary>The history line the uninstaller writes for a removed program.</summary>
public class UninstallerBackendTests
{
    private static InstalledProgramEntry Entry(string? wingetId) => new()
    {
        Key = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Foo", Name = "Foo", Version = "2.1", WingetId = wingetId,
    };

    [Fact]
    public void A_removed_program_with_a_winget_id_is_recorded_with_it()
    {
        var line = UninstallerBackend.HistoryForRemoved(Entry("Vendor.Foo-Pro_2+x"));

        Assert.Equal("Vendor.Foo-Pro_2+x", line.WingetId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("a")]
    [InlineData(".Foo")]
    [InlineData("Vendor.Foo; calc")]
    [InlineData("Vendor.Foo --force")]
    [InlineData("Vendor\\Foo")]
    [InlineData("Vendor.Foo\"")]
    public void An_odd_winget_id_is_not_recorded(string id)
    {
        Assert.Null(UninstallerBackend.HistoryForRemoved(Entry(id)).WingetId);
        Assert.Null(UninstallerBackend.HistoryForRemoved(Entry(new string('a', 129))).WingetId);
    }

    [Fact]
    public void A_program_without_a_winget_id_records_none()
    {
        Assert.Null(UninstallerBackend.HistoryForRemoved(Entry(null)).WingetId);
    }
}
