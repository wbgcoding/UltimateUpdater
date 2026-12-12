using UltimateUpdater.Models;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.Automation;

namespace UltimateUpdater.Tests;

/// <summary>One case per filter rule of the automatic update selection, plus one combined case.</summary>
public sealed class AutoUpdateSelectorTests
{
    private static AutoUpdateCandidate Row(
        string key,
        string source = "winget",
        SourceTier tier = SourceTier.A,
        bool canInstall = true,
        bool manualOnly = false,
        bool critical = false,
        bool ignored = false,
        bool snoozed = false,
        bool admin = false,
        bool own = false,
        bool whole = false,
        params string[] processes) =>
        new(key, key, source, tier, canInstall, manualOnly, critical, ignored, snoozed, admin, own, processes, whole);

    private static AutoUpdateSettings Settings(AutomationMode mode = AutomationMode.Ask) =>
        new() { Enabled = true, Mode = mode };

    private static readonly Func<string, bool> NothingRuns = _ => false;

    private static List<string> Keys(IEnumerable<AutoUpdateCandidate> rows) => rows.Select(r => r.Key).ToList();

    [Fact]
    public void Ignored_and_snoozed_rows_never_get_in()
    {
        var result = AutoUpdateSelector.Select(
            [Row("a", ignored: true), Row("b", snoozed: true), Row("c")], Settings(), NothingRuns);

        Assert.Equal(["c"], Keys(result.Install));
    }

    [Fact]
    public void Manual_only_launcher_and_uninstallable_rows_never_get_in()
    {
        var result = AutoUpdateSelector.Select(
            [Row("manual", manualOnly: true), Row("tierB", tier: SourceTier.B), Row("tierC", tier: SourceTier.C),
             Row("noinstall", canInstall: false), Row("ok")],
            Settings(), NothingRuns);

        Assert.Equal(["ok"], Keys(result.Install));
        Assert.Empty(result.AdminRows);
    }

    [Fact]
    public void The_apps_own_row_never_gets_in()
    {
        var result = AutoUpdateSelector.Select([Row("self", own: true), Row("other")], Settings(AutomationMode.Automatic), NothingRuns);

        Assert.Equal(["other"], Keys(result.Install));
    }

    [Theory]
    [InlineData("BGCoding.UltimateUpdater", "Whatever", null, true)]
    [InlineData("{8C4F2A91-3B7D-4E5A-9C21-6D8E4F1B2A73}_is1", "Whatever", null, true)]
    [InlineData("x", "Ultimate Updater", null, true)]
    [InlineData("x", "Windows Updater", "BGCoding", true)]
    [InlineData("x", "Ultimate Updater", "Someone Else", false)]
    [InlineData("Mozilla.Firefox", "Firefox", "Mozilla", false)]
    public void Own_app_detection_matches_id_installer_guid_or_name_and_publisher(string id, string name, string? publisher, bool expected) =>
        Assert.Equal(expected, AutoUpdateSelector.IsOwnApp(id, name, publisher));

    [Fact]
    public void Excluded_keys_are_left_out_and_reported_as_other()
    {
        var settings = Settings();
        settings.ExcludedKeys.Add("winget:never");

        var result = AutoUpdateSelector.Select([Row("winget:never"), Row("winget:fine")], settings, NothingRuns);

        Assert.Equal(["winget:fine"], Keys(result.Install));
        Assert.Equal(["winget:never"], Keys(result.SkippedOther));
    }

    [Fact]
    public void A_whole_source_install_is_held_back_entirely_when_one_of_its_rows_is_excluded()
    {
        var settings = Settings();
        settings.ExcludedKeys.Add("rustup:stable");

        var result = AutoUpdateSelector.Select(
            [Row("rustup:stable", "rustup", whole: true), Row("rustup:nightly", "rustup", whole: true), Row("winget:fine")],
            settings, NothingRuns);

        Assert.Equal(["winget:fine"], Keys(result.Install));
        Assert.Equal(["rustup:stable", "rustup:nightly"], Keys(result.SkippedOther));
    }

    [Fact]
    public void A_whole_source_install_is_held_back_when_only_listed_names_just_one_row()
    {
        var settings = Settings();
        settings.OnlyListed = true;
        settings.ListedKeys.Add("rustup:nightly");

        var result = AutoUpdateSelector.Select(
            [Row("rustup:stable", "rustup", whole: true), Row("rustup:nightly", "rustup", whole: true)], settings, NothingRuns);

        Assert.Empty(result.Install);
        Assert.Equal(["rustup:stable", "rustup:nightly"], Keys(result.SkippedOther));
    }

    [Fact]
    public void A_whole_source_with_no_filtered_row_still_installs()
    {
        var result = AutoUpdateSelector.Select(
            [Row("rustup:stable", "rustup", whole: true), Row("rustup:nightly", "rustup", whole: true)], Settings(), NothingRuns);

        Assert.Equal(["rustup:stable", "rustup:nightly"], Keys(result.Install));
    }

    [Fact]
    public void Two_rows_of_a_per_row_source_install_apart_when_one_is_excluded()
    {
        var settings = Settings();
        settings.ExcludedKeys.Add("winget:never");

        var result = AutoUpdateSelector.Select([Row("winget:never"), Row("winget:other")], settings, NothingRuns);

        Assert.Equal(["winget:other"], Keys(result.Install));
    }

