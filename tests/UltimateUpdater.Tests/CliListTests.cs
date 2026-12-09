using System.Text.Json;
using UltimateUpdater.Services.Cli;
using static UltimateUpdater.Tests.CliTestKit;

namespace UltimateUpdater.Tests;

/// <summary>The command line's <c>--list</c>: one stable line or JSON object per row, hidden rows left out, failed sources on standard error.</summary>
public sealed class CliListTests : IDisposable
{
    private readonly CliTestKit _kit = new();

    public void Dispose() => _kit.Dispose();

    private FakeSource Npm() => new("npm", [Item("npm", "left-pad", "left-pad", "1.0", "1.1"), Item("npm", "zod", "zod", "3.0", "4.0")]);

    private FakeSource Winget() => new("winget", [Item("winget", "Foo.Bar", "Foo Bar", "1.0", "1.5", critical: true)]);

    [Fact]
    public async Task Text_list_has_one_line_per_row()
    {
        var runner = _kit.Runner([Npm(), Winget()]);

        var code = await _kit.RunAsync(runner, "--list");

        Assert.Equal(CliRunner.ExitDone, code);
        Assert.Equal(
        [
            "winget:Foo.Bar  Foo Bar  1.0 -> 1.5  [admin] [critical]",
            "npm:left-pad  left-pad  1.0 -> 1.1",
            "npm:zod  zod  3.0 -> 4.0  [major]",
            "3 updates, 1 need admin rights",
        ], _kit.Output.Lines);
        Assert.Empty(_kit.Output.Errors);
    }

