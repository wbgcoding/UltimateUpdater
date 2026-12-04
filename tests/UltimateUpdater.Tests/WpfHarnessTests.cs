namespace UltimateUpdater.Tests;

/// <summary>Guards the state the test harness shares between tests.</summary>
[Collection("wpf")]
[Trait("Layer", "UI")]
public class WpfHarnessTests
{
    [Fact]
    public void A_main_view_model_does_not_read_state_an_earlier_one_saved()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (first, _, settings) = WindowLayoutTests.CreateMainViewModel("en");
            first.ShowIgnored = true;
            first.SortByCommand.Execute("size");
            settings.Flush();

            var (second, _, _) = WindowLayoutTests.CreateMainViewModel("en");

            Assert.False(second.ShowIgnored);
            Assert.NotEqual("size", second.SortColumn);
        });
    }
}
