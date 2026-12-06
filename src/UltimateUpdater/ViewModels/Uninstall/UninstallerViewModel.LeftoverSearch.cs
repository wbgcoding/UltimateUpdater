using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Uninstall;

namespace UltimateUpdater.ViewModels.Uninstall;

/// <summary>
/// "Find old program leftovers": looks for folders of programs that are long gone (no run needed) and offers them in the
/// progress window's leftover step, nothing ticked. Removal goes through the cleanup run of the leftover target.
/// </summary>
public sealed partial class UninstallerViewModel
{
    private const string SearchEntryKey = "leftover-search";

    /// <summary>The search for the folders. Replaced by tests; the default is the cleanup's own discovery.</summary>
    public Func<DateTimeOffset, CancellationToken, IReadOnlyList<LeftoverCandidate>> LeftoverDiscovery { get; set; } =
        AppDataLeftoverDiscovery.DiscoverCandidates;

    /// <summary>True while the leftover step shows a search's result instead of the leftovers of a run.</summary>
    [ObservableProperty]
    private bool isLeftoverSearch;

    /// <summary>When the running search started, and when it ended (null while it runs): the progress window shows the time between.</summary>
    internal DateTime? SearchStartedAt { get; private set; }

    internal DateTime? SearchEndedAt { get; private set; }

    public bool CanSearchLeftovers => !IsBusy && !HasLeftovers;

    [RelayCommand(CanExecute = nameof(CanSearchLeftovers))]
    private Task SearchLeftovers()
    {
        if (!CanSearchLeftovers)
            return Task.CompletedTask;

        return LeftoverTask = SearchLeftoversAsync();
    }

    private async Task SearchLeftoversAsync()
    {
        ClearLeftovers();
        IsLeftoverSearch = true;
        SearchStartedAt = DateTime.UtcNow;
        SearchEndedAt = null;
        StartProgress([]);
        IsScanningLeftovers = true;
        UpdateLeftoverState();
        try
        {
            SetLeftovers(await DiscoverOldProgramFoldersAsync());
        }
        catch (Exception ex)
        {
            _logging.Warn($"Leftover search failed: {ex.Message}");
            SetLeftovers([]);
        }
        finally
        {
            SearchEndedAt = DateTime.UtcNow;
            IsScanningLeftovers = false;
            UpdateLeftoverState();
        }
    }

    /// <summary>The found folders as one list, biggest first; never ticked, because none of them is proven to be a leftover.</summary>
    private async Task<IReadOnlyList<UninstallLeftoverGroup>> DiscoverOldProgramFoldersAsync()
    {
        var discovery = LeftoverDiscovery;
        var found = await Task.Run(() => discovery(DateTimeOffset.UtcNow, CancellationToken.None));
        if (found.Count == 0)
            return [];

        var entry = new InstalledProgramEntry { Key = SearchEntryKey, Name = Loc["UninstallerSearchGroup"] };
        return
        [
            new UninstallLeftoverGroup(entry,
            [
                .. found.OrderByDescending(candidate => candidate.SizeBytes).Select(candidate => new LeftoverItem(
                    LeftoverKind.Folder, LeftoverLane.User, candidate.Path, candidate.DisplayName, Preselected: false, candidate.SizeBytes, Reason: LeftoverReason.Other)),
            ]),
        ];
    }
}
