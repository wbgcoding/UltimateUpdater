using System.Text.Json;
using System.Threading;
using UltimateUpdater.Models;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Elevation;

namespace UltimateUpdater.Services.BackgroundService;

/// <summary>
/// The app's side of the protected service config: builds what the settings call for, compares its hash with the one
/// last written, and when the service is the route and the two differ sends ONE "service-config" job to the elevated
/// helper (one Windows prompt). Called when the settings window or an editor is done and after the service was set
/// up, never at app start without a change. A declined or failed prompt pushes nothing: the service keeps its old
/// config and <see cref="Pending"/> stays true until a later try works.
/// </summary>
internal sealed class ServiceConfigWriter(
    SettingsService settings, ElevatedHost? elevated, LoggingService logging, Func<bool> serviceRouteActive,
    Func<ServiceConfig>? build = null)
{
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

    /// <summary>Pushes when needed; a call during a push runs once more afterwards so a late change is not lost.</summary>
    internal async Task PushIfChangedAsync()
    {
        if (elevated is null || UltimateUpdater.App.IsUnattended)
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
            SetPending(true);
            return;
        }

        settings.Current.Automation.ServiceConfigHash = hash;
        settings.Save();
        SetPending(false);
    }

    private async Task<bool> SendAsync(ServiceConfig config)
    {
        var success = false;
        var reachedDone = false;
        string? error = null;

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
                    error = message.Error;
                    break;
            }

            return true;
        }

        var ran = await elevated!.RunAsync(
            ServiceWorker.ConfigKind, JsonSerializer.SerializeToElement(config, ServiceConfigValidator.Json), OnLine, CancellationToken.None);

        // The worker's own short reason (never an echo of the payload); without it a refusal only reads "not updated".
        if (ran && reachedDone && !success && !string.IsNullOrEmpty(error))
            logging.Warn($"The service config was refused: {error}");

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
