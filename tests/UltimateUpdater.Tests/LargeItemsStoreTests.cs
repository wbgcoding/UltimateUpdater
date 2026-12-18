using UltimateUpdater.Services.Cleanup.LargeItems;

namespace UltimateUpdater.Tests;

/// <summary>The saved last scan of each drive: written once, read back whole, never trusted past its version.</summary>
[Trait("Layer", "Integration")]
public sealed class LargeItemsStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "uu-large-store-" + Guid.NewGuid().ToString("N"));

    private string FilePath => Path.Combine(_dir, LargeItemsStore.FileName);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private LargeItemsStore Store() => new(new LoggingService(), FilePath);

    private static StoredDriveScan Scan(DateTimeOffset at, string file, long bytes) => StoredDriveScan.From(
        new LargeItemReport(
            [new LargeItem(file, bytes, new DateTime(2025, 6, 1, 12, 0, 0, DateTimeKind.Local), false)],
            [new LargeItem(Path.GetDirectoryName(file)!, bytes + 10, new DateTime(2025, 6, 2, 8, 30, 0, DateTimeKind.Local), true)],
            Unreadable: 3),
        at);

    [Fact]
    public void A_saved_scan_reads_back_unchanged()
    {
        var at = new DateTimeOffset(2026, 1, 5, 10, 20, 30, TimeSpan.FromHours(1));
        Store().Save(@"D:\", Scan(at, @"D:\Videos\big.mkv", 8_000_000_000));

        var loaded = Store().Load();

        var drive = Assert.Single(loaded).Value;
        Assert.Equal(@"D:\", Assert.Single(loaded).Key);
        Assert.Equal(at, drive.ScannedAt);
        Assert.Equal(3, drive.Unreadable);
        var file = Assert.Single(drive.Files);
        Assert.Equal(@"D:\Videos\big.mkv", file.Path);
        Assert.Equal(8_000_000_000, file.Bytes);
        Assert.Equal(new DateTime(2025, 6, 1, 12, 0, 0, DateTimeKind.Local), file.LastWrite);
        var folder = Assert.Single(drive.Folders);
        Assert.Equal(@"D:\Videos", folder.Path);
        Assert.Equal(8_000_000_010, folder.Bytes);
    }

    [Fact]
    public void Saving_one_drive_keeps_the_others_and_replaces_its_own()
    {
        var at = DateTimeOffset.UtcNow;
        Store().Save(@"C:\", Scan(at, @"C:\a.bin", 100));
        Store().Save(@"D:\", Scan(at, @"D:\b.bin", 200));
        Store().Save(@"C:\", Scan(at.AddDays(1), @"C:\c.bin", 300));

        var loaded = Store().Load();

        Assert.Equal(2, loaded.Count);
        Assert.Equal(@"C:\c.bin", loaded[@"C:\"].Files.Single().Path);
        Assert.Equal(@"D:\b.bin", loaded["d:\\"].Files.Single().Path);
    }

    [Fact]
    public void The_file_carries_a_version_and_names_no_protection_state()
    {
        Store().Save(@"C:\", Scan(DateTimeOffset.UtcNow, @"C:\a.bin", 100));

        var text = File.ReadAllText(FilePath);

        Assert.Contains("\"version\":" + LargeItemsStore.FormatVersion, text);
        Assert.DoesNotContain("rotected", text);
    }

    [Fact]
    public void A_file_of_another_version_reads_as_empty()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(FilePath, "{\"version\":99,\"drives\":{\"C:\\\\\":{\"scannedAt\":\"2026-01-01T00:00:00+00:00\",\"files\":[{\"path\":\"C:\\\\x\",\"bytes\":1}]}}}");

        Assert.Empty(Store().Load());
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{\"version\":1,\"drives\":null}")]
    public void A_broken_file_reads_as_empty_and_the_next_save_repairs_it(string content)
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(FilePath, content);
        Assert.Empty(Store().Load());

        Store().Save(@"C:\", Scan(DateTimeOffset.UtcNow, @"C:\a.bin", 100));

        Assert.Single(Store().Load());
    }

    [Fact]
    public void A_missing_file_reads_as_empty()
    {
        Assert.Empty(Store().Load());
    }

    [Fact]
    public void A_hand_edited_null_entry_is_dropped_not_passed_on()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(FilePath,
            "{\"version\":1,\"drives\":{\"C:\\\\\":null,\"D:\\\\\":{\"scannedAt\":\"2026-01-01T00:00:00+00:00\",\"files\":[null,{\"path\":\"\",\"bytes\":1},{\"path\":\"D:\\\\a\",\"bytes\":2}],\"folders\":null}}}");

        var loaded = Store().Load();

        var drive = Assert.Single(loaded).Value;
        Assert.Equal("D:\\a", Assert.Single(drive.Files).Path);
        Assert.Empty(drive.Folders);
    }
}
