using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

public class AllocatedSizeLookupTests
{
    private static readonly DateTime Stamp = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static IEnumerable<ListedEntry> Fake(string folder, Action onError) => folder switch
    {
        @"C:\Fake" => [new("a.bin", 4096, 10, Stamp), new("b.bin", 8192, 20, Stamp)],
        @"C:\Fake\sub" => [new("c.bin", 12288, 30, Stamp)],
        _ => [],
    };

    [Fact]
    public void A_parent_is_not_listed_again_after_each_subfolder_when_the_walk_asks_for_depth()
    {
        var counted = 0;
        var lookup = new AllocatedSizeLookup((folder, onError) => { counted++; return Fake(folder, onError); }, maxCachedFolders: 8);

        // A depth-first walk: a parent file, a subfolder file, the parent's next file.
        Assert.Equal(4096, lookup.Allocated(@"C:\Fake\a.bin", 10));
        Assert.Equal(12288, lookup.Allocated(@"C:\Fake\sub\c.bin", 30));
        Assert.Equal(8192, lookup.Allocated(@"C:\Fake\b.bin", 20));

        Assert.Equal(2, counted);
        Assert.Equal(2, lookup.Listings);
    }

    [Fact]
    public void A_file_missing_from_a_partly_failed_listing_counts_the_length_the_walk_saw()
    {
        var lookup = new AllocatedSizeLookup((folder, onError) =>
        {
            onError();
            return [new("a.bin", 4096, 10, Stamp)];
        });

        Assert.Equal(4096, lookup.Allocated(@"C:\Fake\a.bin", 10));
        Assert.Equal(777, lookup.Allocated(@"C:\Fake\unlisted.bin", 777));
    }

    [Fact]
    public void A_file_missing_from_a_complete_listing_counts_zero()
    {
        var lookup = new AllocatedSizeLookup(Fake);

        Assert.Equal(0, lookup.Allocated(@"C:\Fake\gone.bin", 777));
    }

    [Fact]
    public void The_default_keeps_one_folder_and_lists_again_after_a_jump()
    {
        var lookup = new AllocatedSizeLookup(Fake);

        lookup.Allocated(@"C:\Fake\a.bin", 10);
        lookup.Allocated(@"C:\Fake\sub\c.bin", 30);
        Assert.Equal(8192, lookup.Allocated(@"C:\Fake\b.bin", 20));

        Assert.Equal(3, lookup.Listings);
    }

    [Fact]
    public void A_forgotten_folder_is_listed_again_and_the_cache_never_outgrows_its_cap()
    {
        var lookup = new AllocatedSizeLookup(Fake, maxCachedFolders: 2);

        lookup.Allocated(@"C:\Fake\a.bin", 10);
        lookup.Forget(@"C:\Fake");
        lookup.Allocated(@"C:\Fake\a.bin", 10);
        Assert.Equal(2, lookup.Listings);

        lookup.Allocated(@"C:\Fake\sub\c.bin", 30);
        lookup.Allocated(@"C:\Other\x.bin", 5);
        lookup.Allocated(@"C:\Fake\a.bin", 10);
        Assert.Equal(5, lookup.Listings);
    }
}
