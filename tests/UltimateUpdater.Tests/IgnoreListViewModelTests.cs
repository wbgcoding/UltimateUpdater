using UltimateUpdater.Models.Settings;


namespace UltimateUpdater.Tests;

/// <summary>The ignore-list management dialog reads straight from
/// <see cref="Models.Settings.AppSettings.Excludes"/> and writes straight back, the same round-trip
/// discipline <see cref="SettingsViewModel"/>'s own ExcludedPaths list already follows.</summary>
[Collection("UiLanguage")]
public class IgnoreListViewModelTests : IDisposable
{
    private readonly List<string> _tempFolders = [];

    public void Dispose()
    {
        foreach (var folder in _tempFolders)
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    private SettingsService CreateSettings(string prefix, out string path)
    {
        var folder = System.IO.Directory.CreateTempSubdirectory(prefix).FullName;
        _tempFolders.Add(folder);
        path = System.IO.Path.Combine(folder, "settings.json");
        return new SettingsService(new LoggingService(), path);
    }

    /// <summary>A scoped npm package starts its name with "@": that one is part of the name, only a later
    /// "@" starts the version.</summary>
    [Fact]
    public void A_scoped_npm_package_keeps_its_name_and_version_apart()
    {
        LocalizationService.Instance.Apply("en");

        var settings = CreateSettings("wu-ignorelist-scoped-", out _);
        settings.Current.Excludes.AddRange(["npm:@angular/cli", "npm:@vue/cli@5.0.8"]);
        var names = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["npm:@angular/cli"] = "@angular/cli",
            ["npm:@vue/cli"] = "@vue/cli",
        };

        var viewModel = new IgnoreListViewModel(settings, names);

        var angular = viewModel.Entries.Single(e => e.Key == "npm:@angular/cli");
        Assert.Equal("@angular/cli", angular.Name);
        Assert.Equal("all versions", angular.VersionText);

        var vue = viewModel.Entries.Single(e => e.Key == "npm:@vue/cli@5.0.8");
        Assert.Equal("@vue/cli", vue.Name);
        Assert.Equal("5.0.8", vue.VersionText);
    }

    /// <summary>A whole-package key ("source:id") resolves to the snapshot's name and shows "all versions";
    /// a per-version key ("source:id@version") resolves to the same name but shows the real version; a key
    /// whose package is not in the snapshot falls back to the raw key and is flagged unknown.</summary>
    [Fact]
    public void The_list_is_built_from_settings_and_resolves_known_names()
    {
        LocalizationService.Instance.Apply("en");

        var settings = CreateSettings("wu-ignorelist-build-", out _);
        settings.Current.Excludes.AddRange(["winget:git", "npm:eslint@9.0.0", "scoop:ghost-tool"]);

        var names = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["winget:git"] = "Git",
            ["npm:eslint"] = "ESLint",
        };

        var viewModel = new IgnoreListViewModel(settings, names);

        Assert.Equal(3, viewModel.Entries.Count);
        Assert.True(viewModel.HasEntries);
        Assert.False(viewModel.HasNoEntries);

        var gitEntry = viewModel.Entries.Single(e => e.Key == "winget:git");
        Assert.Equal("Git", gitEntry.Name);
        Assert.True(gitEntry.IsKnownPackage);
        Assert.Equal("all versions", gitEntry.VersionText);

        var eslintEntry = viewModel.Entries.Single(e => e.Key == "npm:eslint@9.0.0");
        Assert.Equal("ESLint", eslintEntry.Name);
        Assert.True(eslintEntry.IsKnownPackage);
        Assert.Equal("9.0.0", eslintEntry.VersionText);

