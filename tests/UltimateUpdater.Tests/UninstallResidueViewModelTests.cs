using UltimateUpdater.Services.Startup;
using UltimateUpdater.Services.Uninstall;
using UltimateUpdater.ViewModels.Uninstall;

namespace UltimateUpdater.Tests;

/// <summary>The "Still registered after removal" lines of the leftover step: shown under the program, display only, the button leads to the Startup window.</summary>
[Collection("UiLanguage")]
public class UninstallResidueViewModelTests
{
    private static UninstallResidue Item(InstalledProgramEntry entry, UninstallResidueKind kind, string name, bool enabled = true) =>
        new(entry, kind, name, $@"C:\Apps\{entry.Name}\{name}.exe", enabled);

    private static async Task RunAsync(UninstallerViewModel vm)
    {
        vm.SelectAllCommand.Execute(null);
        vm.Confirm = _ => true;
        await vm.UninstallSelectedCommand.ExecuteAsync(null);
        if (vm.LeftoverTask is { } task)
            await task;
    }

    [Fact]
    public async Task Residue_shows_under_the_program_next_to_its_leftovers()
    {
        var (vm, backend) = await UninstallerViewModelTests.LoadedAsync(UninstallerViewModelTests.Listing("Foo"));
        backend.Leftovers = UninstallerLeftoversTests.TwoItemsFor("Foo");
        backend.Residue = removed =>
        [
            Item(removed[0], UninstallResidueKind.Service, "FooSvc"),
            Item(removed[0], UninstallResidueKind.Autostart, "FooTray", enabled: false),
        ];

        await RunAsync(vm);

        var group = Assert.Single(vm.LeftoverGroups);
        Assert.Equal(2, group.Items.Count);
        Assert.Equal(2, group.Residue.Count);
        Assert.True(group.HasResidue);
        Assert.Equal(["FooSvc", "FooTray"], group.Residue.Select(row => row.Name));
        Assert.Equal(["active", "off"], group.Residue.Select(row => row.StateText));
    }

    [Fact]
    public async Task Adding_residue_after_the_group_is_shown_raises_a_change_for_HasResidue()
    {
        var (vm, _) = await UninstallerViewModelTests.LoadedAsync(UninstallerViewModelTests.Listing("Foo"));
        var entry = Assert.Single(vm.AllRows).Entry;
        var group = new UninstallLeftoverGroupViewModel(entry, []);
        var raised = new List<string?>();
        group.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        Assert.False(group.HasResidue);

        group.Residue.Add(new UninstallResidueRowViewModel(Item(entry, UninstallResidueKind.Service, "FooSvc"), null));

        Assert.True(group.HasResidue);
        Assert.Contains(nameof(UninstallLeftoverGroupViewModel.HasResidue), raised);
    }

    [Fact]
    public async Task A_program_with_residue_but_no_leftover_gets_a_group_that_removes_nothing()
    {
        var (vm, backend) = await UninstallerViewModelTests.LoadedAsync(UninstallerViewModelTests.Listing("Foo"));
        backend.Residue = removed => [Item(removed[0], UninstallResidueKind.Task, "FooTask")];

        await RunAsync(vm);

        var group = Assert.Single(vm.LeftoverGroups);
        Assert.Empty(group.Items);
        Assert.Single(group.Residue);
        Assert.True(vm.HasLeftovers);
        Assert.False(vm.CanRemoveLeftovers);
        Assert.Empty(backend.RemovedGroups);
    }

    [Fact]
    public async Task Without_residue_no_group_appears()
    {
        var (vm, _) = await UninstallerViewModelTests.LoadedAsync(UninstallerViewModelTests.Listing("Foo"));

        await RunAsync(vm);

        Assert.Empty(vm.LeftoverGroups);
        Assert.False(vm.HasLeftovers);
    }

