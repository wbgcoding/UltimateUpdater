using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>
/// The cleanup window's profile picker: the last used profile is applied at open, choosing one ticks exactly what it
/// stands for, a hand-made change offers saving, and a user profile can be saved, chosen again and deleted.
/// </summary>
[Collection("UiLanguage")]
[Trait("Layer", "UI")]
public class CleanupProfilesViewModelTests
{
    private static SettingsService CreateSettings() => new(
        new LoggingService(),
        Path.Combine(TestTempRun.Create("uu-cleanup-profiles-"), "settings.json"));

    private static CleanupViewModel Create(SettingsService settings)
    {
        var logging = new LoggingService();
        var viewModel = new CleanupViewModel(new CleanupService(logging), logging, settings);
        WpfHarness.WaitForCleanupCatalog(viewModel);
        return viewModel;
    }

    private static CleanupProfileStore StoreOf(SettingsService settings) => new(settings, new LoggingService());

    private static HashSet<string> Ticked(CleanupViewModel viewModel) =>
        viewModel.Items.Where(i => i.IsSelected).Select(i => i.Target.Id).ToHashSet(StringComparer.Ordinal);

    private static HashSet<string> Expected(CleanupViewModel viewModel, string profileId, SettingsService settings) =>
        StoreOf(settings).ResolveSelection(profileId, viewModel.Items.Select(i => i.Target).ToList()).ToHashSet(StringComparer.Ordinal);

    private static CleanupProfileOption Option(CleanupViewModel viewModel, string id) =>
        viewModel.ProfileOptions.First(o => o.Id == id);

    [Fact]
    public void A_fresh_window_opens_on_Standard_with_exactly_its_rows_ticked()
    {
        var settings = CreateSettings();
        var viewModel = Create(settings);

        Assert.Equal(CleanupProfileIds.Standard, viewModel.SelectedProfile?.Id);
        Assert.Equal(Expected(viewModel, CleanupProfileIds.Standard, settings), Ticked(viewModel));
        Assert.False(viewModel.IsSelectionModified);
    }

    [Fact]
    public void Opening_applies_the_last_used_profile()
    {
        var settings = CreateSettings();
        var first = Create(settings);
        first.SelectedProfile = Option(first, CleanupProfileIds.Thorough);

        var second = Create(settings);

        Assert.Equal(CleanupProfileIds.Thorough, second.SelectedProfile?.Id);
        Assert.Equal(Expected(second, CleanupProfileIds.Thorough, settings), Ticked(second));
        Assert.Contains("system-repair-dism", Ticked(second));
        Assert.False(second.IsSelectionModified);
    }

    [Fact]
    public void Choosing_a_profile_ticks_exactly_its_rows_and_remembers_it()
    {
        var settings = CreateSettings();
        var viewModel = Create(settings);

        viewModel.SelectedProfile = Option(viewModel, CleanupProfileIds.Thorough);

        Assert.Equal(Expected(viewModel, CleanupProfileIds.Thorough, settings), Ticked(viewModel));
        Assert.Equal(CleanupProfileIds.Thorough, StoreOf(settings).LastUsedId);
    }

    [Fact]
    public void Changing_a_tick_shows_the_save_button()
    {
        var viewModel = Create(CreateSettings());
        var changed = new List<string?>();
        viewModel.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        var row = viewModel.Items.First(i => i.IsSelected);

        row.IsSelected = false;

        Assert.True(viewModel.IsSelectionModified);
        Assert.Contains(nameof(CleanupViewModel.IsSelectionModified), changed);

        row.IsSelected = true;

        Assert.False(viewModel.IsSelectionModified);
    }