        var unknownEntry = viewModel.Entries.Single(e => e.Key == "scoop:ghost-tool");
        Assert.Equal("scoop:ghost-tool", unknownEntry.Name);
        Assert.False(unknownEntry.IsKnownPackage);
    }

    [Fact]
    public void An_empty_ignore_list_reports_no_entries()
    {
        var settings = CreateSettings("wu-ignorelist-empty-", out _);
        var viewModel = new IgnoreListViewModel(settings);

        Assert.Empty(viewModel.Entries);
        Assert.False(viewModel.HasEntries);
        Assert.True(viewModel.HasNoEntries);
    }

    /// <summary>Removing one row writes the exact same key back out of Excludes and drops just that row.</summary>
    [Fact]
    public void Removing_one_entry_updates_settings_and_the_list()
    {
        var settings = CreateSettings("wu-ignorelist-remove-", out var path);
        settings.Current.Excludes.AddRange(["winget:git", "npm:eslint@9.0.0"]);
        settings.Save();

        var viewModel = new IgnoreListViewModel(settings);
        var entry = viewModel.Entries.Single(e => e.Key == "winget:git");
        entry.RemoveCommand.Execute(null);

        Assert.Single(viewModel.Entries);
        Assert.DoesNotContain("winget:git", settings.Current.Excludes);
        Assert.Contains("npm:eslint@9.0.0", settings.Current.Excludes);

        settings.Flush();
        var reloaded = new SettingsService(new LoggingService(), path);
        Assert.DoesNotContain("winget:git", reloaded.Current.Excludes);
    }

    [Fact]
    public void The_remove_all_confirmation_names_the_count_and_says_what_happens()
    {
        var settings = CreateSettings("wu-ignorelist-removeall-text-", out _);
        settings.Current.Excludes.AddRange(["winget:git", "npm:eslint@9.0.0", "pip:rich"]);

        var viewModel = new IgnoreListViewModel(settings);
        var (headline, body, confirmText) = viewModel.BuildRemoveAllConfirmation();

        var loc = LocalizationService.Instance;
        Assert.Equal(string.Format(loc["IgnoreListRemoveAllHeadline"], 3), headline);
        Assert.Contains("3", headline);
        Assert.Equal(loc["IgnoreListRemoveAllBody"], body);
        Assert.NotEmpty(body);
        Assert.Equal(loc["IgnoreListRemoveAll"], confirmText);
    }

    [Fact]
    public void The_remove_all_confirmation_speaks_of_one_update_when_only_one_is_ignored()
    {
        var settings = CreateSettings("wu-ignorelist-removeall-one-", out _);
        settings.Current.Excludes.Add("winget:git");

        var viewModel = new IgnoreListViewModel(settings);
        var (headline, body, _) = viewModel.BuildRemoveAllConfirmation();

        var loc = LocalizationService.Instance;
        Assert.Equal(loc["IgnoreListRemoveAllHeadlineOne"], headline);
        Assert.Equal(loc["IgnoreListRemoveAllBodyOne"], body);
    }

    /// <summary>Same fail-closed proof as <c>SettingsViewModelTests.Releasing_all_excluded_paths_is_declined_without_confirmation</c>:
    /// Dialogs.Confirm always declines under SuppressInteractiveDialogs, so this proves the remove-all
    /// action is actually gated behind it rather than clearing regardless.</summary>
    [Fact]
    public void Removing_all_entries_is_declined_without_confirmation()
    {
        Dialogs.SuppressInteractiveDialogs = true;

        var settings = CreateSettings("wu-ignorelist-removeall-", out _);
        settings.Current.Excludes.AddRange(["winget:git", "npm:eslint@9.0.0"]);
        settings.Save();

        var viewModel = new IgnoreListViewModel(settings);
        viewModel.RemoveAllCommand.Execute(null);

        Assert.Equal(2, viewModel.Entries.Count);
        Assert.Equal(2, settings.Current.Excludes.Count);
    }

    private static string Day(DateTimeOffset date) =>
        date.ToLocalTime().ToString("d", System.Globalization.CultureInfo.CurrentUICulture);

    /// <summary>A key that was ignored before the note existed (an older settings file) lists as before: raw key as the name, no date.</summary>
    [Fact]
    public void Old_keys_without_info_still_list()
    {
        LocalizationService.Instance.Apply("en");
        var settings = CreateSettings("wu-ignorelist-old-", out _);
        settings.Current.Excludes.Add("scoop:ghost-tool");
        settings.Current.Excludes.Add("winget:git");
        settings.Current.ExcludeInfo["winget:git"] = new ExcludeInfo("Git", "winget", new DateTimeOffset(2026, 5, 3, 10, 0, 0, TimeSpan.Zero));

        var viewModel = new IgnoreListViewModel(settings);

        var old = viewModel.Entries.Single(e => e.Key == "scoop:ghost-tool");
        Assert.Equal("scoop:ghost-tool", old.Name);
        Assert.False(old.IsKnownPackage);
        Assert.Equal("scoop", old.DetailText);

        // The stored name stands in when the package is not in the scan, with the date of ignoring.
        var noted = viewModel.Entries.Single(e => e.Key == "winget:git");
        Assert.Equal("Git", noted.Name);
        Assert.True(noted.IsKnownPackage);
        Assert.Equal($"winget, since {Day(new DateTimeOffset(2026, 5, 3, 10, 0, 0, TimeSpan.Zero))}", noted.DetailText);

        Assert.Equal([IgnoreKind.Package, IgnoreKind.Package], viewModel.Entries.Select(e => e.Kind));
    }

    [Fact]
    public void Versions_and_packages_sit_in_their_own_groups()
    {
        LocalizationService.Instance.Apply("en");
        var settings = CreateSettings("wu-ignorelist-groups-", out _);
        settings.Current.Excludes.AddRange(["winget:git", "npm:eslint@9.0.0"]);

        var viewModel = new IgnoreListViewModel(settings);

        Assert.Equal(["Ignored versions", "Ignored packages"], viewModel.Groups.Select(g => g.Header));
        Assert.Equal("npm:eslint@9.0.0", Assert.Single(viewModel.Groups[0].Entries).Key);
        Assert.Equal("winget:git", Assert.Single(viewModel.Groups[1].Entries).Key);
    }

    [Fact]
    public void Snoozed_entries_list_with_until()
    {
        LocalizationService.Instance.Apply("en");
        var settings = CreateSettings("wu-ignorelist-snoozed-", out _);
        var now = DateTimeOffset.UtcNow;
        var due = now.AddDays(3);
        settings.Current.Snoozed["winget:git"] = due;
        settings.Current.Snoozed["npm:old@1.0"] = now.AddMinutes(-5);

        var viewModel = new IgnoreListViewModel(settings, new Dictionary<string, string> { ["winget:git"] = "Git" });

        // The expired one is already gone for the table, so it is not listed.
        var entry = Assert.Single(viewModel.Entries);
        Assert.Equal(IgnoreKind.Snoozed, entry.Kind);
        Assert.Equal("Git", entry.Name);
        Assert.Equal($"winget, until {Day(due)}", entry.DetailText);
        Assert.Equal("Postponed", Assert.Single(viewModel.Groups).Header);

        var changed = 0;
        viewModel.Changed += () => changed++;
        entry.RemoveCommand.Execute(null);

        Assert.Empty(settings.Current.Snoozed.Where(s => s.Key == "winget:git"));
        Assert.Empty(viewModel.Entries);
        Assert.Equal(1, changed);
    }

    [Fact]
    public void Always_ticked_keys_list_and_remove()
    {
        LocalizationService.Instance.Apply("en");
        var settings = CreateSettings("wu-ignorelist-always-", out _);
        settings.Current.AlwaysSelect.AddRange(["winget:git", "npm:eslint"]);
        settings.Current.Excludes.Add("pip:rich");

        var viewModel = new IgnoreListViewModel(settings, new Dictionary<string, string> { ["winget:git"] = "Git" });

        Assert.Equal(["Ignored packages", "Always ticked"], viewModel.Groups.Select(g => g.Header));
        var git = viewModel.Entries.Single(e => e.Kind == IgnoreKind.Always && e.Key == "winget:git");
        Assert.Equal("Git", git.Name);
        Assert.False(git.ShowVersion);

        git.RemoveCommand.Execute(null);

        Assert.Equal(["npm:eslint"], settings.Current.AlwaysSelect);
        Assert.Equal(["pip:rich"], settings.Current.Excludes);
        Assert.DoesNotContain(viewModel.Entries, e => e.Key == "winget:git");
    }

    /// <summary>Removing an ignore takes its note along, and a note whose key is gone is dropped on load.</summary>
    [Fact]
    public void The_note_goes_with_its_ignore()
    {
        var settings = CreateSettings("wu-ignorelist-note-", out var path);
        var since = new DateTimeOffset(2026, 5, 3, 10, 0, 0, TimeSpan.Zero);
        settings.Current.AddExclude("winget:git", new ExcludeInfo("Git", "winget", since));
        settings.Current.AddExclude("npm:eslint@9.0.0", new ExcludeInfo("ESLint", "npm", since));
        settings.Current.ExcludeInfo["pip:orphan"] = new ExcludeInfo("Orphan", "pip", since);
        settings.Save();
        settings.Flush();

        var reloaded = new SettingsService(new LoggingService(), path);
        Assert.False(reloaded.Current.ExcludeInfo.ContainsKey("pip:orphan"));
        Assert.Equal(since, reloaded.Current.ExcludeInfo["winget:git"].Since);

        new IgnoreListViewModel(reloaded).Entries.Single(e => e.Key == "winget:git").RemoveCommand.Execute(null);
        Assert.False(reloaded.Current.ExcludeInfo.ContainsKey("winget:git"));
        Assert.True(reloaded.Current.ExcludeInfo.ContainsKey("npm:eslint@9.0.0"));
    }
}
