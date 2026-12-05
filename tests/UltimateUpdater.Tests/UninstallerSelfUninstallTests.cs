using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Uninstall;
using UltimateUpdater.ViewModels.Uninstall;

namespace UltimateUpdater.Tests;

/// <summary>The app removing itself from the uninstaller: its row, its place after the other rows, and every reason it refuses to start.</summary>
[Collection("UiLanguage")]
public class UninstallerSelfUninstallTests
{
    private const string OwnUninstaller = @"C:\Program Files\Ultimate Updater\unins000.exe";

    private static UninstallListing OwnListing() =>
        new(
            new InstalledProgramEntry
            {
                Key = $@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{UninstallRiskClassifier.OwnUninstallKeyName}",
                Kind = UninstallEntryKind.Program,
                Name = "Ultimate Updater",
                Publisher = "BGCoding",
                Version = "1.0",
            },
            new UninstallPlan { Method = UninstallMethod.SelfUninstall, Executable = OwnUninstaller, Elevated = false },
            new UninstallRisk(CleanupRiskLevel.Considered, UninstallRiskReason.Own, true));

    private sealed class Hooks
    {
        public List<string> Launched { get; } = [];

        public List<string> Notices { get; } = [];

        public int Confirms { get; set; }

        public bool Accept { get; set; } = true;

        public bool Launches { get; set; } = true;

        /// <summary>What the runner started before the own removal did, in order; "own" marks the own launch.</summary>
        public List<string> Order { get; } = [];
    }

    private static async Task<(UninstallerViewModel Vm, UninstallerViewModelTests.FakeBackend Backend, Hooks Hooks)> SetUpAsync(params UninstallListing[] listings)
    {
        var (vm, backend) = await UninstallerViewModelTests.LoadedAsync(listings);
        var hooks = new Hooks();
        backend.Handler = (entry, _) =>
        {
            hooks.Order.Add(entry.Name);
            return Task.FromResult(new UninstallExecutionResult(0));
        };
        vm.Confirm = _ => true;
        vm.IsUnattendedSession = () => false;
        vm.ConfirmSelfUninstall = () =>
        {
            hooks.Confirms++;
            return hooks.Accept;
        };
        vm.NotifySelfUninstall = hooks.Notices.Add;
        vm.LaunchSelfUninstaller = path =>
        {
            hooks.Launched.Add(path);
            hooks.Order.Add("own");
            return hooks.Launches;
        };
        return (vm, backend, hooks);
    }

    private static UninstallRowViewModel Row(UninstallerViewModel vm, string name) => vm.AllRows.Single(row => row.Name == name);

    [Fact]
    public async Task The_own_row_can_be_ticked_and_says_what_will_happen()
    {
        var (vm, _, _) = await SetUpAsync(OwnListing());
        var own = Row(vm, "Ultimate Updater");

        Assert.True(own.Selectable);
        Assert.True(own.IsOwn);
        own.IsSelected = true;

        Assert.Equal(1, vm.SelectedCount);
        Assert.Equal(LocalizationService.Instance["UninstallRiskOwn"], own.ReasonText);
    }

    [Fact]
    public async Task Select_all_and_the_header_box_leave_the_own_row_alone()
    {
        var (vm, _, _) = await SetUpAsync(UninstallerViewModelTests.Listing("Plain"), OwnListing());

        vm.SelectAllCommand.Execute(null);

        Assert.True(Row(vm, "Plain").IsSelected);
        Assert.False(Row(vm, "Ultimate Updater").IsSelected);
        Assert.Equal(1, vm.SelectedCount);
    }

    [Fact]
    public async Task The_header_box_is_idle_when_the_own_row_is_the_only_one()
    {
        var (vm, _, _) = await SetUpAsync(OwnListing());

        Assert.False(vm.CanUseHeaderCheck);
    }

    [Fact]
    public async Task The_own_removal_runs_after_the_other_rows_and_skips_the_leftover_step()
    {
        var (vm, backend, hooks) = await SetUpAsync(UninstallerViewModelTests.Listing("A"), UninstallerViewModelTests.Listing("B"), OwnListing());
        backend.Leftovers = UninstallerLeftoversTests.TwoItemsFor("A", "B");
        vm.SelectAllCommand.Execute(null);
        Row(vm, "Ultimate Updater").IsSelected = true;

        await vm.UninstallSelectedCommand.ExecuteAsync(null);

        Assert.Equal(["A", "B", "own"], hooks.Order);
        Assert.Equal([OwnUninstaller], hooks.Launched);
        Assert.Equal(1, hooks.Confirms);
        Assert.Equal(0, backend.ScanCalls);
        Assert.DoesNotContain("Ultimate Updater", backend.Started);
    }

