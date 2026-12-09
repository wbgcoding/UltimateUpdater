using System.IO;
using UltimateUpdater.Services.Cli;

namespace UltimateUpdater.Tests;

/// <summary>The command line parser: strict, pure, and silent about anything that is not a command line run.</summary>
public class CliArgumentsTests
{
    [Theory]
    [InlineData]
    [InlineData("--mock-sources")]
    [InlineData("--background", "scan")]
    [InlineData("--minimized")]
    public void No_cli_switch_means_gui(params string[] args)
    {
        var result = CliArguments.Parse(args);

        Assert.False(result.IsCli);
        Assert.Null(result.Command);
        Assert.Null(result.Error);
    }

    [Theory]
    [InlineData("--list", "nonsense")]
    [InlineData("--list", "updates", "programs")]
    [InlineData("--list", "--bogus")]
    [InlineData("--install")]
    [InlineData("--install", "--bogus", "winget:Foo.Bar")]
    [InlineData("--install", "all", "winget:Foo.Bar")]
    [InlineData("--install", "--include-major", "winget:Foo.Bar")]
    [InlineData("--cleanup")]
    [InlineData("--cleanup", "a", "b")]
    [InlineData("--help", "extra")]
    [InlineData("--list", "--install", "all")]
    [InlineData("stray", "--list")]
    public void Unknown_switch_is_a_usage_error(params string[] args)
    {
        var result = CliArguments.Parse(args);

        Assert.True(result.IsCli);
        Assert.Null(result.Command);
        Assert.False(string.IsNullOrWhiteSpace(result.Error));
    }

    [Theory]
    [InlineData("winget")]
    [InlineData("winget:")]
    [InlineData(":Foo.Bar")]
    [InlineData("")]
    public void Id_must_have_source_and_id(string key)
    {
        Assert.False(CliArguments.IsValidId(key, out var problem));
        Assert.NotEmpty(problem);

        var result = CliArguments.Parse(["--install", key]);
        Assert.True(result.IsCli);
        Assert.Null(result.Command);
    }

    [Theory]
    [InlineData("winget:Foo\"Bar")]
    [InlineData("winget:Foo Bar")]
    [InlineData("winget:Foo&Bar")]
    [InlineData("winget:Foo|Bar")]
    [InlineData("winget:Foo%Bar%")]
    [InlineData("winget:Foo\tBar")]
    [InlineData("wi nget:Foo")]
    public void Id_with_quote_or_space_is_refused(string key)
    {
        Assert.False(CliArguments.IsValidId(key, out _));

        var result = CliArguments.Parse(["--install", key]);
        Assert.True(result.IsCli);
        Assert.Null(result.Command);
        Assert.NotNull(result.Error);
    }

    [Fact]
    public void An_id_is_cut_at_the_first_colon_only_and_has_a_length_limit()
    {
        Assert.True(CliArguments.IsValidId("winget:Foo.Bar:1", out _));
        Assert.True(CliArguments.IsValidId("winget:" + new string('a', CliArguments.MaxIdLength - 7), out _));
        Assert.False(CliArguments.IsValidId("winget:" + new string('a', CliArguments.MaxIdLength), out _));
    }

    [Fact]
    public void Ids_are_kept_in_order_without_repeats()
    {
        var result = CliArguments.Parse(["--install", "winget:B.B", "choco:a", "winget:B.B"]);

        Assert.NotNull(result.Command);
        Assert.Equal(CliCommandKind.Install, result.Command!.Kind);
        Assert.Equal(["winget:B.B", "choco:a"], result.Command.Ids);
        Assert.False(result.Command.All);
    }

    [Fact]
    public void Install_all_takes_include_major()
    {
        var plain = CliArguments.Parse(["--install", "all"]).Command!;
        Assert.True(plain.All);
        Assert.False(plain.IncludeMajor);

        var major = CliArguments.Parse(["--install", "all", "--include-major"]).Command!;
        Assert.True(major.All);
        Assert.True(major.IncludeMajor);

        var front = CliArguments.Parse(["--install", "--include-major", "ALL"]).Command!;
        Assert.True(front.All);
        Assert.True(front.IncludeMajor);
    }

    [Fact]
    public void Mock_sources_is_allowed_beside_a_command()
    {
        var after = CliArguments.Parse(["--list", "--mock-sources"]).Command!;
        Assert.True(after.MockSources);
        Assert.Equal(CliCommandKind.List, after.Kind);

        var before = CliArguments.Parse(["--mock-sources", "--install", "all"]).Command!;
        Assert.True(before.MockSources);
        Assert.True(before.All);

        Assert.False(CliArguments.Parse(["--list"]).Command!.MockSources);
    }

