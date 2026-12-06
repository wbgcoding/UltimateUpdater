using UltimateUpdater.Services.Platform;
using System.Runtime.InteropServices;
using System.Reflection;
using UltimateUpdater.Models;

namespace UltimateUpdater.Tests;

/// <summary>
/// <see cref="WindowsUpdateSource.Install"/> against a scripted Windows Update API: what an update that is
/// no longer in the offer means, and which update row the scan may show at all.
/// </summary>
public class WindowsUpdateInstallTests
{
    private const string Offer = "IsInstalled=0 and IsHidden=0";
    private const string Installed = "IsInstalled=1";
    private const string Guid1 = "f810c1cb-e548-4194-990e-7334879ceda0";

    private static UpdateItem Row(string guid, int revision = 1) => new()
    {
        Id = $"{guid}:{revision}",
        SourceId = "windowsupdate",
        Category = UpdateCategory.SystemAndDrivers,
        Name = "Some update " + guid[..4],
    };

    private static WindowsUpdateSource SourceOver(FakeWindowsUpdateApi api, TimeProvider? time = null) =>
        new(new LoggingService(), api, time ?? TimeProvider.System);

    [Fact]
    public void An_update_that_left_the_offer_but_is_installed_counts_as_success()
    {
        var api = new FakeWindowsUpdateApi();
        api.Offer(Offer);
        api.Offer(Installed, (Guid1, 1));
        var progress = new RecordingProgress();

        SourceOver(api).Install(Row(Guid1), progress, CancellationToken.None);

        Assert.Equal([Offer, Installed], api.SearchCriteria);
        Assert.Empty(api.Calls);
        var last = progress.Reports[^1];
        Assert.Equal(100, last.PercentComplete);
        Assert.False(last.RebootRequired);
    }

    [Fact]
    public void The_installed_lookups_ask_the_local_datastore_only()
    {
        var api = new FakeWindowsUpdateApi();
        api.Offer(Offer);
        api.Offer(Installed, (Guid1, 1));

        SourceOver(api).Install(Row(Guid1), new RecordingProgress(), CancellationToken.None);
        SourceOver(api).ReadInstalledIds(CancellationToken.None);

        Assert.Equal([Installed, Installed], api.OfflineSearches);
        Assert.Equal([Offer, Installed, Installed], api.SearchCriteria);
    }

    [Fact]
    public void An_older_installed_revision_is_not_the_update_the_row_asked_for()
    {
        var api = new FakeWindowsUpdateApi();
        api.Offer(Offer);
        api.Offer(Installed, (Guid1, 1));

        // The row was scanned at revision 2; revision 1 on the PC is the previous state of the update.
        var row = Row(Guid1, 2);
        var ex = Assert.Throws<InvalidOperationException>(() =>
            SourceOver(api).Install(row, new RecordingProgress(), CancellationToken.None));

        Assert.Contains("is no longer offered", ex.Message);
    }

    [Fact]
    public void A_newer_installed_revision_counts_as_the_update_being_installed()
    {
        var api = new FakeWindowsUpdateApi();
        api.Offer(Offer);
        api.Offer(Installed, (Guid1, 3));
        var progress = new RecordingProgress();

        SourceOver(api).Install(Row(Guid1, 2), progress, CancellationToken.None);

        Assert.Equal(100, progress.Reports[^1].PercentComplete);
        Assert.Empty(api.Calls);
    }

    [Fact]
    public void An_update_absent_from_the_offer_and_the_installed_list_keeps_the_no_longer_offered_error()
    {
        var api = new FakeWindowsUpdateApi();
        api.Offer(Offer);
        api.Offer(Installed, ("11111111-1111-1111-1111-111111111111", 1));

        var ex = Assert.Throws<InvalidOperationException>(() =>
            SourceOver(api).Install(Row(Guid1), new RecordingProgress(), CancellationToken.None));

        Assert.Contains("is no longer offered", ex.Message);
        Assert.Empty(api.Calls);
    }

    [Fact]
    public void A_failing_installed_lookup_keeps_the_no_longer_offered_error()
    {
        var api = new FakeWindowsUpdateApi();
        api.Offer(Offer);
        api.FailSearch(Installed, new InvalidOperationException("Windows Update search failed."));

        var ex = Assert.Throws<InvalidOperationException>(() =>
            SourceOver(api).Install(Row(Guid1), new RecordingProgress(), CancellationToken.None));

        Assert.Contains("is no longer offered", ex.Message);
    }

