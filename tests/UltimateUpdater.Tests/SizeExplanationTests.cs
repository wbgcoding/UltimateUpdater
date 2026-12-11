using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.ViewModels.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>The tooltip that explains why a listed size differs from the length of the files.</summary>
[Collection("UiLanguage")]
public class SizeExplanationTests
{
    private const long Mb = 1024 * 1024;

    private static string Text(long allocated, long logical)
    {
        LocalizationService.Instance.Apply("en");
        return SizeExplanation.Text(allocated, logical)!;
    }

    [Fact]
    public void A_clear_gap_names_both_figures()
    {
        var text = Text(4 * Mb, 1 * Mb);

        Assert.Equal($"Takes up {ByteSize.Format(4 * Mb)} on the drive ({ByteSize.Format(1 * Mb)} of file content).", text);
    }

    [Fact]
    public void A_gap_the_other_way_round_is_explained_too()
    {
        Assert.NotNull(Text(1 * Mb, 4 * Mb));
    }

    [Theory]
    [InlineData(100L, 100L)]
    [InlineData(1000L, 1049L)]
    [InlineData(1049L, 1000L)]
    [InlineData(5000L, 0L)]
    [InlineData(0L, 0L)]
    public void Figures_within_five_percent_or_an_unmeasured_content_get_no_tooltip(long allocated, long logical)
    {
        LocalizationService.Instance.Apply("en");

        Assert.Null(SizeExplanation.Text(allocated, logical));
    }

    [Fact]
    public void A_leftover_row_carries_the_tooltip_and_the_listed_size_is_the_allocated_one()
    {
        LocalizationService.Instance.Apply("en");
        var row = new LeftoverCandidateViewModel(new LeftoverCandidateDto
        {
            Path = "C:\\Program Files\\OldTool",
            DisplayName = "OldTool",
            SizeBytes = 8 * Mb,
            LogicalBytes = 2 * Mb,
        });

        Assert.Equal(ByteSize.Format(8 * Mb), row.SizeText);
        Assert.Contains(ByteSize.Format(2 * Mb), row.SizeTooltip);
    }

    [Fact]
    public void The_leftover_figures_survive_the_trip_over_the_pipe()
    {
        var candidate = new LeftoverCandidate("C:\\x", "x", 4096, DateTimeOffset.UnixEpoch, LogicalBytes: 10);

        var message = CleanupWorker.ScanMessage("leftovers", new CleanupScanResult(0, 1, 0) { Candidates = [candidate] });

        var dto = Assert.Single(message.LeftoverCandidates!);
        Assert.Equal(4096, dto.SizeBytes);
        Assert.Equal(10, dto.LogicalBytes);
    }
}
