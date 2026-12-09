using System.IO;
using System.Text;
using System.Text.Json;
using UltimateUpdater.Models;
using UltimateUpdater.Services.BackgroundService;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Elevation;
using UltimateUpdater.Services.Processes;
using UltimateUpdater.ViewModels.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>
/// The hibernation info row: a size and one switch that never takes part in a cleanup run. Nothing here may tick it, count it
/// or let it into an unattended run, and the elevated job behind the switch carries a bool only.
/// </summary>
public class HibernationRowTests
{
    private static CleanupTarget Target() => CleanupCatalog.Build().Single(t => t.Id == "hibernation");

    private static CleanupItemViewModel Row(Action? onSelection = null) => new(Target(), onSelection ?? (() => { }));

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    [Fact]
    public void Never_counts_toward_totals_or_selection()
    {
        var row = Row();
        row.IsScanning = false;
        row.SetHibernation(new HibernationState(true, 6L * 1024 * 1024 * 1024));

        // The figure is shown, yet no total, ticked figure or size cell picks it up.
        Assert.Equal(0, row.Bytes);
        Assert.Equal(0, row.Files);
        Assert.Equal(0, row.SelectedEntryBytes);
        Assert.False(row.IsCheckboxVisible);
        Assert.False(row.HasSizeCell);
        Assert.False(row.ShowsSize);
        Assert.False(row.ShowsNothingFound);
        Assert.True(row.ShowsHibernationPanel);
        Assert.Equal(ByteSize.Format(6L * 1024 * 1024 * 1024), row.HibernationInfoText);

        // Ticked by a profile, select all or a group toggle: it stays unticked.
        row.IsSelected = true;
        Assert.False(row.IsSelected);

        var other = new CleanupItemViewModel(
            CleanupCatalog.Build().First(t => t.Kind == CleanupKind.Directories && CleanupGroups.For(t) == CleanupGroupKey.WindowsMaintenance), () => { });
        var group = new CleanupGroupViewModel(CleanupGroupKey.WindowsMaintenance, [other, row]);
        group.ToggleSelectionCommand.Execute(null);
        Assert.False(row.IsSelected);
        Assert.Equal(0, group.TotalBytes);
        Assert.Equal(0, group.SelectedBytes);
        Assert.DoesNotContain(row, group.Items.Where(i => i.IsSelected));
    }

    [Fact]
    public void Shows_off_as_a_statement_and_flips_the_button()
    {
        var row = Row();
        row.SetHibernation(new HibernationState(true, 1024));
        Assert.Equal(LocalizationService.Instance["CleanupHibernationOff"], row.HibernationButtonText);

        row.SetHibernation(new HibernationState(false, 0));
        Assert.Equal(LocalizationService.Instance["CleanupHibernationIsOff"], row.HibernationInfoText);
        Assert.Equal(LocalizationService.Instance["CleanupHibernationOn"], row.HibernationButtonText);
    }

    [Fact]
    public void Never_in_a_profile_or_headless_run()
    {
        var target = Target();
        var catalog = CleanupCatalog.Build();

        Assert.False(CleanupHeadlessRules.AllowsUnattended(target));
        Assert.DoesNotContain("hibernation", CleanupProfileRules.Resolve(CleanupProfileIds.Standard, catalog, null));
        Assert.DoesNotContain("hibernation", CleanupProfileRules.Resolve(CleanupProfileIds.Thorough, catalog, null));

        // A user profile that names the row (an older or hand-edited file) does not tick it either.
        var user = new CleanupProfile { Id = "user:test", Name = "t", Selection = new Dictionary<string, bool> { ["hibernation"] = true, ["user-temp"] = true } };
        var ticked = CleanupProfileRules.Resolve(user.Id, catalog, user);
        Assert.DoesNotContain("hibernation", ticked);
        Assert.Contains("user-temp", ticked);

        Assert.False(target.DefaultEnabled);
        Assert.False(target.NeedsElevation);
        Assert.Empty(target.Directories);
        Assert.Empty(target.Files);
        Assert.Empty(target.CleanCommands);
    }

