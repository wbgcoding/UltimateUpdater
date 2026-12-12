using System.Reflection;
using System.Runtime.InteropServices;
using UltimateUpdater.Models;
using UltimateUpdater.Services.Platform;
using static UltimateUpdater.Services.Platform.ComLateBound;

namespace UltimateUpdater.Services.Sources.Windows;

public sealed partial class WindowsUpdateSource
{
    /// <summary>How long one install search is reused. One batch of installs runs back to back, so a short
    /// window covers it without a hook into the worker; the search itself took 20 to 90 s per update in
    /// real logs, and the install lane starts every item of a batch within seconds of the last.</summary>
    internal static readonly TimeSpan SearchCacheLifetime = TimeSpan.FromMinutes(5);

    /// <summary>Installs of this source never overlap (the worker's install lane, and the one system-wide
    /// Windows Update installer), and the cached search owns COM objects an overlapping install must not
    /// see released, so the whole install is one critical section.</summary>
    private readonly SemaphoreSlim _installGate = new(1, 1);

    /// <summary>The install search kept for the next item of the batch, with the moment it was made.</summary>
    private (DateTimeOffset At, IWuSearchResult Result)? _searchCache;

    /// <summary>An install search given up on (limit or Stop) that is still blocked inside Windows Update.</summary>
    private volatile Task<IWuSearchResult>? _abandonedInstallSearch;

    public Task InstallAsync(UpdateItem item, IProgress<Models.InstallProgress> progress, CancellationToken cancellationToken)
    {
        if (!ElevationService.IsElevated)
            throw new InvalidOperationException("Windows Update installs require elevation.");

        return Task.Run(() => Install(item, progress, cancellationToken), cancellationToken);
    }

    /// <summary>orcSucceeded, the only result code that means this update is installed.</summary>
    private const int OperationResultSucceeded = 2;

    /// <summary>orcSucceededWithErrors; an AGGREGATE verdict over the batch, not a per-update one.</summary>
    private const int OperationResultSucceededWithErrors = 3;

    /// <summary>Internal so a test can drive the install logic through a fake <see cref="IWindowsUpdateApi"/>;
    /// the public path is <see cref="InstallAsync"/>, which insists on elevation first.</summary>
    internal void Install(UpdateItem item, IProgress<Models.InstallProgress> progress, CancellationToken cancellationToken)
    {
        _installGate.Wait(cancellationToken);
        try
        {
            InstallLocked(item, progress, cancellationToken);
        }
        catch (Exception ex) when (ex is TargetInvocationException or NullReferenceException)
        {
            // A late-bound call that failed inside Windows Update: the caller sees the COM error, not the wrapper.
            throw AsComError(ex);
        }
        catch (WuOperationStillRunningException)
        {
            // The agent still works on the update the cached search handed out. The next install of the batch
            // must not reuse that search: it searches afresh and sees the state the agent ends up in. The old
            // result is dropped without being disposed, the background job still holds its COM objects and
            // the finalizers release them once it ends.
            _searchCache = null;
            throw;
        }
        finally
        {
            _installGate.Release();
        }
    }

