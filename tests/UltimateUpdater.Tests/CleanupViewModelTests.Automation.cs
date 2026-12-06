namespace UltimateUpdater.Tests;

public partial class CleanupViewModelTests
{
    [Fact]
    public void OpenAutomation_calls_the_injected_action_once()
    {
        var viewModel = Create(CreateSettings());
        var calls = 0;

        Assert.False(viewModel.CanOpenAutomation);
        viewModel.OpenAutomationCommand.Execute(null);
        Assert.Equal(0, calls);

        viewModel.OpenAutoCleanupSettings = () => calls++;
        Assert.True(viewModel.CanOpenAutomation);
        viewModel.OpenAutomationCommand.Execute(null);

        Assert.Equal(1, calls);
    }
}