    [Fact]
    public void The_worker_maps_only_a_bool_to_fixed_arguments()
    {
        Assert.Equal(["/hibernate", "on"], HibernationWorker.ArgumentsFor(Json("true")));
        Assert.Equal(["/hibernate", "off"], HibernationWorker.ArgumentsFor(Json("false")));

        // Anything else on the pipe is refused: no string, number, object or array becomes an argument.
        foreach (var hostile in new[] { "\"off\"", "\"/hibernate off & calc\"", "1", "0", "null", "{\"enable\":true}", "[true]", "{}" })
            Assert.Null(HibernationWorker.ArgumentsFor(Json(hostile)));
    }

    [Theory]
    [InlineData("true", 0, true, "on")]
    [InlineData("false", 0, true, "off")]
    [InlineData("false", 1, false, "off")]
    public async Task The_job_runs_powercfg_once_and_reports_the_outcome(string payload, int exitCode, bool success, string position)
    {
        var calls = new List<string>();
        HibernationWorker.PowercfgForTest.Value = arguments =>
        {
            calls.Add(string.Join(' ', arguments));
            return Task.FromResult(new ProcessResult(exitCode, string.Empty, string.Empty));
        };

        var lines = await RunJobAsync(Json(payload));

        Assert.Equal([$"/hibernate {position}"], calls);
        var result = Assert.Single(lines, l => l.Type == "result");
        Assert.Equal(success, result.Success);
        Assert.Equal("done", lines[^1].Type);
    }

    [Fact]
    public async Task A_payload_that_is_not_a_bool_runs_nothing_and_fails()
    {
        var calls = 0;
        HibernationWorker.PowercfgForTest.Value = _ =>
        {
            calls++;
            return Task.FromResult(new ProcessResult(0, string.Empty, string.Empty));
        };

        var lines = await RunJobAsync(Json("\"off\""));

        Assert.Equal(0, calls);
        Assert.False(Assert.Single(lines, l => l.Type == "result").Success);
    }

    [Fact]
    public void The_kind_is_known_to_the_worker_and_never_exclusive()
    {
        Assert.True(ElevatedWorker.IsRecognizedKind("cleanup-hibernation"));
        Assert.False(ElevatedWorker.IsRecognizedKind("cleanup-hibernation-x"));

        // The wire field never decides: a job claiming to be exclusive is still read by its kind.
        foreach (var claimed in new[] { true, false })
            Assert.False(ElevatedWorker.IsExclusiveJob(new ElevatedJob { Id = "1", Kind = "cleanup-hibernation", Exclusive = claimed, Payload = Json("true") }));
    }

    [Fact]
    public void A_worker_started_by_the_service_refuses_the_kind()
    {
        var scope = new ServiceAdminScope { Updates = true, CleanupRowIds = ["hibernation"] };
        Assert.False(ViaServiceGate.Allows("cleanup-hibernation", Json("true"), scope, out var reason));
        Assert.False(string.IsNullOrEmpty(reason));
    }

    [Fact]
    public void The_file_size_comes_from_the_directory_entry_and_a_missing_file_is_zero()
    {
        var folder = TestTempRun.Create("wu-hiber-");
        try
        {
            var file = Path.Combine(folder, "hiberfil.sys");
            File.WriteAllBytes(file, new byte[12345]);

            Assert.Equal(12345, HibernationInfo.FileSize(file));
            Assert.Equal(0, HibernationInfo.FileSize(Path.Combine(folder, "missing.sys")));
        }
        finally
        {
            TempTreeCleanup.Delete(folder);
        }
    }

    private static async Task<List<InstallProgressMessage>> RunJobAsync(JsonElement payload)
    {
        using var stream = new MemoryStream();
        await using (var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true })
        {
            await HibernationWorker.RunJobAsync(payload, writer, "job", new LoggingService(), CancellationToken.None);
        }

        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        var text = Encoding.UTF8.GetString(stream.ToArray());
        return text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => JsonDocument.Parse(line).RootElement.GetProperty("payload").Deserialize<InstallProgressMessage>(options)!)
            .ToList();
    }
}