    private void InstallLocked(UpdateItem item, IProgress<Models.InstallProgress> progress, CancellationToken cancellationToken)
    {
        var wantedUpdateId = ExtractUpdateId(item.Id);

        // One search serves every update of a batch (see SearchForInstall). Windows Update re-evaluates
        // continuously, so the revision it reports can differ from the one the scan saw a moment ago without
        // the update actually being gone (WindowsUpdateMatching). Matching stays on the GUID alone; only its
        // absence means the update is gone from the offer.
        var search = SearchForInstall(forceFresh: false, cancellationToken, out var fromCache);
        var chosenRevision = PickRevision(search, wantedUpdateId);

        // A miss in a REUSED search may only mean the offer changed since it ran: look again once, fresh.
        // A miss in a search that was just made is final.
        if (chosenRevision is null && fromCache)
        {
            _logging.Info($"windowsupdate: '{wantedUpdateId}' is not in the cached search, searching again.");
            search = SearchForInstall(forceFresh: true, cancellationToken, out _);
            chosenRevision = PickRevision(search, wantedUpdateId);
        }

        if (chosenRevision is null)
        {
            // Gone from the offer is not always a failure: an update that finished a moment ago (an earlier
            // run, a stale row, another tool) is simply installed, which is what the user wanted.
            if (IsAlreadyInstalled(wantedUpdateId, ExtractRevision(item.Id), cancellationToken))
            {
                _logging.Info($"windowsupdate: '{wantedUpdateId}' is already installed, nothing to do.");
                progress.Report(new Models.InstallProgress { PercentComplete = 100, StatusText = item.Name });
                return;
            }

            throw new InvalidOperationException($"Update '{item.Id}' is no longer offered.");
        }

        var scannedRevision = ExtractRevision(item.Id);
        if (chosenRevision != scannedRevision)
        {
            _logging.Info(
                $"windowsupdate: '{wantedUpdateId}' moved from revision {scannedRevision} " +
                $"to {chosenRevision} between scan and install, installing the current revision.");
        }

        var chosen = search.Updates.First(c =>
            string.Equals(c.UpdateId, wantedUpdateId, StringComparison.OrdinalIgnoreCase)
            && c.Revision == chosenRevision);

        _api.AcceptEula(chosen);

        cancellationToken.ThrowIfCancellationRequested();
        progress.Report(new Models.InstallProgress { PercentComplete = 10, StatusText = item.Name });

        _api.Download(chosen, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        progress.Report(new Models.InstallProgress { PercentComplete = 60, StatusText = item.Name });

        var outcome = _api.Install(chosen, cancellationToken);

        progress.Report(new Models.InstallProgress
        {
            PercentComplete = 100,
            StatusText = item.Name,
            RebootRequired = outcome.RebootRequired,
        });
    }

    private static int? PickRevision(IWuSearchResult search, string wantedUpdateId) =>
        WindowsUpdateMatching.PickInstallTarget(wantedUpdateId, search.Updates.Select(c => (c.UpdateId, c.Revision)).ToList());

    /// <summary>
    /// The install search, reused for <see cref="SearchCacheLifetime"/> so a batch of updates pays for ONE
    /// search instead of one per update. The cache owns the result (and its COM objects): they are released
    /// when a fresh search replaces them, never while an install can still hold an update from them
    /// (<see cref="_installGate"/>). A failing search leaves the old cache as it was.
    /// </summary>
    private IWuSearchResult SearchForInstall(bool forceFresh, CancellationToken cancellationToken, out bool fromCache)
    {
        var now = _time.GetUtcNow();
        if (!forceFresh && _searchCache is { } cached && now - cached.At < SearchCacheLifetime)
        {
            fromCache = true;
            return cached.Result;
        }

        var fresh = BoundedInstallSearch(cancellationToken);
        var previous = _searchCache;
        _searchCache = (now, fresh);
        previous?.Result.Dispose();

        fromCache = false;
        return fresh;
    }

    /// <summary>
    /// The install search with the scan's limit: the COM call cannot be interrupted and hangs while Windows is
    /// servicing itself, so it runs on its own task and the wait ends on <see cref="SearchTimeout"/> or Stop.
    /// A search given up on keeps running in Windows; it is remembered (its result released when it returns) and
    /// no second one starts beside it, the install answers "busy" instead. The search cache is not touched.
    /// </summary>
    private IWuSearchResult BoundedInstallSearch(CancellationToken cancellationToken)
    {
        if (_abandonedInstallSearch is { IsCompleted: false })
        {
            _logging.Warn("windowsupdate: the previous install search is still waiting on Windows; not starting another.");
            throw new WindowsUpdateBusyException(SearchTimeout);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var search = Task.Run(() => _api.Search(SearchCriteria, cancellationToken), CancellationToken.None);
        try
        {
            return search.WaitAsync(SearchTimeout, cancellationToken).GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is TimeoutException || (ex is OperationCanceledException && !search.IsCompleted))
        {
            _abandonedInstallSearch = search;
            _ = search.ContinueWith(t =>
            {
                if (t.IsCompletedSuccessfully)
                    t.Result.Dispose();
                else
                    _ = t.Exception;
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

            if (ex is TimeoutException)
            {
                _logging.Warn($"windowsupdate: the install search got no answer after {SearchTimeout.TotalMinutes:0} min; Windows is probably busy servicing. Given up.");
                throw new WindowsUpdateBusyException(SearchTimeout);
            }

            throw;
        }
    }

    /// <summary>Whether Windows Update itself lists the update as installed at the wanted revision or a newer one
    /// (an older installed revision of the same GUID is not the update the row asked for). A row without a
    /// revision falls back to the GUID alone. A search that fails here is not an answer: it counts as "not
    /// installed" so the caller keeps its original failure.</summary>
    private bool IsAlreadyInstalled(string updateId, int? wantedRevision, CancellationToken cancellationToken)
    {
        try
        {
            using var installed = _api.Search(InstalledCriteria, cancellationToken, offline: true);
            return WindowsUpdateMatching.PickInstallTarget(
                updateId, installed.Updates.Select(c => (c.UpdateId, c.Revision)).ToList()) is { } installedRevision
                && (wantedRevision is not { } wanted || installedRevision >= wanted);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            _logging.Warn($"windowsupdate: could not check whether '{updateId}' is already installed: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// IUpdateInstaller.IsBusy means the shared, system-wide Windows Update installer object is already
    /// running someone else's job; starting our own Install on top of that fails outright instead of
    /// queuing behind it (matches a real-world "result code 5" report). Five 15-second backoffs before giving
    /// up: long enough for a short-lived system scan, short enough not to hang a queued batch forever.
    /// </summary>
    internal static void WaitWhileBusy(object installer, CancellationToken cancellationToken)
    {
        const int maxAttempts = 5;
        for (var attempt = 0; attempt < maxAttempts && GetProperty(installer, "IsBusy") is true; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // WaitHandle.WaitOne, not Thread.Sleep: a Stop during this wait must not sit unnoticed for
            // up to the full 15 seconds; WaitOne returns the moment the token is signalled.
            cancellationToken.WaitHandle.WaitOne(TimeSpan.FromSeconds(15));
            cancellationToken.ThrowIfCancellationRequested();
        }

        if (GetProperty(installer, "IsBusy") is true)
            throw new InvalidOperationException("Windows Update is still busy with another operation.");
    }

    /// <summary>
    /// The batch verdict alone is not an answer for the ONE update in it: every code except
    /// orcSucceededWithErrors would otherwise be thrown as a bare number with no HRESULT. So
    /// <c>GetUpdateResult(0)</c> (the one update actually in the collection) is read for EVERY code short
    /// of orcSucceeded, and its own result code plus HRESULT are what the exception reports. The code's
    /// English name is spelled out in the exception text itself; that text stays English end to end
    /// (raw text and exceptions stay English); InstallErrorExplainer builds the translated summary line
    /// from this same text.
    /// </summary>
    internal static void VerifySucceeded(object? operationResult, ComScope com, string stage)
    {
        var resultCode = Convert.ToInt32(GetProperty(operationResult, "ResultCode") ?? 0);
        if (resultCode == OperationResultSucceeded)
            return;

        object? single;
        try
        {
            // Exactly one update was added to the collection, so index 0 is it.
            single = com.Track(Invoke(operationResult!, "GetUpdateResult", 0));
        }
        catch (COMException)
        {
            single = null;
        }

        if (single is null)
        {
            throw new InvalidOperationException(
                $"Windows Update {stage} returned result code {resultCode} ({ResultCodeName(resultCode)}).");
        }

        var singleCode = Convert.ToInt32(GetProperty(single, "ResultCode") ?? 0);
        var hresult = Convert.ToInt32(GetProperty(single, "HResult") ?? 0);

        if (singleCode == OperationResultSucceeded && hresult == 0)
            return;

        throw new InvalidOperationException(
            $"Windows Update {stage} returned result code {singleCode} ({ResultCodeName(singleCode)}), HRESULT 0x{hresult:X8}.");
    }

    /// <summary>WUA's own six install states (orcNotStarted..orcAborted); English, see VerifySucceeded.</summary>
    private static string ResultCodeName(int code) => code switch
    {
        OperationResultSucceeded => "succeeded",
        OperationResultSucceededWithErrors => "succeeded with errors",
        0 => "not started",
        1 => "in progress",
        4 => "failed",
        5 => "aborted",
        _ => "unknown",
    };

}
