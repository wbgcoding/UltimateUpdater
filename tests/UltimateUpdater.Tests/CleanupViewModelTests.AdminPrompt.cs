using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

public partial class CleanupViewModelTests
{
    private static CleanupViewModel CreateWithHelper()
    {
        // An elevated test runner would otherwise skip the prompt.
        ElevationService.IsElevatedForTest.Value = false;
        var logging = new LoggingService();
        var viewModel = new CleanupViewModel(
            new CleanupService(logging), logging, CreateSettings(), elevated: new ElevatedHost(logging));
        WpfHarness.WaitForCleanupCatalog(viewModel);

        foreach (var item in viewModel.Items)
            item.IsSelected = false;

        return viewModel;
    }

    [Fact]
    public async Task Admin_prompt_lists_only_ticked_admin_rows()
    {
        var viewModel = CreateWithHelper();
        LocalizationService.Instance.Apply("en");

        var admin = viewModel.Items.Where(i => i.NeedsElevation).Take(2).ToList();
        var plain = viewModel.Items.First(i => !i.NeedsElevation);
        var unticked = viewModel.Items.Where(i => i.NeedsElevation).Skip(2).First();
        foreach (var item in admin)
            item.IsSelected = true;
        plain.IsSelected = true;

        string? shown = null;
        viewModel.AdminConfirmOverride = (_, body) =>
        {
            shown = body;
            return false;
        };

        var declined = await viewModel.EnsureElevationAsync(CancellationToken.None);

        Assert.True(declined);
        Assert.NotNull(shown);
        Assert.StartsWith("These ticked areas need admin rights", shown);
        Assert.Contains($"{admin[0].Title}, {admin[1].Title}", shown);
        Assert.DoesNotContain(plain.Title, shown);
        Assert.DoesNotContain(unticked.Title, shown);
    }

    [Fact]
    public async Task Admin_prompt_names_six_rows_and_counts_the_rest()
    {
        var viewModel = CreateWithHelper();
        LocalizationService.Instance.Apply("en");

        var admin = viewModel.Items.Where(i => i.NeedsElevation).ToList();
        Assert.True(admin.Count > 6, "the catalogue needs more than six admin rows for this check");
        foreach (var item in admin)
            item.IsSelected = true;

        var body = viewModel.BuildAdminBody();

        Assert.Contains(admin[5].Title, body);
        Assert.DoesNotContain(admin[6].Title, body);
        Assert.Contains($"and {admin.Count - 6} more", body);

        await Task.CompletedTask;
    }

    [Fact]
    public async Task No_admin_prompt_without_a_ticked_admin_row()
    {
        var viewModel = CreateWithHelper();
        viewModel.Items.First(i => !i.NeedsElevation).IsSelected = true;

        var asked = false;
        viewModel.AdminConfirmOverride = (_, _) =>
        {
            asked = true;
            return false;
        };

        var declined = await viewModel.EnsureElevationAsync(CancellationToken.None);

        Assert.False(declined);
        Assert.False(asked);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void Admin_prompt_text_has_no_double_space(string language)
    {
        var viewModel = CreateWithHelper();
        try
        {
            LocalizationService.Instance.Apply(language);
            foreach (var item in viewModel.Items.Where(i => i.NeedsElevation))
                item.IsSelected = true;

            var body = viewModel.BuildAdminBody();

            Assert.DoesNotContain("  ", body);
            Assert.DoesNotContain("  ", LocalizationService.Instance["CleanupAdminBodyMore"]);
        }
        finally
        {
            LocalizationService.Instance.Apply("en");
        }
    }
}
