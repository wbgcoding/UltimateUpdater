using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>The unattended Disk Cleanup run processes every handler that carries our flag, so the flag must
/// exist on the allow-list alone. Pure over the registry facts: nothing here touches HKLM.</summary>
public class DiskCleanupProfileTests
{
    private static readonly string[] Allowed = ["Temporary Files", "Thumbnail Cache"];

    private static CleanupTarget Row(string id) => CleanupCatalog.Build().Single(t => t.Id == id);

    [Fact]
    public void Writing_either_profile_first_clears_the_other_slots_flag_on_every_handler()
    {
        string[] handlers = ["Temporary Files", "Previous Installations", "Thumbnail Cache"];

        var cleared = new List<(int Slot, string Handler)>();
        Assert.Equal(0, CleanupService.ClearOtherSlotFlags(4712, handlers, (slot, handler) => { cleared.Add((slot, handler)); return true; }));
        Assert.Equal(handlers.Select(h => (4711, h)), cleared);

        cleared.Clear();
        Assert.Equal(0, CleanupService.ClearOtherSlotFlags(4711, handlers, (slot, handler) => { cleared.Add((slot, handler)); return true; }));
        Assert.Equal(handlers.Select(h => (4712, h)), cleared);
    }

    [Fact]
    public void A_stale_flag_that_cannot_be_cleared_is_counted_and_never_stops_the_others()
    {
        string[] handlers = ["A", "B", "C"];
        var tried = new List<string>();

        var failed = CleanupService.ClearOtherSlotFlags(4711, handlers, (_, handler) => { tried.Add(handler); return handler != "B"; });

        Assert.Equal(1, failed);
        Assert.Equal(handlers, tried);
    }

