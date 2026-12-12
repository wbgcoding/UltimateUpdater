using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

public partial class CleanupViewModelTests
{
    private static void SelectOnly(CleanupViewModel viewModel, params CleanupItemViewModel[] items)
    {
        foreach (var item in viewModel.Items)
            item.IsSelected = false;
        foreach (var item in items)
            item.IsSelected = true;
    }

    private static CleanupItemViewModel RecyclableFileTarget(CleanupViewModel viewModel) =>
        viewModel.Items.First(i => i.Target.Kind is CleanupKind.Directories or CleanupKind.AppCacheSweep
            && !i.Target.NeedsElevation);

    [Fact]
    public void Permanent_texts_are_used_when_the_recycle_setting_is_off()
    {
        var settings = CreateSettings();
        settings.Current.CleanupRecycleInsteadOfDelete = false;
        var viewModel = Create(settings);
        SelectOnly(viewModel, RecyclableFileTarget(viewModel));

        var (headline, warning) = viewModel.BuildConfirmationTexts();

        var loc = LocalizationService.Instance;
        Assert.Equal(string.Format(loc["CleanupConfirmHeadline"], viewModel.SelectedText), headline);
        Assert.Equal(loc["CleanupConfirmWarning"], warning);
    }

    [Theory]
    [InlineData("en", "Delete 2.0 GB permanently?")]
    [InlineData("de", "2,0 GB endgültig löschen?")]
    public void The_confirmation_headline_sizes_follow_the_chosen_language_not_the_windows_one(string language, string expected)
    {
        var previousCulture = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
            LocalizationService.Instance.Apply(language);
            var settings = CreateSettings();
            settings.Current.CleanupRecycleInsteadOfDelete = false;
            var viewModel = Create(settings);
            var target = RecyclableFileTarget(viewModel);
            target.Bytes = 2L * 1024 * 1024 * 1024;
            SelectOnly(viewModel, target);

            var (headline, _) = viewModel.BuildConfirmationTexts();

            Assert.Equal(expected, headline);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = previousCulture;
            LocalizationService.Instance.Apply("en");
        }
    }

    [Fact]
    public void Recycle_texts_are_used_when_every_selected_file_target_goes_to_the_recycle_bin()
    {
        var settings = CreateSettings();
        settings.Current.CleanupRecycleInsteadOfDelete = true;
        var viewModel = Create(settings);
        SelectOnly(viewModel, RecyclableFileTarget(viewModel));

        var (headline, warning) = viewModel.BuildConfirmationTexts();

        var loc = LocalizationService.Instance;
        Assert.Equal(string.Format(loc["CleanupConfirmHeadlineRecycle"], viewModel.SelectedText), headline);
        Assert.Equal(loc["CleanupConfirmWarningRecycle"], warning);
    }

    [Fact]
    public void Recycle_texts_stay_when_only_non_file_targets_are_added()
    {
        var settings = CreateSettings();
        settings.Current.CleanupRecycleInsteadOfDelete = true;
        var viewModel = Create(settings);
        var registry = viewModel.Items.First(i => i.Target.Kind == CleanupKind.RegistryCleanup);
        SelectOnly(viewModel, RecyclableFileTarget(viewModel), registry);

        var (_, warning) = viewModel.BuildConfirmationTexts();

        Assert.Equal(LocalizationService.Instance["CleanupConfirmWarningRecycle"], warning);
    }

    [Fact]
    public void Permanent_texts_are_kept_when_a_selected_file_target_needs_elevation()
    {
        var settings = CreateSettings();
        settings.Current.CleanupRecycleInsteadOfDelete = true;
        var viewModel = Create(settings);
        var elevated = viewModel.Items.First(i => i.Target.Kind == CleanupKind.Directories && i.Target.NeedsElevation);
        SelectOnly(viewModel, RecyclableFileTarget(viewModel), elevated);

        var (_, warning) = viewModel.BuildConfirmationTexts();

        Assert.Equal(LocalizationService.Instance["CleanupConfirmWarning"], warning);
    }

    [Fact]
    public void Permanent_texts_are_kept_when_the_recycle_bin_row_is_selected()
    {
        var settings = CreateSettings();
        settings.Current.CleanupRecycleInsteadOfDelete = true;
        var viewModel = Create(settings);
        SelectOnly(viewModel, RecyclableFileTarget(viewModel), Find(viewModel, "recycle-bin"));

        var (_, warning) = viewModel.BuildConfirmationTexts();

        Assert.Equal(LocalizationService.Instance["CleanupConfirmWarning"], warning);
    }

    [Fact]
    public void Permanent_texts_are_kept_for_file_targets_the_recycle_setting_does_not_reach()
    {
        var settings = CreateSettings();
        settings.Current.CleanupRecycleInsteadOfDelete = true;
        var viewModel = Create(settings);
        var pipLeftovers = viewModel.Items.First(i => i.Target.Kind == CleanupKind.PipInstallLeftovers);
        SelectOnly(viewModel, RecyclableFileTarget(viewModel), pipLeftovers);

        var (_, warning) = viewModel.BuildConfirmationTexts();

        Assert.Equal(LocalizationService.Instance["CleanupConfirmWarning"], warning);
    }

    private static CleanupItemViewModel LeftoverRow(CleanupViewModel viewModel) =>
        viewModel.Items.First(i => i.Target.Kind == CleanupKind.LeftoverInstalls);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_selection_of_only_the_leftover_programs_row_says_the_folders_can_be_restored(bool recycleSetting)
    {
        var settings = CreateSettings();
        settings.Current.CleanupRecycleInsteadOfDelete = recycleSetting;
        var viewModel = Create(settings);
        SelectOnly(viewModel, LeftoverRow(viewModel));

        var (headline, warning) = viewModel.BuildConfirmationTexts();

        var loc = LocalizationService.Instance;
        Assert.Equal(loc["CleanupConfirmWarningQuarantine"], warning);
        Assert.DoesNotContain(loc["CleanupConfirmWarning"], warning);
        Assert.Equal(string.Format(loc["CleanupConfirmHeadlineRecycle"], viewModel.SelectedText), headline);
    }

    [Fact]
    public void A_selection_that_adds_a_permanent_delete_to_the_leftover_row_still_warns_about_it()
    {
        var settings = CreateSettings();
        settings.Current.CleanupRecycleInsteadOfDelete = false;
        var viewModel = Create(settings);
        SelectOnly(viewModel, LeftoverRow(viewModel), RecyclableFileTarget(viewModel));

        var (headline, warning) = viewModel.BuildConfirmationTexts();

        var loc = LocalizationService.Instance;
        Assert.StartsWith(loc["CleanupConfirmWarning"], warning);
        Assert.EndsWith(loc["CleanupConfirmWarningQuarantine"], warning);
        Assert.Equal(string.Format(loc["CleanupConfirmHeadline"], viewModel.SelectedText), headline);
    }

    [Fact]
    public void A_permanent_row_beside_the_leftover_row_keeps_the_permanent_warning_even_with_the_recycle_setting_on()
    {
        var settings = CreateSettings();
        settings.Current.CleanupRecycleInsteadOfDelete = true;
        var viewModel = Create(settings);
        SelectOnly(viewModel, LeftoverRow(viewModel), Find(viewModel, "recycle-bin"));

        var (_, warning) = viewModel.BuildConfirmationTexts();

        Assert.StartsWith(LocalizationService.Instance["CleanupConfirmWarning"], warning);
        Assert.EndsWith(LocalizationService.Instance["CleanupConfirmWarningQuarantine"], warning);
    }

    [Fact]
    public void Recycle_rows_beside_the_leftover_row_keep_the_recycle_warning_and_add_the_quarantine_note()
    {
        var settings = CreateSettings();
        settings.Current.CleanupRecycleInsteadOfDelete = true;
        var viewModel = Create(settings);
        SelectOnly(viewModel, LeftoverRow(viewModel), RecyclableFileTarget(viewModel));

        var (_, warning) = viewModel.BuildConfirmationTexts();

        var loc = LocalizationService.Instance;
        Assert.StartsWith(loc["CleanupConfirmWarningRecycle"], warning);
        Assert.EndsWith(loc["CleanupConfirmWarningQuarantine"], warning);
    }

    [Fact]
    public void The_confirmation_detail_names_a_selected_driver_cleanup()
    {
        LocalizationService.Instance.Apply("en");
        var viewModel = Create(CreateSettings());
        var drivers = viewModel.Items.First(i => i.Target.Id == "driver-cleanup");
        SelectOnly(viewModel, drivers);

        var detail = viewModel.BuildConfirmationDetail();

        Assert.Contains(drivers.Title, detail);
    }

    [Fact]
    public void The_confirmation_does_not_promise_bytes_of_an_admin_only_area_without_admin()
    {
        ElevationService.IsElevatedForTest.Value = false;
        LocalizationService.Instance.Apply("en");
        var viewModel = Create(CreateSettings());
        var updates = viewModel.Items.First(i => i.Target.Id == "windows-update-cache");
        var temp = RecyclableFileTarget(viewModel);
        updates.Bytes = 5L * 1024 * 1024 * 1024;
        temp.Bytes = 2L * 1024 * 1024 * 1024;
        SelectOnly(viewModel, updates, temp);

        var detail = viewModel.BuildConfirmationDetail();
        var (headline, _) = viewModel.BuildConfirmationTexts();

        Assert.Contains($"{updates.Title}: {LocalizationService.Instance["CleanupNeedsAdmin"]}", detail);
        Assert.DoesNotContain(ByteSize.Format(updates.Bytes), detail);
        Assert.DoesNotContain(ByteSize.Format(updates.Bytes), headline);
        Assert.Contains(ByteSize.Format(temp.Bytes), headline);
        Assert.Equal(temp.Bytes, viewModel.SelectedBytes);
    }

    [Fact]
    public void The_window_figures_leave_out_an_admin_only_area_without_admin()
    {
        ElevationService.IsElevatedForTest.Value = false;
        LocalizationService.Instance.Apply("en");
        var viewModel = Create(CreateSettings());
        var updates = viewModel.Items.First(i => i.Target.Id == "windows-update-cache");
        var temp = RecyclableFileTarget(viewModel);
        updates.Bytes = 6L * 1024 * 1024 * 1024;
        updates.Files = 40;
        temp.Bytes = 2L * 1024 * 1024 * 1024;
        temp.Files = 3;
        SelectOnly(viewModel, updates, temp);

        Assert.Equal(temp.Bytes, viewModel.SelectedBytes);
        Assert.Equal(
            string.Format(LocalizationService.Instance["CleanupSelectedCount"], 1, viewModel.Items.Count),
            viewModel.SelectedCountText);
        Assert.Equal(string.Format(LocalizationService.Instance["CleanupFileCount"], 3), viewModel.FileCountText);
        Assert.Equal(Math.Clamp(temp.Bytes * 100.0 / viewModel.TotalBytes, 2, 100), viewModel.RingPercent);
        Assert.DoesNotContain(viewModel.TopAreas, a => a.Title == updates.Title);

        SelectOnly(viewModel, updates);

        Assert.Equal(0, viewModel.SelectedBytes);
        Assert.Equal(0, viewModel.RingPercent);
    }

    [Fact]
    public void The_confirmation_counts_an_admin_only_area_when_the_elevated_helper_runs()
    {
        ElevationService.IsElevatedForTest.Value = false;
        LocalizationService.Instance.Apply("en");
        var logging = new LoggingService();
        var elevated = new ElevatedHost(logging);
        elevated.SetRunningForTest(true);
        var viewModel = new CleanupViewModel(new CleanupService(logging), logging, CreateSettings(), elevated: elevated);
        WpfHarness.WaitForCleanupCatalog(viewModel);
        var updates = viewModel.Items.First(i => i.Target.Id == "windows-update-cache");
        updates.Bytes = 5L * 1024 * 1024 * 1024;
        SelectOnly(viewModel, updates);

        Assert.Equal(updates.Bytes, viewModel.SelectedBytes);
        Assert.Equal(
            string.Format(LocalizationService.Instance["CleanupSelectedCount"], 1, viewModel.Items.Count),
            viewModel.SelectedCountText);
        Assert.Contains($"{updates.Title}: {ByteSize.Format(updates.Bytes)}", viewModel.BuildConfirmationDetail());
    }
}
