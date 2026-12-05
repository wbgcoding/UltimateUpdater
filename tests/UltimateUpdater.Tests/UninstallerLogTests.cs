using UltimateUpdater.Services.Uninstall;
using UltimateUpdater.ViewModels.Uninstall;
using static UltimateUpdater.Tests.UninstallerViewModelTests;

namespace UltimateUpdater.Tests;

/// <summary>What an uninstall run writes to the activity log: one start line and one end line per program, and one line for the leftover removal.</summary>
[Collection("UiLanguage")]
public class UninstallerLogTests
{
    private static async Task<(UninstallerViewModel ViewModel, FakeBackend Backend, List<string> Lines)> LoadedWithLogAsync(params UninstallListing[] listings)
    {
        LocalizationService.Instance.Apply("en");
        var lines = new List<string>();
        var backend = new FakeBackend(listings);
        var viewModel = new UninstallerViewModel(backend, new LoggingService(line => { lock (lines) lines.Add(line); }));
        await viewModel.LoadAsync();
        return (viewModel, backend, lines);
    }

    private static List<string> Uninst(List<string> lines)
    {
        lock (lines)
            return [.. lines.Where(line => line.Contains(" uninst "))];
    }

    private static async Task RunAllAsync(UninstallerViewModel vm)
    {
        vm.Confirm = _ => true;
        vm.SelectAllCommand.Execute(null);
        await vm.UninstallSelectedCommand.ExecuteAsync(null);
    }

    [Fact]
    public async Task A_removed_program_logs_its_start_and_its_end_with_the_time_it_took()
    {
        var (vm, _, lines) = await LoadedWithLogAsync(Listing("Good"));

        await RunAllAsync(vm);

        var log = Uninst(lines);
        Assert.Equal(2, log.Count);
        Assert.Contains("I uninst start program:Good admin", log[0]);
        Assert.Matches(@"I uninst ok Good \d+(\.\d+)?s$", log[1]);
    }

    [Fact]
    public async Task A_failed_program_logs_the_reason_and_the_exit_code_as_a_warning()
    {
        var (vm, backend, lines) = await LoadedWithLogAsync(Listing("Bad"));
        backend.Handler = (_, _) => Task.FromResult(new UninstallExecutionResult(1603));
        backend.Gone = _ => false;

        await RunAllAsync(vm);

        var log = Uninst(lines);
        Assert.Equal(2, log.Count);
        Assert.Contains("I uninst start program:Bad", log[0]);
        Assert.Contains("W uninst fail Bad ", log[1]);
        Assert.EndsWith("(exit code 1603)", log[1]);
    }

    [Fact]
    public async Task A_program_that_needs_a_restart_logs_that_instead_of_a_success()
    {
        var (vm, backend, lines) = await LoadedWithLogAsync(Listing("Reboot"));
        backend.Handler = (_, _) => Task.FromResult(new UninstallExecutionResult(3010));

        await RunAllAsync(vm);

        var log = Uninst(lines);
        Assert.Equal(2, log.Count);
        Assert.Contains("I uninst restart Reboot", log[1]);
        Assert.DoesNotContain(log, line => line.Contains(" uninst ok "));
    }

    [Fact]
    public async Task The_leftover_removal_logs_how_many_items_went_and_how_much_room_it_gave_back()
    {
        var (vm, backend, lines) = await LoadedWithLogAsync(Listing("A"));
        backend.Leftovers = UninstallerLeftoversTests.TwoItemsFor("A");
        backend.RemoveLeftovers = groups => Task.FromResult(new UninstallLeftoverResult(2, 0, 3L * 1024 * 1024));
        await RunAllAsync(vm);

        await vm.RemoveLeftoversCommand.ExecuteAsync(null);

        var log = Uninst(lines);
        Assert.Contains("I uninst leftovers A removed 2 freed 3.0 MB", log[^1]);
    }
}