    [Fact]
    public async Task Json_is_an_array_with_stable_keys()
    {
        var runner = _kit.Runner([Npm(), Winget()]);

        var code = await _kit.RunAsync(runner, "--list", "updates", "--json");

        Assert.Equal(CliRunner.ExitDone, code);
        var line = Assert.Single(_kit.Output.Lines);
        using var doc = JsonDocument.Parse(line);
        Assert.Equal(JsonValueKind.Array, doc.RootElement.ValueKind);
        Assert.Equal(3, doc.RootElement.GetArrayLength());

        var first = doc.RootElement[1];
        Assert.Equal(
            ["key", "source", "id", "name", "installed", "available", "needsAdmin", "critical", "major", "heldBack", "installable"],
            first.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal("npm:left-pad", first.GetProperty("key").GetString());
        Assert.Equal("npm", first.GetProperty("source").GetString());
        Assert.False(first.GetProperty("needsAdmin").GetBoolean());

        var admin = doc.RootElement[0];
        Assert.True(admin.GetProperty("needsAdmin").GetBoolean());
        Assert.True(admin.GetProperty("critical").GetBoolean());
        Assert.True(doc.RootElement[2].GetProperty("major").GetBoolean());
    }

    [Fact]
    public async Task Json_escapes_quotes_and_control_characters_in_names()
    {
        var evil = new FakeSource("npm", [Item("npm", "x", "He said \"hi\"\u001b[31m\r\nsecond</script>")]);
        var runner = _kit.Runner([evil]);

        await _kit.RunAsync(runner, "--list", "--json");

        var line = Assert.Single(_kit.Output.Lines);
        Assert.DoesNotContain('\u001b', line);
        Assert.DoesNotContain('\n', line);
        Assert.DoesNotContain("</script>", line);
        using var doc = JsonDocument.Parse(line);
        Assert.Equal("He said \"hi\"\u001b[31m\r\nsecond</script>", doc.RootElement[0].GetProperty("name").GetString());
    }

    [Fact]
    public async Task Text_lines_never_carry_a_line_break_from_a_name()
    {
        var evil = new FakeSource("npm", [Item("npm", "x", "Two\u0007Lines\u001b[2J")]);
        var runner = _kit.Runner([evil]);

        await _kit.RunAsync(runner, "--list");

        Assert.Equal(2, _kit.Output.Lines.Count);
        Assert.All(_kit.Output.Lines, l => Assert.DoesNotContain(l, c => char.IsControl(c)));
    }

    [Fact]
    public async Task Ignored_rows_are_left_out()
    {
        _kit.Settings.Current.Excludes.Add("npm:zod");
        _kit.Settings.Current.Snoozed["npm:left-pad"] = DateTimeOffset.UtcNow.AddDays(1);
        var runner = _kit.Runner([Npm(), Winget()]);

        await _kit.RunAsync(runner, "--list");

        Assert.Equal(
        [
            "winget:Foo.Bar  Foo Bar  1.0 -> 1.5  [admin] [critical]",
            "1 updates, 1 need admin rights",
        ], _kit.Output.Lines);
    }

    [Fact]
    public async Task Held_back_rows_are_listed_with_their_mark()
    {
        _kit.Settings.Current.Install.HoldBackDays = 7;
        var now = DateTimeOffset.UtcNow;
        var fresh = new FakeSource("npm", [Item("npm", "new", "new", published: now.AddDays(-1)), Item("npm", "old", "old", published: now.AddDays(-30))]);
        var runner = _kit.Runner([fresh]);

        await _kit.RunAsync(runner, "--list");

        Assert.Contains("[held back]", _kit.Output.Lines.Single(l => l.StartsWith("npm:new  ", StringComparison.Ordinal)), StringComparison.Ordinal);
        Assert.DoesNotContain("[held back]", _kit.Output.Lines.Single(l => l.StartsWith("npm:old  ", StringComparison.Ordinal)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Open_yourself_rows_carry_their_mark()
    {
        var store = new FakeSource("steam", [Item("steam", "440", "Team Fortress", tier: UpdateTier(), openTarget: "steam://nav/games")]);
        var runner = _kit.Runner([store]);

        await _kit.RunAsync(runner, "--list");

        Assert.Contains(_kit.Output.Lines, l => l.Contains("[open yourself]", StringComparison.Ordinal));
    }

    private static Models.SourceTier UpdateTier() => Models.SourceTier.C;

    [Fact]
    public async Task Failed_source_goes_to_stderr()
    {
        var runner = _kit.Runner([Npm(), new FakeSource("pip", scanFailure: "pip is broken\nsecond line")]);

        var code = await _kit.RunAsync(runner, "--list");

        Assert.Equal(CliRunner.ExitDone, code);
        var error = Assert.Single(_kit.Output.Errors);
        Assert.StartsWith("source ", error, StringComparison.Ordinal);
        Assert.EndsWith(" failed: pip is broken", error, StringComparison.Ordinal);
        Assert.Equal(3, _kit.Output.Lines.Count);
    }

    [Fact]
    public async Task Every_source_failing_is_exit_1()
    {
        var runner = _kit.Runner([new FakeSource("npm", scanFailure: "down"), new FakeSource("pip", scanFailure: "down")]);

        var code = await _kit.RunAsync(runner, "--list", "--json");

        Assert.Equal(CliRunner.ExitFailed, code);
        Assert.Equal(2, _kit.Output.Errors.Count);
        Assert.Equal("[]", Assert.Single(_kit.Output.Lines));
    }

    [Fact]
    public async Task Profiles_list_the_built_in_ones_as_text_and_json()
    {
        var runner = new CliRunner(_kit.Output, _kit.Logging, new CliServices
        {
            Settings = _kit.Settings,
            Profiles = new Services.Cleanup.CleanupProfileStore(_kit.Settings, _kit.Logging),
        });

        Assert.Equal(CliRunner.ExitDone, await _kit.RunAsync(runner, "--list", "profiles"));
        Assert.Contains(_kit.Output.Lines, l => l.StartsWith("standard  ", StringComparison.Ordinal));

        _kit.Output.Lines.Clear();
        await _kit.RunAsync(runner, "--list", "profiles", "--json");
        using var doc = JsonDocument.Parse(Assert.Single(_kit.Output.Lines));
        var standard = doc.RootElement.EnumerateArray().Single(e => e.GetProperty("id").GetString() == "standard");
        Assert.True(standard.GetProperty("builtIn").GetBoolean());
        Assert.Equal(["id", "name", "builtIn"], standard.EnumerateObject().Select(p => p.Name).ToArray());
    }

    [Fact]
    public async Task Programs_list_name_version_publisher_and_kind()
    {
        var runner = new CliRunner(_kit.Output, _kit.Logging, new CliServices
        {
            Settings = _kit.Settings,
            ReadPrograms = _ => Task.FromResult<IReadOnlyList<Services.Uninstall.InstalledProgramEntry>>(
            [
                new Services.Uninstall.InstalledProgramEntry { Key = "k2", Kind = Services.Uninstall.UninstallEntryKind.Program, Name = "Zeta", Version = "2", Publisher = "Z Inc", SizeBytes = 10 },
                new Services.Uninstall.InstalledProgramEntry { Key = "k1", Kind = Services.Uninstall.UninstallEntryKind.Program, Name = "Alpha", Version = "1", Publisher = "A Inc", SizeBytes = 5 },
            ]),
        });

        await _kit.RunAsync(runner, "--list", "programs");

        Assert.Equal(["Alpha  1  A Inc  Program", "Zeta  2  Z Inc  Program"], _kit.Output.Lines);
    }
}