    [Fact]
    public void Force_goes_with_named_ids_only()
    {
        var named = CliArguments.Parse(["--install", "npm:a", "--FORCE", "npm:b"]).Command!;
        Assert.True(named.Force);
        Assert.Equal(["npm:a", "npm:b"], named.Ids);

        Assert.False(CliArguments.Parse(["--install", "npm:a"]).Command!.Force);
        Assert.Contains("--force", CliArguments.Parse(["--install", "all", "--force"]).Error);
        Assert.NotNull(CliArguments.Parse(["--install", "--force"]).Error);
        Assert.NotNull(CliArguments.Parse(["--list", "--force"]).Error);
        Assert.NotNull(CliArguments.Parse(["--cleanup", "standard", "--force"]).Error);
    }

    [Fact]
    public void The_usage_text_names_force_and_exit_4()
    {
        var text = string.Join("\n", CliRunner.UsageLines);

        Assert.Contains("--force", text);
        Assert.Contains("4 a named update was left out", text);
    }

    [Theory]
    [InlineData("--MOCK-SOURCES")]
    [InlineData("--Mock-Sources")]
    public void The_mock_switch_is_read_in_any_case_so_the_command_decides_not_the_raw_arguments(string spelling)
    {
        var install = CliArguments.Parse(["--install", "all", spelling]).Command!;

        Assert.True(install.MockSources);
    }

    [Theory]
    [InlineData("--cleanup", "standard", "--mock-sources")]
    [InlineData("--mock-sources", "--cleanup", "standard")]
    [InlineData("--cleanup", "--MOCK-SOURCES", "standard")]
    public void A_cleanup_refuses_the_mock_switch_because_it_would_still_run_for_real(params string[] args)
    {
        var result = CliArguments.Parse(args);

        Assert.Null(result.Command);
        Assert.Contains("--mock-sources", result.Error);
    }

    [Fact]
    public void List_defaults_to_updates_and_reads_kind_and_json()
    {
        var plain = CliArguments.Parse(["--list"]).Command!;
        Assert.Equal(CliListTarget.Updates, plain.ListTarget);
        Assert.False(plain.Json);

        var programs = CliArguments.Parse(["--list", "programs", "--json"]).Command!;
        Assert.Equal(CliListTarget.Programs, programs.ListTarget);
        Assert.True(programs.Json);

        var profiles = CliArguments.Parse(["--list", "--json", "Profiles"]).Command!;
        Assert.Equal(CliListTarget.Profiles, profiles.ListTarget);
        Assert.True(profiles.Json);
    }

    [Fact]
    public void Cleanup_takes_one_profile_and_help_takes_none()
    {
        var cleanup = CliArguments.Parse(["--cleanup", "Standard"]).Command!;
        Assert.Equal(CliCommandKind.Cleanup, cleanup.Kind);
        Assert.Equal("Standard", cleanup.Profile);

        Assert.Equal(CliCommandKind.Help, CliArguments.Parse(["--help"]).Command!.Kind);
    }

    [Fact]
    public void A_hostile_word_is_cut_and_stripped_in_the_error_line()
    {
        var result = CliArguments.Parse(["--install", "winget:\u001b[31m" + new string('x', 500)]);

        Assert.NotNull(result.Error);
        Assert.DoesNotContain('\u001b', result.Error!);
        Assert.True(result.Error!.Length < 200);
    }

    [Theory]
    [InlineData("de", "Fehlercode 3")]
    [InlineData("en", "Error code 3")]
    [InlineData("fr", "Code d'erreur 3")]
    public void Already_running_text_is_localized_and_names_exit_code_3(string language, string expected)
    {
        var text = CliStartup.AlreadyRunningText(language);

        Assert.Contains(expected, text);
        Assert.DoesNotContain("{0}", text);
    }

    [Theory]
    [InlineData("de", "Fehlercode 3")]
    [InlineData("en", "Error code 3")]
    [InlineData("fr", "Code d'erreur 3")]
    public void Lock_unavailable_text_is_localized_and_names_exit_code_3(string language, string expected)
    {
        var text = CliStartup.LockUnavailableText(language);

        Assert.Contains(expected, text);
        Assert.DoesNotContain("{0}", text);
        Assert.NotEqual(CliStartup.AlreadyRunningText(language), text);
    }

    [Fact]
    public void The_saved_language_is_read_without_the_settings_service()
    {
        var dir = Path.Combine(Path.GetTempPath(), "UU-cli-lang-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "settings.json");
            Assert.Equal("system", CliStartup.ReadSavedLanguage(path));

            File.WriteAllText(path, "{ \"language\": \"de\", \"other\": 1 }");
            Assert.Equal("de", CliStartup.ReadSavedLanguage(path));

            File.WriteAllText(path, "{ not json");
            Assert.Equal("system", CliStartup.ReadSavedLanguage(path));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void The_exit_codes_are_the_documented_ones()
    {
        Assert.Equal(0, CliRunner.ExitDone);
        Assert.Equal(1, CliRunner.ExitFailed);
        Assert.Equal(2, CliRunner.ExitUsage);
        Assert.Equal(3, CliRunner.ExitAlreadyRunning);
    }
}
