using UltimateUpdater.Models;
using UltimateUpdater.Services.Cli;
using static UltimateUpdater.Tests.CliTestKit;

namespace UltimateUpdater.Tests;

/// <summary>The command line's <c>--install</c>: ids checked against a fresh scan first, then the window's own install queue, one run id for the whole call.</summary>
public sealed class CliInstallTests : IDisposable
{
    private readonly CliTestKit _kit = new();

    public void Dispose() => _kit.Dispose();

    private static FakeSource Npm(params UpdateItem[] items) => new("npm", items);

    [Fact]
    public async Task Unknown_id_installs_nothing()
    {
        var npm = Npm(Item("npm", "a", "a"), Item("npm", "b", "b"));
        var runner = _kit.Runner([npm], withQueue: true);

        var code = await _kit.RunAsync(runner, "--install", "npm:a", "npm:nope");

        Assert.Equal(CliRunner.ExitUsage, code);
        Assert.Equal(["unknown id: npm:nope"], _kit.Output.Errors);
        Assert.Empty(npm.Installed);
        Assert.Empty(_kit.History.Read());
        Assert.Empty(_kit.Output.Lines);
    }

    [Theory]
    [InlineData("all")]
    [InlineData("npm:a")]
    public async Task Every_source_failing_is_exit_1_not_zero_updated(string target)
    {
        var runner = _kit.Runner([new FakeSource("npm", scanFailure: "down"), new FakeSource("pip", scanFailure: "down")], withQueue: true);

        var code = await _kit.RunAsync(runner, "--install", target);

        Assert.Equal(CliRunner.ExitFailed, code);
        Assert.Contains("every source failed to scan, nothing was installed", _kit.Output.Errors);
        Assert.DoesNotContain(_kit.Output.Lines, l => l.Contains("updated", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_named_id_of_a_failed_source_is_exit_1_not_unknown()
    {
        var pip = new FakeSource("pip", scanFailure: "broken");
        var npm = Npm(Item("npm", "a", "a"));
        var runner = _kit.Runner([npm, pip], withQueue: true);

        var code = await _kit.RunAsync(runner, "--install", "npm:a", "pip:requests");

        Assert.Equal(CliRunner.ExitFailed, code);
        Assert.Contains("cannot check id pip:requests: its source failed to scan", _kit.Output.Errors);
        Assert.DoesNotContain(_kit.Output.Errors, e => e.StartsWith("unknown id", StringComparison.Ordinal));
        Assert.Empty(npm.Installed);
    }

    [Fact]
    public async Task A_really_unknown_id_stays_exit_2_even_when_another_source_failed()
    {
        var runner = _kit.Runner([Npm(Item("npm", "a", "a")), new FakeSource("pip", scanFailure: "broken")], withQueue: true);

        var code = await _kit.RunAsync(runner, "--install", "pip:requests", "npm:typo");

        Assert.Equal(CliRunner.ExitUsage, code);
        Assert.Contains("unknown id: npm:typo", _kit.Output.Errors);
    }

    [Fact]
    public async Task One_failed_source_does_not_stop_all_from_installing_the_rest()
    {
        var npm = Npm(Item("npm", "a", "a", "1.0", "1.1"));
        var runner = _kit.Runner([npm, new FakeSource("pip", scanFailure: "broken")], withQueue: true);

        var code = await _kit.RunAsync(runner, "--install", "all");

        Assert.Equal(CliRunner.ExitDone, code);
        Assert.Equal(["a"], npm.Installed);
    }

    [Fact]
    public async Task A_named_id_installs_and_reports_the_new_version()
    {
        var npm = Npm(Item("npm", "a", "a", "1.0", "1.2"), Item("npm", "b", "b"));
        var runner = _kit.Runner([npm], withQueue: true);

        var code = await _kit.RunAsync(runner, "--install", "npm:a");

        Assert.Equal(CliRunner.ExitDone, code);
        Assert.Equal(["a"], npm.Installed);
        Assert.Equal(["ok npm:a 1.2", "1 updated, 0 failed"], _kit.Output.Lines);
    }

    [Fact]
    public async Task All_skips_ignored_major_and_held_back()
    {
        _kit.Settings.Current.Install.HoldBackDays = 7;
        _kit.Settings.Current.Excludes.Add("npm:ignored");
        _kit.Settings.Current.Snoozed["npm:snoozed"] = DateTimeOffset.UtcNow.AddDays(2);
        var now = DateTimeOffset.UtcNow;
        var npm = Npm(
            Item("npm", "plain", "plain", "1.0", "1.1"),
            Item("npm", "ignored", "ignored", "1.0", "1.1"),
            Item("npm", "snoozed", "snoozed", "1.0", "1.1"),
            Item("npm", "major", "major", "1.0", "2.0"),
            Item("npm", "fresh", "fresh", "1.0", "1.1", published: now.AddHours(-3)));
        var runner = _kit.Runner([npm], withQueue: true);

        var code = await _kit.RunAsync(runner, "--install", "all");

        Assert.Equal(CliRunner.ExitDone, code);
        Assert.Equal(["plain"], npm.Installed);
        Assert.Equal("1 updated, 0 failed", _kit.Output.Lines[^1]);
    }

    [Fact]
    public async Task Include_major_adds_major()
    {
        var npm = Npm(Item("npm", "plain", "plain", "1.0", "1.1"), Item("npm", "major", "major", "1.0", "2.0"));
        var runner = _kit.Runner([npm], withQueue: true);

        var code = await _kit.RunAsync(runner, "--install", "all", "--include-major");

        Assert.Equal(CliRunner.ExitDone, code);
        Assert.Equal(["major", "plain"], npm.Installed.Order().ToArray());
        Assert.Equal("2 updated, 0 failed", _kit.Output.Lines[^1]);
    }

    [Fact]
    public async Task Open_yourself_rows_are_skipped_not_failed()
    {
        var steam = new FakeSource("steam", [Item("steam", "440", "Team Fortress", tier: SourceTier.C, openTarget: "steam://nav/games")]);
        var npm = Npm(Item("npm", "a", "a"));
        var runner = _kit.Runner([steam, npm], withQueue: true);

        var code = await _kit.RunAsync(runner, "--install", "steam:440", "npm:a");

        Assert.Equal(CliRunner.ExitSkipped, code);
        Assert.Empty(steam.Installed);
        Assert.Contains(_kit.Output.Lines, l => l.StartsWith("skipped steam:440: opens in ", StringComparison.Ordinal));
        Assert.Contains("ok npm:a 2.0", _kit.Output.Lines);
        Assert.Equal("1 updated, 0 failed", _kit.Output.Lines[^1]);
    }

    [Fact]
    public async Task One_failure_gives_exit_1()
    {
        var npm = Npm(Item("npm", "good", "good"), Item("npm", "bad", "bad"));
        npm.FailInstall.Add("bad");
        var runner = _kit.Runner([npm], withQueue: true);

        var code = await _kit.RunAsync(runner, "--install", "npm:good", "npm:bad");

        Assert.Equal(CliRunner.ExitFailed, code);
        Assert.Contains("ok npm:good 2.0", _kit.Output.Lines);
        Assert.Contains(_kit.Output.Lines, l => l.StartsWith("failed npm:bad: ", StringComparison.Ordinal));
        Assert.Equal("1 updated, 1 failed", _kit.Output.Lines[^1]);
    }

    [Fact]
    public async Task History_entries_share_one_run_id()
    {
        var npm = Npm(Item("npm", "a", "a"), Item("npm", "b", "b"), Item("npm", "c", "c"));
        npm.FailInstall.Add("c");
        var runner = _kit.Runner([npm], withQueue: true);

        await _kit.RunAsync(runner, "--install", "npm:a", "npm:b", "npm:c");

        var entries = _kit.History.Read();
        Assert.Equal(3, entries.Count);
        var runId = Assert.Single(entries.Select(e => e.RunId).Distinct());
        Assert.False(string.IsNullOrEmpty(runId));
    }

    [Fact]
    public async Task A_running_program_is_skipped_and_never_closed()
    {
        var npm = Npm(Item("npm", "Mozilla.Firefox", "Firefox"), Item("npm", "other", "other"));
        var runner = _kit.Runner([npm], withQueue: true, runningProcesses: () => ["firefox"]);

        var code = await _kit.RunAsync(runner, "--install", "npm:Mozilla.Firefox", "npm:other");

        Assert.Equal(CliRunner.ExitSkipped, code);
        Assert.Equal(["other"], npm.Installed);
        Assert.Contains(_kit.Output.Lines, l => l.StartsWith("skipped npm:Mozilla.Firefox: Firefox is running", StringComparison.Ordinal));
        var entry = Assert.Single(_kit.History.Read(), e => e.ItemId == "Mozilla.Firefox");
        Assert.False(entry.Success);
    }

    [Fact]
    public async Task A_running_program_under_all_is_not_a_named_skip()
    {
        var npm = Npm(Item("npm", "Mozilla.Firefox", "Firefox", "1.0", "1.1"), Item("npm", "other", "other", "1.0", "1.1"));
        var runner = _kit.Runner([npm], withQueue: true, runningProcesses: () => ["firefox"]);

        var code = await _kit.RunAsync(runner, "--install", "all");

        Assert.Equal(CliRunner.ExitDone, code);
        Assert.Equal(["other"], npm.Installed);
    }

    [Fact]
    public async Task A_running_program_alone_gives_exit_4_not_done()
    {
        var npm = Npm(Item("npm", "Mozilla.Firefox", "Firefox"));
        var runner = _kit.Runner([npm], withQueue: true, runningProcesses: () => ["firefox"]);

        var code = await _kit.RunAsync(runner, "--install", "npm:Mozilla.Firefox");

        Assert.Equal(CliRunner.ExitSkipped, code);
        Assert.Empty(npm.Installed);
    }

    private FakeSource NamedRuleItems()
    {
        _kit.Settings.Current.Install.HoldBackDays = 7;
        _kit.Settings.Current.Excludes.Add("npm:ignored");
        _kit.Settings.Current.Snoozed["npm:snoozed"] = DateTimeOffset.UtcNow.AddDays(2);
        return Npm(
            Item("npm", "plain", "plain", "1.0", "1.1"),
            Item("npm", "ignored", "ignored", "1.0", "1.1"),
            Item("npm", "snoozed", "snoozed", "1.0", "1.1"),
            Item("npm", "fresh", "fresh", "1.0", "1.1", published: DateTimeOffset.UtcNow.AddHours(-3)));
    }

    [Fact]
    public async Task A_named_ignored_snoozed_or_held_back_id_is_skipped_with_its_reason_and_gives_exit_4()
    {
        var npm = NamedRuleItems();
        var runner = _kit.Runner([npm], withQueue: true);

        var code = await _kit.RunAsync(runner, "--install", "npm:plain", "npm:ignored", "npm:snoozed", "npm:fresh");

        Assert.Equal(CliRunner.ExitSkipped, code);
        Assert.Equal(["plain"], npm.Installed);
        Assert.Contains(_kit.Output.Lines, l => l.StartsWith("skipped npm:ignored: it is on your ignore list", StringComparison.Ordinal));
        Assert.Contains(_kit.Output.Lines, l => l.StartsWith("skipped npm:snoozed: it is postponed", StringComparison.Ordinal));
        Assert.Contains(_kit.Output.Lines, l => l.StartsWith("skipped npm:fresh: it is held back", StringComparison.Ordinal));
        Assert.Equal("1 updated, 0 failed", _kit.Output.Lines[^1]);
    }

    [Fact]
    public async Task A_named_id_that_is_only_ignored_installs_nothing_and_is_not_done()
    {
        var npm = NamedRuleItems();
        var runner = _kit.Runner([npm], withQueue: true);

        var code = await _kit.RunAsync(runner, "--install", "npm:ignored");

        Assert.Equal(CliRunner.ExitSkipped, code);
        Assert.Empty(npm.Installed);
        Assert.Equal("0 updated, 0 failed", _kit.Output.Lines[^1]);
    }

    [Fact]
    public async Task Force_installs_the_named_ids_the_rules_would_leave_out()
    {
        var npm = NamedRuleItems();
        var runner = _kit.Runner([npm], withQueue: true);

        var code = await _kit.RunAsync(runner, "--install", "npm:ignored", "npm:snoozed", "npm:fresh", "--force");

        Assert.Equal(CliRunner.ExitDone, code);
        Assert.Equal(["fresh", "ignored", "snoozed"], npm.Installed.Order().ToArray());
        Assert.DoesNotContain(_kit.Output.Lines, l => l.StartsWith("skipped", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_failure_wins_over_a_skip_in_the_exit_code()
    {
        var npm = NamedRuleItems();
        npm.FailInstall.Add("plain");
        var runner = _kit.Runner([npm], withQueue: true);

        var code = await _kit.RunAsync(runner, "--install", "npm:plain", "npm:ignored");

        Assert.Equal(CliRunner.ExitFailed, code);
    }

    [Fact]
    public async Task A_named_open_in_launcher_row_is_exit_4_while_all_stays_0()
    {
        var steam = new FakeSource("steam", [Item("steam", "730", "Game", tier: SourceTier.C, openTarget: "steam://nav/games")]);

        var named = await _kit.RunAsync(_kit.Runner([steam], withQueue: true), "--install", "steam:730");
        var all = await _kit.RunAsync(_kit.Runner([steam], withQueue: true), "--install", "all");

        Assert.Equal(CliRunner.ExitSkipped, named);
        Assert.Equal(CliRunner.ExitDone, all);
        Assert.Empty(steam.Installed);
    }

    [Fact]
    public async Task A_named_row_the_queue_finds_not_applicable_is_exit_4_while_all_stays_0()
    {
        var npm = Npm(Item("npm", "a", "a", "1.0", "1.1"));
        npm.NotApplicableInstall.Add("a");

        var named = await _kit.RunAsync(_kit.Runner([npm], withQueue: true), "--install", "npm:a");
        var all = await _kit.RunAsync(_kit.Runner([npm], withQueue: true), "--install", "all");

        Assert.Equal(CliRunner.ExitSkipped, named);
        Assert.Equal(CliRunner.ExitDone, all);
    }

    [Fact]
    public async Task Force_does_not_reach_a_running_program()
    {
        var npm = Npm(Item("npm", "Mozilla.Firefox", "Firefox"));
        var runner = _kit.Runner([npm], withQueue: true, runningProcesses: () => ["firefox"]);

        var code = await _kit.RunAsync(runner, "--install", "npm:Mozilla.Firefox", "--force");

        Assert.Equal(CliRunner.ExitSkipped, code);
        Assert.Empty(npm.Installed);
    }
}
