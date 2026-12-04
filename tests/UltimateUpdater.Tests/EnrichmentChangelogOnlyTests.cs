using UltimateUpdater.Services.Sources;

namespace UltimateUpdater.Tests;

/// <summary>
/// A changelog click leaves an entry with only the changelog in it; the scan's enrichment must not treat
/// that as a finished entry and skip the date, size and project link.
/// </summary>
public class EnrichmentChangelogOnlyTests
{
    [Fact]
    public void An_entry_with_only_a_changelog_link_is_not_finished()
    {
        Assert.True(EnrichmentCache.IsChangelogOnly(new UpdateEnrichment(null, null, ChangelogUrl: "https://example.com/r")));
    }

    [Fact]
    public void An_entry_with_only_a_changelog_text_is_not_finished()
    {
        Assert.True(EnrichmentCache.IsChangelogOnly(new UpdateEnrichment(null, null, ChangelogBody: "notes")));
    }

    [Fact]
    public void A_remembered_empty_changelog_link_is_still_not_finished()
    {
        Assert.True(EnrichmentCache.IsChangelogOnly(new UpdateEnrichment(null, null, ChangelogUrl: string.Empty)));
    }

    [Theory]
    [MemberData(nameof(FinishedEntries))]
    public void An_entry_that_carries_any_registry_fact_is_finished(UpdateEnrichment entry)
    {
        Assert.False(EnrichmentCache.IsChangelogOnly(entry));
    }

    [Fact]
    public void An_entry_with_nothing_at_all_is_not_a_changelog_entry()
    {
        Assert.False(EnrichmentCache.IsChangelogOnly(default));
    }

    public static TheoryData<UpdateEnrichment> FinishedEntries() => new()
    {
        new UpdateEnrichment(DateTimeOffset.UnixEpoch.AddYears(50), null, ChangelogUrl: "https://example.com/r"),
        new UpdateEnrichment(null, 1024, ChangelogUrl: "https://example.com/r"),
        new UpdateEnrichment(null, null, ProjectUrl: "https://example.com", ChangelogUrl: "https://example.com/r"),
        new UpdateEnrichment(null, null, Publisher: "Acme", ChangelogBody: "notes"),
    };
}
