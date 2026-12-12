using System.Text.Json;
using System.Threading;
using UltimateUpdater.Models;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Elevation;

namespace UltimateUpdater.Services.BackgroundService;

/// <summary>
/// The app's side of the protected service config: builds what the settings call for, compares its hash with the one
/// last written, and when the service is the route and the two differ sends ONE "service-config" job to the elevated
/// helper (one Windows prompt). Called when the settings window or an editor is done, after the service was set
/// up, and when the edits in an open settings window pause (<see cref="PushAfterEditAsync"/>), never at app start
/// without a change. A declined or failed prompt pushes nothing: the service keeps its old config and
/// <see cref="Pending"/> stays true until a later explicit try works (edits do not ask again meanwhile).
/// </summary>
internal sealed class ServiceConfigWriter(
    SettingsService settings, ElevatedHost? elevated, LoggingService logging, Func<bool> serviceRouteActive,
    Func<ServiceConfig>? build = null, Func<ServiceConfig, Task<bool>>? send = null, TimeSpan? editQuietPeriod = null,
    Func<bool>? unattended = null)
{
    /// <summary>How long the settings must stay unchanged before an edit is pushed, so the Windows prompt does not
    /// open while the user is still choosing a day, a time and a profile.</summary>
    internal static readonly TimeSpan DefaultEditQuietPeriod = TimeSpan.FromSeconds(4);

    /// <summary>Message shown beside the service switch while changes wait for the Windows prompt.</summary>
    internal const string PendingTextKey = "ServiceConfigPending";

    /// <summary>The button that repeats the push.</summary>
    internal const string ApplyTextKey = "ServiceConfigApply";

    private static readonly JsonSerializerOptions WireJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private int _busy;
    private int _again;

    /// <summary>True when the last build differs from what the service holds and the push did not happen.</summary>
    internal bool Pending { get; private set; }

    /// <summary>Raised after <see cref="Pending"/> changed, on a pool thread.</summary>
    internal event Action? PendingChanged;

    private CancellationTokenSource? _editWait;

    /// <summary>Set when a push that the edit path started failed (prompt declined): further edits do not ask again,
    /// only an explicit push (window closed, the apply button, the service set up) does.</summary>
    private volatile bool _editPushBlocked;

    private bool Unattended => (unattended ?? (() => UltimateUpdater.App.IsUnattended))();

    /// <summary>
    /// Called on every settings change: after the edits stop for <see cref="DefaultEditQuietPeriod"/> the config is
    /// pushed if it differs from what the service holds, so a plan added in the settings window reaches the service
    /// then and not only when the window closes or the app starts again. A settings change that leaves the config as it
    /// is costs one comparison and no prompt.
    /// </summary>
    internal Task PushAfterEditAsync()
    {
        if ((elevated is null && send is null) || Unattended || _editPushBlocked)
            return Task.CompletedTask;

        var wait = new CancellationTokenSource();
        Interlocked.Exchange(ref _editWait, wait)?.Cancel();
        return PushAfterQuietAsync(wait.Token);
    }

    private async Task PushAfterQuietAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(editQuietPeriod ?? DefaultEditQuietPeriod, token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!_editPushBlocked)
            await PushGuardedAsync();
    }

    /// <summary>An explicit push (window closed, apply button, service set up): asks again even after a declined prompt.</summary>
    internal Task PushIfChangedAsync()
    {
        _editPushBlocked = false;
        return PushGuardedAsync();
    }

    /// <summary>Pushes when needed; a call during a push runs once more afterwards so a late change is not lost.</summary>
    private async Task PushGuardedAsync()
    {
        if ((elevated is null && send is null) || Unattended)
            return;

        if (Interlocked.Exchange(ref _busy, 1) == 1)
        {
            Volatile.Write(ref _again, 1);
            return;
        }

        try
        {
            do
            {
                Volatile.Write(ref _again, 0);
                await PushOnceAsync();
            }
            while (Volatile.Read(ref _again) == 1);
        }
        finally
        {
            Volatile.Write(ref _busy, 0);
        }
    }

    private async Task PushOnceAsync()
    {
        if (!serviceRouteActive())
        {
            SetPending(false);
            return;
        }

        var config = await Task.Run(build ?? BuildFromSettings);
        var hash = ServiceConfigBuilder.Hash(config);
        if (string.Equals(hash, settings.Current.Automation.ServiceConfigHash, StringComparison.Ordinal))
        {
            SetPending(false);
            return;
        }

        // An empty config on a machine that never had one is nothing to push (no prompt for an empty file).
        if (ServiceConfigValidator.IsEmpty(config) && settings.Current.Automation.ServiceConfigHash is null)
        {
            SetPending(false);
            return;
        }

        if (!await SendAsync(config))
        {
            logging.Warn("The service config was not updated; the service keeps the old one.");
            _editPushBlocked = true;
            SetPending(true);
            return;
        }

        _editPushBlocked = false;
        settings.Current.Automation.ServiceConfigHash = hash;
        settings.Save();
        SetPending(false);
    }

    private async Task<bool> SendAsync(ServiceConfig config)
    {
        if (send is not null)
            return await send(config);

        var success = false;
        var reachedDone = false;

        bool OnLine(string line)
        {
            InstallProgressMessage? message = null;
            try
            {
                message = JsonSerializer.Deserialize<InstallProgressMessage>(line, WireJson);
            }
            catch (JsonException)
            {
                // a malformed worker line is ignored, never fatal
            }

            switch (message?.Type)
            {
                case "done":
                    reachedDone = true;
                    return false;
                case "log":
                    logging.Info($"worker: {message.Status}");
                    break;
                case "result":
                    success = message.Success;
                    break;
            }

            return true;
        }

        var ran = await elevated!.RunAsync(
            ServiceWorker.ConfigKind, JsonSerializer.SerializeToElement(config, ServiceConfigValidator.Json), OnLine, CancellationToken.None);
        return ran && reachedDone && success;
    }

    private void SetPending(bool value)
    {
        if (Pending == value)
            return;

        Pending = value;
        PendingChanged?.Invoke();
    }

    /// <summary>
    /// The package keys the user ignored, the ones snoozed and not yet due, and the ones marked "never update
    /// automatically", so the service's admin scope leaves out what the automatic run itself leaves out.
    /// </summary>
    internal static IEnumerable<string> IgnoredKeys(Models.Settings.AppSettings current, DateTimeOffset now) =>
        current.Excludes
            .Concat(current.Snoozed.Where(entry => entry.Value > now).Select(entry => entry.Key))
            .Concat(current.Automation.Update.ExcludedKeys);

    private ServiceConfig BuildFromSettings()
    {
        var automation = settings.Current.Automation;
        var catalog = CleanupCatalog.Build();
        var profiles = new CleanupProfileStore(settings, logging);
        var adminRows = CleanupHeadlessRules.UnattendedAdminRowIds(catalog);
        return ServiceConfigBuilder.Build(
            automation, settings.Current.StartupManager.Pins.Count > 0,
            profileId => profiles.ResolveSelection(profileId, catalog), adminRows,
            IgnoredKeys(settings.Current, DateTimeOffset.UtcNow),
            new Cleanup.CustomTasks.CustomCleanupTaskStore(settings, logging).Exists);
    }
}