    [Fact]
    public void Saving_selects_and_remembers_the_new_profile()
    {
        var settings = CreateSettings();
        var viewModel = Create(settings);
        var row = viewModel.Items.First(i => i.IsSelected);
        row.IsSelected = false;

        viewModel.SaveSelectionAs("Weekly");

        var option = Assert.IsType<CleanupProfileOption>(viewModel.SelectedProfile);
        Assert.Equal("Weekly", option.Name);
        Assert.False(option.IsBuiltIn);
        Assert.Contains(option, viewModel.ProfileOptions);
        Assert.False(viewModel.IsSelectionModified);
        Assert.Equal(option.Id, StoreOf(settings).LastUsedId);

        // A later window opens on it, with the same ticks.
        var reopened = Create(settings);
        Assert.Equal("Weekly", reopened.SelectedProfile?.Name);
        Assert.False(Find(reopened, row.Target.Id).IsSelected);
        Assert.Equal(Ticked(viewModel), Ticked(reopened));
    }

    [Fact]
    public void Saving_with_a_reserved_row_ticked_does_not_leave_the_selection_modified()
    {
        var settings = CreateSettings();
        var viewModel = Create(settings);
        var reserved = viewModel.Items.First(i => !CleanupHeadlessRules.AllowsBulkSelection(i.Target) && !i.IsSelected);
        reserved.IsSelected = true;

        viewModel.SaveSelectionAs("Reserved");

        // The profile never ticks the reserved row again, yet nothing was changed by hand since the save.
        Assert.False(viewModel.IsSelectionModified);
        Assert.DoesNotContain(reserved.Target.Id, StoreOf(settings).ResolveSelection(
            viewModel.SelectedProfile!.Id, viewModel.Items.Select(i => i.Target).ToList()));

        // A real change after the save is still noticed.
        viewModel.Items.First(i => i.IsSelected && CleanupHeadlessRules.AllowsBulkSelection(i.Target)).IsSelected = false;
        Assert.True(viewModel.IsSelectionModified);
    }

    [Fact]
    public void Saving_under_the_chosen_profiles_name_overwrites_it()
    {
        var settings = CreateSettings();
        var viewModel = Create(settings);
        viewModel.Items.First(i => i.IsSelected).IsSelected = false;
        viewModel.SaveSelectionAs("Weekly");
        var id = viewModel.SelectedProfile!.Id;

        var other = viewModel.Items.First(i => i.IsSelected);
        other.IsSelected = false;
        viewModel.SaveSelectionAs("Weekly");

        Assert.Equal(id, viewModel.SelectedProfile!.Id);
        Assert.Single(viewModel.ProfileOptions, o => o.Name == "Weekly");
        Assert.False(viewModel.IsSelectionModified);
    }

    [Fact]
    public void A_built_in_or_empty_name_saves_nothing()
    {
        var settings = CreateSettings();
        var viewModel = Create(settings);
        viewModel.Items.First(i => i.IsSelected).IsSelected = false;
        var before = viewModel.ProfileOptions.Count;

        viewModel.SaveSelectionAs(viewModel.ProfileOptions[0].Name);
        viewModel.SaveSelectionAs("   ");

        Assert.Equal(before, viewModel.ProfileOptions.Count);
        Assert.Equal(CleanupProfileIds.Standard, viewModel.SelectedProfile?.Id);
        Assert.True(viewModel.IsSelectionModified);
    }

    [Fact]
    public void Deleting_the_selected_profile_falls_back_to_Standard()
    {
        var settings = CreateSettings();
        var viewModel = Create(settings);
        viewModel.Items.First(i => i.IsSelected).IsSelected = false;
        viewModel.SaveSelectionAs("Weekly");
        var weekly = viewModel.SelectedProfile!;

        viewModel.DeleteProfileConfirmed(weekly);

        Assert.Equal(CleanupProfileIds.Standard, viewModel.SelectedProfile?.Id);
        Assert.DoesNotContain(viewModel.ProfileOptions, o => o.Id == weekly.Id);
        Assert.Equal(Expected(viewModel, CleanupProfileIds.Standard, settings), Ticked(viewModel));
        Assert.False(viewModel.IsSelectionModified);
        Assert.Equal(CleanupProfileIds.Standard, StoreOf(settings).LastUsedId);
    }