    [Fact]
    public async Task The_button_asks_the_owner_to_open_the_startup_window_on_that_entry()
    {
        var (vm, backend) = await UninstallerViewModelTests.LoadedAsync(UninstallerViewModelTests.Listing("Foo"));
        var asked = new List<(StartupKind Kind, string Name)>();
        vm.StartupRequested = (kind, name) => asked.Add((kind, name));
        backend.Residue = removed =>
        [
            Item(removed[0], UninstallResidueKind.Service, "FooSvc"),
            Item(removed[0], UninstallResidueKind.Task, "FooTask"),
            Item(removed[0], UninstallResidueKind.Autostart, "FooTray"),
        ];

        await RunAsync(vm);

        foreach (var row in vm.LeftoverGroups.Single().Residue)
        {
            Assert.True(row.CanOpenStartup);
            row.OpenStartupCommand.Execute(null);
        }

        Assert.Equal(
            [(StartupKind.Service, "FooSvc"), (StartupKind.Task, "FooTask"), (StartupKind.App, "FooTray")], asked);
    }

    [Fact]
    public async Task Without_an_owner_callback_the_button_is_hidden()
    {
        var (vm, backend) = await UninstallerViewModelTests.LoadedAsync(UninstallerViewModelTests.Listing("Foo"));
        backend.Residue = removed => [Item(removed[0], UninstallResidueKind.Service, "FooSvc")];

        await RunAsync(vm);

        var row = vm.LeftoverGroups.Single().Residue.Single();
        Assert.False(row.CanOpenStartup);
        row.OpenStartupCommand.Execute(null);
    }

    [Fact]
    public async Task A_failing_residue_check_costs_neither_the_run_nor_the_leftovers()
    {
        var (vm, backend) = await UninstallerViewModelTests.LoadedAsync(UninstallerViewModelTests.Listing("Foo"));
        backend.Leftovers = UninstallerLeftoversTests.TwoItemsFor("Foo");
        backend.Residue = _ => throw new InvalidOperationException("scheduler unreadable");

        await RunAsync(vm);

        var group = Assert.Single(vm.LeftoverGroups);
        Assert.Equal(2, group.Items.Count);
        Assert.Empty(group.Residue);
        Assert.False(vm.LeftoversFailed);
    }

    [Fact]
    public async Task Residue_stays_listed_after_the_leftovers_were_removed()
    {
        var (vm, backend) = await UninstallerViewModelTests.LoadedAsync(UninstallerViewModelTests.Listing("Foo"));
        var leftoversGone = false;
        backend.Leftovers = removed => leftoversGone ? [] : UninstallerLeftoversTests.TwoItemsFor("Foo")(removed);
        backend.Residue = removed => [Item(removed[0], UninstallResidueKind.Autostart, "FooTray")];
        await RunAsync(vm);

        leftoversGone = true;
        await vm.RemoveLeftoversCommand.ExecuteAsync(null);

        var group = Assert.Single(vm.LeftoverGroups);
        Assert.Empty(group.Items);
        Assert.Single(group.Residue);
    }

    [Fact]
    public async Task A_new_run_forgets_the_residue_of_the_last_one()
    {
        var (vm, backend) = await UninstallerViewModelTests.LoadedAsync(
            UninstallerViewModelTests.Listing("Foo"), UninstallerViewModelTests.Listing("Bar"));
        backend.Residue = removed => [.. removed.Where(entry => entry.Name == "Foo").Select(entry => Item(entry, UninstallResidueKind.Service, "FooSvc"))];
        vm.AllRows.Single(row => row.Name == "Foo").IsSelected = true;
        vm.Confirm = _ => true;
        await vm.UninstallSelectedCommand.ExecuteAsync(null);
        Assert.Single(vm.LeftoverGroups);
        vm.KeepLeftoversCommand.Execute(null);

        vm.ClearSelectionCommand.Execute(null);
        vm.AllRows.Single(row => row.Name == "Bar").IsSelected = true;
        await vm.UninstallSelectedCommand.ExecuteAsync(null);
        if (vm.LeftoverTask is { } task)
            await task;

        Assert.Empty(vm.LeftoverGroups);
    }

    [Fact]
    public void The_texts_follow_the_language()
    {
        var entry = UninstallerViewModelTests.Listing("Foo").Entry;
        var row = new UninstallResidueRowViewModel(Item(entry, UninstallResidueKind.Task, "FooTask", enabled: false), null);

        LocalizationService.Instance.Apply("en");
        Assert.Equal("Scheduled task", row.KindText);
        Assert.Equal("off", row.StateText);
        LocalizationService.Instance.Apply("de");
        row.RefreshText();
        Assert.Equal("Geplante Aufgabe", row.KindText);
        Assert.Equal("aus", row.StateText);
        LocalizationService.Instance.Apply("en");
    }
}