    [Fact]
    public void The_whole_source_sources_declare_the_flag_and_per_row_sources_do_not()
    {
        Assert.True(((Services.Sources.IUpdateSource)new Services.Sources.PackageManagers.VcpkgSource(null!)).InstallsWholeSource);
        Assert.True(((Services.Sources.IUpdateSource)new Services.Sources.PackageManagers.RustupSource(null!, new System.Net.Http.HttpClient())).InstallsWholeSource);
        Assert.True(((Services.Sources.IUpdateSource)new Services.Sources.DevTools.GcloudComponentSource(null!)).InstallsWholeSource);
        Assert.False(((Services.Sources.IUpdateSource)new Services.Sources.PackageManagers.PipxSource(null!, new System.Net.Http.HttpClient())).InstallsWholeSource);
    }

    [Fact]
    public void Only_listed_keeps_just_the_listed_keys()
    {
        var settings = Settings();
        settings.OnlyListed = true;
        settings.ListedKeys.Add("winget:mine");

        var result = AutoUpdateSelector.Select([Row("winget:mine"), Row("winget:theirs")], settings, NothingRuns);

        Assert.Equal(["winget:mine"], Keys(result.Install));
    }

    [Fact]
    public void An_empty_list_with_only_listed_on_installs_nothing()
    {
        var settings = Settings();
        settings.OnlyListed = true;

        Assert.Empty(AutoUpdateSelector.Select([Row("winget:a")], settings, NothingRuns).Install);
    }

    [Fact]
    public void Only_critical_keeps_just_critical_rows()
    {
        var settings = Settings();
        settings.OnlyCritical = true;

        var result = AutoUpdateSelector.Select([Row("a", critical: true), Row("b")], settings, NothingRuns);

        Assert.Equal(["a"], Keys(result.Install));
    }

    [Fact]
    public void Source_ids_keep_just_those_sources_and_empty_means_all()
    {
        var settings = Settings();
        var rows = new[] { Row("w", source: "winget"), Row("n", source: "npm") };

        Assert.Equal(["w", "n"], Keys(AutoUpdateSelector.Select(rows, settings, NothingRuns).Install));

        settings.SourceIds.Add("NPM");
        Assert.Equal(["n"], Keys(AutoUpdateSelector.Select(rows, settings, NothingRuns).Install));
    }

    [Fact]
    public void A_running_program_moves_the_row_to_skipped_running_when_skip_running_is_on()
    {
        var result = AutoUpdateSelector.Select(
            [Row("busy", processes: "firefox"), Row("idle")], Settings(), name => name == "firefox");

        Assert.Equal(["idle"], Keys(result.Install));
        Assert.Equal(["busy"], Keys(result.SkippedRunning));
    }

    [Fact]
    public void With_skip_running_off_in_ask_mode_a_running_row_stays_in_the_list()
    {
        var settings = Settings();
        settings.SkipRunning = false;

        var result = AutoUpdateSelector.Select([Row("busy", processes: "firefox")], settings, _ => true);

        Assert.Equal(["busy"], Keys(result.Install));
        Assert.Empty(result.SkippedRunning);
    }

    [Fact]
    public void Automatic_mode_skips_running_rows_even_with_skip_running_off()
    {
        var settings = Settings(AutomationMode.Automatic);
        settings.SkipRunning = false;

        var result = AutoUpdateSelector.Select([Row("busy", processes: "firefox")], settings, _ => true);

        Assert.Empty(result.Install);
        Assert.Equal(["busy"], Keys(result.SkippedRunning));
    }

    [Fact]
    public void Admin_rows_are_set_apart_in_automatic_mode_only()
    {
        var rows = new[] { Row("user"), Row("admin", admin: true) };

        var automatic = AutoUpdateSelector.Select(rows, Settings(AutomationMode.Automatic), NothingRuns);
        Assert.Equal(["user"], Keys(automatic.Install));
        Assert.Equal(["admin"], Keys(automatic.AdminRows));

        var ask = AutoUpdateSelector.Select(rows, Settings(AutomationMode.Ask), NothingRuns);
        Assert.Equal(["user", "admin"], Keys(ask.Install));
        Assert.Empty(ask.AdminRows);
    }

    [Fact]
    public void A_running_admin_row_counts_as_running_not_as_admin()
    {
        var result = AutoUpdateSelector.Select(
            [Row("a", admin: true, processes: "app")], Settings(AutomationMode.Automatic), _ => true);

        Assert.Equal(["a"], Keys(result.SkippedRunning));
        Assert.Empty(result.AdminRows);
    }

    [Fact]
    public void Combined_case_applies_every_rule_in_order()
    {
        var settings = Settings(AutomationMode.Automatic);
        settings.OnlyCritical = true;
        settings.SourceIds.Add("winget");
        settings.ExcludedKeys.Add("crit-excluded");

        var result = AutoUpdateSelector.Select(
            [
                Row("crit-ok", critical: true),
                Row("crit-ignored", critical: true, ignored: true),
                Row("crit-excluded", critical: true),
                Row("crit-npm", critical: true, source: "npm"),
                Row("plain"),
                Row("crit-running", critical: true, processes: "tool"),
                Row("crit-admin", critical: true, admin: true),
                Row("crit-own", critical: true, own: true),
            ],
            settings,
            name => name == "tool");

        Assert.Equal(["crit-ok"], Keys(result.Install));
        Assert.Equal(["crit-admin"], Keys(result.AdminRows));
        Assert.Equal(["crit-running"], Keys(result.SkippedRunning));
        Assert.Equal(["crit-excluded", "crit-npm", "plain"], Keys(result.SkippedOther).Order().ToList());
    }
}
