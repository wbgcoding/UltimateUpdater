using System.Text.Json;
using System.Threading;
using System.Windows;
using UltimateUpdater.Models;
using UltimateUpdater.Services.App;
using UltimateUpdater.Services.Elevation;

namespace UltimateUpdater.Services.BackgroundService;

/// <summary>
/// The app's side of setting the service up and taking it down. The service is only set up once a plan needs it, after
/// the user agreed in an owned dialog; Windows then asks for administrator rights once (the elevated helper). "Not
/// now" switches <see cref="Models.Settings.AutomationSettings.UseService"/> off, so the Task Scheduler takes over.
/// </summary>
internal sealed class ServiceSetup(
    SettingsService settings, ElevatedHost? elevated, LoggingService logging, Action routeChanged)
{
    private static readonly JsonSerializerOptions WireJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private int _busy;
    private volatile bool _failedThisRun;
    private volatile string? _lastError;

    /// <summary>
    /// Called after a settings save. Asks (once) when the service is needed and missing, then sets it up. Never
    /// prompts a second time in one run after a failure or while a question or a setup is already going on.
    /// </summary>
    internal async Task EvaluateAsync()
    {
        if (elevated is null || UltimateUpdater.App.IsUnattended || _failedThisRun || Interlocked.Exchange(ref _busy, 1) == 1)
            return;

        try
        {
            var availability = ServiceAvailability.Current(settings.Current.Automation);
            if (!availability.ServiceNeeded)
                return;

            if (!await AskAsync())
            {
                logging.Info("The background service was declined; scheduled runs use the Task Scheduler.");
                settings.Current.Automation.UseService = false;
                settings.Save();
                routeChanged();
                return;
            }

            if (await RunAsync(ServiceWorker.InstallKind))
            {
                routeChanged();
                return;
            }

            _failedThisRun = true;
            var failureKey = InstallFailureKey(_lastError);
            await (failureKey == "ServiceInstallRootUntrusted" ? ShowAsync(failureKey, UntrustedRootFolder()) : ShowAsync(failureKey));
            routeChanged();
        }
        finally
        {
            Volatile.Write(ref _busy, 0);
        }
    }

    /// <summary>
    /// Removes the service (one Windows prompt). False means it is still there (declined or failed); the caller
    /// switches the setting back on and the user is told.
    /// </summary>
    internal async Task<bool> RemoveAsync()
    {
        if (elevated is null)
            return false;

        var removed = await RunAsync(ServiceWorker.RemoveKind);
        if (!removed)
            await ShowAsync("ServiceRemoveFailed");

        routeChanged();
        return removed;
    }

    /// <summary>The message for a failed install: a named reason when the worker gave one the user can act on, the
    /// general text otherwise (raw worker text never reaches the UI).</summary>
    internal static string InstallFailureKey(string? error) =>
        error == ServiceWorker.UntrustedRootError ? "ServiceInstallRootUntrusted" : "ServiceInstallFailed";

    private static Task<bool> AskAsync()
    {
        var loc = LocalizationService.Instance;
        var dispatcher = Application.Current.Dispatcher;
        return dispatcher.InvokeAsync(() => Dialogs.Confirm(
            loc["ServiceConsentTitle"], loc["ServiceConsentBody"], loc["ServiceConsentOk"], loc["ServiceConsentNo"])).Task;
    }

    private static Task ShowAsync(string key, params object[] arguments)
    {
        var dispatcher = Application.Current.Dispatcher;
        return dispatcher.InvokeAsync(() => Dialogs.Warn(FormatMessage(key, arguments))).Task;
    }

    /// <summary>The localized text with its arguments; a text without placeholders is returned as it is.</summary>
    internal static string FormatMessage(string key, params object[] arguments) =>
        arguments.Length == 0
            ? LocalizationService.Instance[key]
            : string.Format(System.Globalization.CultureInfo.CurrentCulture, LocalizationService.Instance[key], arguments);

    /// <summary>The folder the untrusted-root message names: the real one on this machine, never a fixed drive letter.</summary>
    internal static string UntrustedRootFolder() => ServiceFolders.Default().AppRoot;

    private async Task<bool> RunAsync(string kind)
    {
        var success = false;
        var reachedDone = false;
        _lastError = null;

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
                    _lastError = message.Error;
                    break;
            }

            return true;
        }

        var ran = await elevated!.RunAsync(kind, new { }, OnLine, CancellationToken.None);
        if (!ran || !reachedDone || !success)
        {
            logging.Warn(string.IsNullOrEmpty(_lastError)
                ? $"The elevated '{kind}' did not succeed."
                : $"The elevated '{kind}' did not succeed: {_lastError}");
            return false;
        }

        return true;
    }
}