    [Fact]
    public void The_allow_list_cannot_be_changed_through_any_reference_to_it()
    {
        var list = CleanupService.SafeVolumeCaches;

        Assert.IsNotType<string[]>(list);
        Assert.Throws<NotSupportedException>(() => ((IList<string>)list)[0] = CleanupTarget.PreviousInstallationsHandler);
        Assert.DoesNotContain(CleanupTarget.PreviousInstallationsHandler, list, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void The_4711_profile_never_contains_previous_installations()
    {
        Assert.DoesNotContain(CleanupTarget.PreviousInstallationsHandler, CleanupService.SafeVolumeCaches, StringComparer.OrdinalIgnoreCase);

        var (number, handlers) = CleanupService.ProfileFor(Row("disk-cleanup"));
        Assert.Equal(4711, number);
        Assert.Equal(CleanupService.SafeVolumeCaches, handlers);
        Assert.DoesNotContain(CleanupTarget.PreviousInstallationsHandler, handlers, StringComparer.OrdinalIgnoreCase);

        // A handler list that merely mentions the handler (or names others next to it) never earns profile 4712.
        var mixed = new CleanupTarget("forged", "x", "y", CleanupKind.DiskCleanup, true, CleanupRiskLevel.Safe, "x", true)
        {
            DiskCleanupHandlers = ["Downloads Folder", CleanupTarget.PreviousInstallationsHandler],
        };
        Assert.False(mixed.RunsPreviousInstallations);
        Assert.Equal(4711, CleanupService.ProfileFor(mixed).Number);
        Assert.Equal(CleanupService.SafeVolumeCaches, CleanupService.ProfileFor(mixed).Handlers);

        // The catalogue's allow-list row hands the allow-list on, nothing else.
        Assert.Equal(CleanupService.SafeVolumeCaches, Row("disk-cleanup").DiskCleanupHandlers);
    }

    [Fact]
    public void A_run_with_a_component_cleanup_leaves_the_update_cleanup_handler_out_of_the_profile()
    {
        var plain = Row("disk-cleanup");
        Assert.Contains(CleanupService.UpdateCleanupHandler, CleanupService.ProfileFor(plain).Handlers);

        var skipping = plain with { SkipsUpdateCleanup = true };
        var (number, handlers) = CleanupService.ProfileFor(skipping);

        Assert.Equal(4711, number);
        Assert.DoesNotContain(CleanupService.UpdateCleanupHandler, handlers, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(CleanupService.SafeVolumeCaches.Count - 1, handlers.Count);
        Assert.All(handlers, h => Assert.Contains(h, CleanupService.SafeVolumeCaches));
    }

    [Fact]
    public void The_skip_flag_never_changes_the_previous_installations_profile()
    {
        var target = Row("windows-old") with { SkipsUpdateCleanup = true };

        var (number, handlers) = CleanupService.ProfileFor(target);

        Assert.Equal(4712, number);
        Assert.Equal([CleanupTarget.PreviousInstallationsHandler], handlers);
    }

    [Fact]
    public void The_worker_applies_the_skip_flag_to_disk_cleanup_targets_only_and_only_when_asked()
    {
        var diskCleanup = Row("disk-cleanup");
        var repair = CleanupCatalog.Build().First(t => t.Kind == CleanupKind.SystemRepair);
        IReadOnlyList<CleanupTarget> targets = [diskCleanup, repair];

        var skipped = CleanupWorker.WithRunFlags(targets, new CleanupCommand { SkipUpdateCleanup = true });
        Assert.True(skipped[0].SkipsUpdateCleanup);
        Assert.False(skipped[1].SkipsUpdateCleanup);

        var untouched = CleanupWorker.WithRunFlags(targets, new CleanupCommand());
        Assert.All(untouched, t => Assert.False(t.SkipsUpdateCleanup));
    }

    [Fact]
    public void The_4712_profile_contains_only_previous_installations()
    {
        var target = Row("windows-old");
        Assert.True(target.RunsPreviousInstallations);

        var (number, handlers) = CleanupService.ProfileFor(target);

        Assert.Equal(4712, number);
        Assert.Equal(CleanupService.SagesetNumberPreviousInstallations, number);
        Assert.Equal([CleanupTarget.PreviousInstallationsHandler], handlers);

        // Every other handler that carries the 4712 flag is cleared before the run; this handler keeps it.
        var cleared = new List<string>();
        var ok = CleanupService.ClearForeignHandlerFlags(
            [("Previous Installations", true), ("Temporary Files", true), ("Recycle Bin", true), ("Thumbnail Cache", false)],
            handlers, handler => { cleared.Add(handler); return true; }, out var failed);

        Assert.True(ok);
        Assert.Null(failed);
        Assert.Equal(["Temporary Files", "Recycle Bin"], cleared);
    }

    [Fact]
    public void The_previous_windows_row_is_red_off_by_default_and_admin_only()
    {
        var target = Row("windows-old");

        Assert.Equal(CleanupKind.DiskCleanup, target.Kind);
        Assert.False(target.DefaultEnabled);
        Assert.Equal(CleanupRiskLevel.Risky, target.RiskLevel);
        Assert.True(target.NeedsElevation);
        Assert.Equal(CleanupGroupKey.WindowsMaintenance, CleanupGroups.For(target));
        Assert.False(Row("disk-cleanup").RunsPreviousInstallations);
    }

    [Fact]
    public void A_foreign_handler_carrying_the_flag_is_cleared()
    {
        var cleared = new List<string>();

        var ok = CleanupService.ClearForeignHandlerFlags(
            [("Temporary Files", true), ("DownloadsFolder", true), ("Recycle Bin", false)],
            Allowed, handler => { cleared.Add(handler); return true; }, out var failed);

        Assert.True(ok);
        Assert.Null(failed);
        Assert.Equal(["DownloadsFolder"], cleared);
    }

    [Fact]
    public void A_foreign_flag_that_cannot_be_cleared_fails_the_profile_and_names_the_handler()
    {
        var ok = CleanupService.ClearForeignHandlerFlags(
            [("DownloadsFolder", true)], Allowed, _ => false, out var failed);

        Assert.False(ok);
        Assert.Equal("DownloadsFolder", failed);
    }

    [Fact]
    public void Allowed_handlers_keep_their_flag_whatever_the_casing()
    {
        var ok = CleanupService.ClearForeignHandlerFlags(
            [("temporary files", true)], Allowed, _ => throw new InvalidOperationException("must not be touched"), out _);

        Assert.True(ok);
    }
}

/// <summary>The machine-wide profile must not outlive the run, whichever way the run ends.</summary>
public class DiskCleanupProfileLifetimeTests
{
    private static readonly CleanupOutcome Done = new(0, 0, 0);

    [Fact]
    public async Task The_profile_is_removed_after_a_normal_run()
    {
        var removed = 0;

        var outcome = await CleanupService.RunUnderSagesetProfileAsync(() => true, () => removed++, () => Task.FromResult(Done));

        Assert.NotNull(outcome);
        Assert.Equal(1, removed);
    }

    [Fact]
    public async Task The_profile_is_removed_after_a_stop_or_timeout_outcome()
    {
        var removed = 0;

        var outcome = await CleanupService.RunUnderSagesetProfileAsync(
            () => true, () => removed++, () => Task.FromResult(new CleanupOutcome(0, 0, 0, WasStopped: true)));

        Assert.True(outcome!.Value.WasStopped);
        Assert.Equal(1, removed);
    }

    [Fact]
    public async Task The_profile_is_removed_when_the_run_throws()
    {
        var removed = 0;

        await Assert.ThrowsAsync<InvalidOperationException>(() => CleanupService.RunUnderSagesetProfileAsync(
            () => true, () => removed++, () => throw new InvalidOperationException("cleanmgr could not start")));

        Assert.Equal(1, removed);
    }

    [Trait("Layer", "Integration")]
    [Fact]
    public async Task A_profile_that_could_not_be_written_skips_the_run_and_still_clears_what_was_set()
    {
        var removed = 0;
        var ran = false;

        var outcome = await CleanupService.RunUnderSagesetProfileAsync(
            () => false, () => removed++, () => { ran = true; return Task.FromResult(Done); });

        Assert.Null(outcome);
        Assert.False(ran);
        Assert.Equal(1, removed);
    }
}

/// <summary>The time limit on Disk Cleanup is a failure of its own, not the user's Stop.</summary>
public class DiskCleanupTimeLimitTests
{
    private static System.Diagnostics.Process StartNeverEndingProcess() =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = "ping.exe",
            Arguments = "-n 120 127.0.0.1",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
        })!;

    [Fact]
    public async Task Running_past_the_limit_is_a_timeout_not_a_stop()
    {
        using var process = StartNeverEndingProcess();
        try
        {
            var service = new CleanupService(new LoggingService());

            var outcome = await service.WaitForDiskCleanupAsync(process, TimeSpan.FromMilliseconds(300), CancellationToken.None);

            Assert.NotNull(outcome);
            Assert.False(outcome.Value.WasStopped);
            Assert.True(outcome.Value.TimedOut);
            Assert.True(process.WaitForExit(5000));
        }
        finally
        {
            try { process.Kill(); } catch { }
        }
    }

    [Fact]
    public async Task The_users_stop_is_still_a_stop()
    {
        using var process = StartNeverEndingProcess();
        try
        {
            var service = new CleanupService(new LoggingService());
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

            var outcome = await service.WaitForDiskCleanupAsync(process, TimeSpan.FromMinutes(5), cts.Token);

            Assert.NotNull(outcome);
            Assert.True(outcome.Value.WasStopped);
            Assert.False(outcome.Value.TimedOut);
        }
        finally
        {
            try { process.Kill(); } catch { }
        }
    }

    [Fact]
    public void The_limit_is_thirty_minutes() =>
        Assert.Equal(TimeSpan.FromMinutes(30), CleanupService.DiskCleanupLimit);

    [Fact]
    public void A_timeout_travels_over_the_pipe_result()
    {
        var message = new CleanupWorkerMessage { Type = "result", Id = "disk-cleanup", TimedOut = true };

        var (state, _) = CleanupViewModel.ApplySingleTargetMessage(
            CleanupViewModel.SingleTargetCleanupState.Initial, message);

        Assert.True(state.Outcome!.Value.TimedOut);
        Assert.False(state.Outcome.Value.WasStopped);
    }
}