    [Fact]
    public async Task The_runner_never_receives_the_own_row()
    {
        var (vm, backend, hooks) = await SetUpAsync(UninstallerViewModelTests.Listing("A"), OwnListing());
        vm.SelectAllCommand.Execute(null);
        Row(vm, "Ultimate Updater").IsSelected = true;

        await vm.UninstallSelectedCommand.ExecuteAsync(null);

        Assert.DoesNotContain("Ultimate Updater", backend.Started);
        Assert.Equal(["A", "own"], hooks.Order);
    }

    [Fact]
    public async Task Only_the_own_row_ticked_starts_without_a_run_and_without_the_list_confirm()
    {
        var (vm, backend, hooks) = await SetUpAsync(UninstallerViewModelTests.Listing("A"), OwnListing());
        var listConfirms = 0;
        vm.Confirm = _ =>
        {
            listConfirms++;
            return true;
        };
        Row(vm, "Ultimate Updater").IsSelected = true;

        await vm.UninstallSelectedCommand.ExecuteAsync(null);

        Assert.Equal(0, listConfirms);
        Assert.Equal(["own"], hooks.Order);
        Assert.Empty(backend.Started);
        Assert.Equal(1, hooks.Confirms);
    }

    [Fact]
    public async Task A_declined_confirm_starts_nothing_and_the_leftover_step_still_runs()
    {
        var (vm, backend, hooks) = await SetUpAsync(UninstallerViewModelTests.Listing("A"), OwnListing());
        backend.Leftovers = UninstallerLeftoversTests.TwoItemsFor("A");
        hooks.Accept = false;
        vm.SelectAllCommand.Execute(null);
        Row(vm, "Ultimate Updater").IsSelected = true;

        await vm.UninstallSelectedCommand.ExecuteAsync(null);

        Assert.Empty(hooks.Launched);
        Assert.Equal(1, backend.ScanCalls);
    }

    [Fact]
    public async Task Another_running_job_stops_the_own_removal_and_says_what_is_running()
    {
        var (vm, _, hooks) = await SetUpAsync(OwnListing());
        vm.SelfUninstallBlocker = () => "Wait for the cleanup.";
        Row(vm, "Ultimate Updater").IsSelected = true;

        await vm.UninstallSelectedCommand.ExecuteAsync(null);

        Assert.Empty(hooks.Launched);
        Assert.Equal(0, hooks.Confirms);
        Assert.Equal(["Wait for the cleanup."], hooks.Notices);
    }

    [Fact]
    public async Task An_unattended_session_refuses_the_own_removal()
    {
        var (vm, _, hooks) = await SetUpAsync(OwnListing());
        vm.IsUnattendedSession = () => true;
        Row(vm, "Ultimate Updater").IsSelected = true;

        await vm.UninstallSelectedCommand.ExecuteAsync(null);

        Assert.Empty(hooks.Launched);
        Assert.Equal(0, hooks.Confirms);
    }

    [Fact]
    public async Task A_launch_that_fails_says_so()
    {
        var (vm, _, hooks) = await SetUpAsync(OwnListing());
        hooks.Launches = false;
        Row(vm, "Ultimate Updater").IsSelected = true;

        await vm.UninstallSelectedCommand.ExecuteAsync(null);

        Assert.Equal([LocalizationService.Instance["UninstallSelfFailed"]], hooks.Notices);
    }

    [Fact]
    public async Task Work_that_starts_while_the_question_is_open_still_stops_the_own_removal()
    {
        var (vm, _, hooks) = await SetUpAsync(OwnListing());
        vm.SelfUninstallBlocker = () => hooks.Confirms > 0 ? "An install started." : null;
        Row(vm, "Ultimate Updater").IsSelected = true;

        await vm.UninstallSelectedCommand.ExecuteAsync(null);

        Assert.Equal(1, hooks.Confirms);
        Assert.Empty(hooks.Launched);
        Assert.Equal(["An install started."], hooks.Notices);
    }

    [Fact]
    public async Task Stop_during_the_last_removal_never_goes_on_to_the_own_removal()
    {
        var (vm, backend, hooks) = await SetUpAsync(UninstallerViewModelTests.Listing("A"), OwnListing());
        backend.Handler = (entry, _) =>
        {
            hooks.Order.Add(entry.Name);
            vm.StopCommand.Execute(null);
            return Task.FromResult(new UninstallExecutionResult(0));
        };
        vm.SelectAllCommand.Execute(null);
        Row(vm, "Ultimate Updater").IsSelected = true;

        await vm.UninstallSelectedCommand.ExecuteAsync(null);

        Assert.Equal(["A"], hooks.Order);
        Assert.Equal(0, hooks.Confirms);
        Assert.Empty(hooks.Launched);
    }
}