    [Fact]
    public void An_offered_update_is_downloaded_and_installed_without_asking_the_installed_list()
    {
        var api = new FakeWindowsUpdateApi { OnInstall = (_, _) => new WuInstallOutcome(true) };
        api.Offer(Offer, (Guid1, 3));
        var progress = new RecordingProgress();

        SourceOver(api).Install(Row(Guid1), progress, CancellationToken.None);

        Assert.Equal([Offer], api.SearchCriteria);
        Assert.Equal(["eula:" + Guid1, "download:" + Guid1, "install:" + Guid1], api.Calls);
        Assert.True(progress.Reports[^1].RebootRequired);
        Assert.Equal(100, progress.Reports[^1].PercentComplete);
    }

    [Fact]
    public void A_cancellation_before_the_download_stops_the_install()
    {
        var api = new FakeWindowsUpdateApi();
        api.Offer(Offer, (Guid1, 1));
        using var cts = new CancellationTokenSource();
        api.OnDownload = (_, _) => cts.Cancel();

        Assert.Throws<OperationCanceledException>(() =>
            SourceOver(api).Install(Row(Guid1), new RecordingProgress(), cts.Token));

        Assert.DoesNotContain("install:" + Guid1, api.Calls);
    }

    [Fact]
    public void Offered_rows_whose_guid_is_installed_are_dropped_from_the_scan()
    {
        var offered = new List<UpdateItem> { Row(Guid1), Row("22222222-2222-2222-2222-222222222222", 7) };
        var installed = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { [Guid1.ToUpperInvariant()] = 1 };

        var kept = WindowsUpdateSource.DropInstalled(offered, installed, out var dropped);

        Assert.Single(dropped);
        Assert.Equal($"{Guid1}:1", dropped[0].Id);
        Assert.Single(kept);
        Assert.Equal("22222222-2222-2222-2222-222222222222:7", kept[0].Id);
    }

    /// <summary>Defender definitions keep their GUID and raise the revision: the new one must stay offered.</summary>
    [Fact]
    public void A_newer_revision_of_an_installed_guid_stays_offered()
    {
        var offered = new List<UpdateItem> { Row(Guid1, 200) };
        var installed = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { [Guid1] = 199 };

        var kept = WindowsUpdateSource.DropInstalled(offered, installed, out var dropped);

        Assert.Empty(dropped);
        Assert.Single(kept);
    }

    [Fact]
    public void With_nothing_installed_every_offered_row_is_kept()
    {
        var offered = new List<UpdateItem> { Row(Guid1) };

        var kept = WindowsUpdateSource.DropInstalled(offered, new Dictionary<string, int>(), out var dropped);

        Assert.Empty(dropped);
        Assert.Same(offered, kept);
    }

    [Fact]
    public void A_wrapped_E_POINTER_from_the_download_reads_as_the_explained_lost_track_text()
    {
        var api = new FakeWindowsUpdateApi();
        api.Offer(Offer, (Guid1, 1));
        api.OnDownload = (_, _) => throw new TargetInvocationException(
            new NullReferenceException("Ungültiger Zeiger (0x80004003 (E_POINTER))"));

        var error = Assert.Throws<COMException>(() =>
            SourceOver(api).Install(Row(Guid1), new RecordingProgress(), CancellationToken.None));

        Assert.Equal(ComLateBound.PointerError, error.HResult);
        var explanation = InstallErrorExplainer.Explain("windowsupdate", error.Message);
        Assert.NotNull(explanation);
        Assert.Equal("InstallErrorWuLostTrackWhat", explanation!.WhatHappenedKey);
        Assert.Equal("InstallErrorWuLostTrackNow", explanation.WhatNowKey);
        Assert.True(explanation.UseAsRowText);
        Assert.DoesNotContain("target of an invocation", error.Message);
    }

    [Fact]
    public void A_late_bound_call_that_fails_with_a_pointer_error_surfaces_as_a_COM_error()
    {
        var error = Assert.Throws<COMException>(() => ComLateBound.Invoke(new PointerFailure(), "Begin"));

        Assert.Equal(ComLateBound.PointerError, error.HResult);
        Assert.Contains("0x80004003", error.Message);
    }

    [Fact]
    public void A_late_bound_call_that_fails_otherwise_surfaces_the_inner_error_not_the_wrapper()
    {
        Assert.Throws<InvalidOperationException>(() => ComLateBound.Invoke(new OtherFailure(), "Begin"));
    }

    private sealed class PointerFailure
    {
        public object Begin() => throw new NullReferenceException();
    }

    private sealed class OtherFailure
    {
        public object Begin() => throw new InvalidOperationException("boom");
    }
}
