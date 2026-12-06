using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>Row-level state of a cleanup card.</summary>
[Collection("UiLanguage")]
[Trait("Layer", "UI")]
public class CleanupItemViewModelTests
{
    [Fact]
    public void Consequence_line_shows_only_for_ticked_non_safe_rows()
    {
        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply("en");
            var targets = CleanupCatalog.Build();
            var safe = new CleanupItemViewModel(targets.First(t => t.RiskLevel == CleanupRiskLevel.Safe), () => { });
            var considered = new CleanupItemViewModel(
                targets.First(t => t.RiskLevel == CleanupRiskLevel.Considered && !string.IsNullOrWhiteSpace(LocalizationService.Instance[t.ConsequenceKey])),
                () => { });
            var risky = new CleanupItemViewModel(
                targets.First(t => t.RiskLevel == CleanupRiskLevel.Risky && !string.IsNullOrWhiteSpace(LocalizationService.Instance[t.ConsequenceKey])),
                () => { });

            foreach (var item in new[] { safe, considered, risky })
                item.IsSelected = false;

            Assert.False(safe.ShowsConsequenceLine);
            Assert.False(considered.ShowsConsequenceLine);
            Assert.False(risky.ShowsConsequenceLine);

            var raised = new List<string?>();
            considered.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

            safe.IsSelected = true;
            considered.IsSelected = true;
            risky.IsSelected = true;

            Assert.False(safe.ShowsConsequenceLine);
            Assert.True(considered.ShowsConsequenceLine);
            Assert.True(risky.ShowsConsequenceLine);
            Assert.Contains(nameof(CleanupItemViewModel.ShowsConsequenceLine), raised);

            considered.IsSelected = false;
            Assert.False(considered.ShowsConsequenceLine);
        });
    }
}