    [Fact]
    public void Deleting_another_profile_keeps_the_chosen_one_and_its_ticks()
    {
        var settings = CreateSettings();
        var viewModel = Create(settings);
        viewModel.Items.First(i => i.IsSelected).IsSelected = false;
        viewModel.SaveSelectionAs("First");
        var first = viewModel.SelectedProfile!;
        viewModel.SelectedProfile = Option(viewModel, CleanupProfileIds.Standard);
        viewModel.Items.Last(i => i.IsSelected).IsSelected = false;
        viewModel.SaveSelectionAs("Second");
        var ticks = Ticked(viewModel);

        viewModel.DeleteProfileConfirmed(first);

        Assert.Equal("Second", viewModel.SelectedProfile?.Name);
        Assert.Equal(ticks, Ticked(viewModel));
        Assert.False(viewModel.IsSelectionModified);
    }

    [Fact]
    public void Deleting_asks_first_and_a_refusal_keeps_the_profile()
    {
        var settings = CreateSettings();
        var viewModel = Create(settings);
        viewModel.Items.First(i => i.IsSelected).IsSelected = false;
        viewModel.SaveSelectionAs("Weekly");
        var weekly = viewModel.SelectedProfile!;

        // Headless runs answer every question with no.
        viewModel.DeleteProfileCommand.Execute(weekly);

        Assert.Contains(viewModel.ProfileOptions, o => o.Id == weekly.Id);
        Assert.Contains(StoreOf(settings).All(), p => p.Id == weekly.Id);
    }

    [Fact]
    public void Built_ins_have_no_delete_button()
    {
        var settings = CreateSettings();
        var viewModel = Create(settings);

        var builtIns = viewModel.ProfileOptions.Where(o => o.IsBuiltIn).Select(o => o.Id).ToList();
        Assert.Equal([CleanupProfileIds.Standard, CleanupProfileIds.Thorough], builtIns);

        foreach (var option in viewModel.ProfileOptions.Where(o => o.IsBuiltIn).ToList())
        {
            viewModel.DeleteProfileConfirmed(option);
            viewModel.DeleteProfileCommand.Execute(option);
        }

        Assert.Equal(builtIns, viewModel.ProfileOptions.Where(o => o.IsBuiltIn).Select(o => o.Id).ToList());
    }

    [Fact]
    public void Restoring_the_default_selection_means_choosing_Standard()
    {
        var settings = CreateSettings();
        var viewModel = Create(settings);
        viewModel.SelectedProfile = Option(viewModel, CleanupProfileIds.Thorough);

        viewModel.RestoreDefaultSelectionCommand.Execute(null);

        Assert.Equal(CleanupProfileIds.Standard, viewModel.SelectedProfile?.Id);
        Assert.Equal(Expected(viewModel, CleanupProfileIds.Standard, settings), Ticked(viewModel));
    }

    [Fact]
    public void Restoring_the_default_selection_undoes_a_hand_made_change()
    {
        var viewModel = Create(CreateSettings());
        var row = viewModel.Items.First(i => i.IsSelected);
        row.IsSelected = false;
        Assert.True(viewModel.IsSelectionModified);

        viewModel.RestoreDefaultSelectionCommand.Execute(null);

        Assert.True(row.IsSelected);
        Assert.False(viewModel.IsSelectionModified);
    }

    [Fact]
    public void The_recycle_bin_is_not_ticked_by_a_built_in_profile()
    {
        var viewModel = Create(CreateSettings());
        var bin = Find(viewModel, "recycle-bin");
        bin.IsSelected = true;

        viewModel.RestoreDefaultSelectionCommand.Execute(null);

        Assert.False(bin.IsSelected);
    }

    private static CleanupItemViewModel Find(CleanupViewModel viewModel, string targetId) =>
        viewModel.Items.First(i => i.Target.Id == targetId);
}
