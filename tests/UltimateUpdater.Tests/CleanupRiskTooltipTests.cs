using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>The risk dot's tooltip: a long text per level, and the area's own consequence below it for anything above Safe.</summary>
[Collection("UiLanguage")]
public class CleanupRiskTooltipTests
{
    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void Each_level_has_its_own_long_text_and_the_area_line_only_when_not_safe(string language)
    {
        try
        {
            LocalizationService.Instance.Apply(language);
            var loc = LocalizationService.Instance;
            var targets = CleanupCatalog.Build();
            var longTexts = new HashSet<string>();

            foreach (var level in Enum.GetValues<CleanupRiskLevel>())
            {
                var target = targets.First(t => t.RiskLevel == level && !string.IsNullOrWhiteSpace(loc[t.ConsequenceKey]));
                var item = new CleanupItemViewModel(target, () => { });
                var longText = loc[CleanupItemViewModel.RiskTooltipKey(level)];

                Assert.False(string.IsNullOrWhiteSpace(longText));
                Assert.True(longTexts.Add(longText), $"{level} shares its long text with another level");

                if (level == CleanupRiskLevel.Safe)
                {
                    Assert.Equal(longText, item.RiskTooltip);
                    continue;
                }

                var lines = item.RiskTooltip.Split("\n\n");
                Assert.Equal(2, lines.Length);
                Assert.Equal(longText, lines[0]);
                Assert.Equal(string.Format(loc["CleanupRiskTooltipArea"], item.ConsequenceText), lines[1]);
            }
        }
        finally
        {
            LocalizationService.Instance.Apply("en");
        }
    }
}
