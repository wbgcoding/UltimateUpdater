using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.Startup;

namespace UltimateUpdater.ViewModels.Startup;

// "Always keep off": the pins live in the settings, the guard switches a pinned entry off again whenever a program turns it back on.
public sealed partial class StartupViewModel
{
    /// <summary>Opens the Settings page that lists the pins; the main window wires it.</summary>
    internal Action? OpenSettingsRequested { get; set; }

    /// <summary>The "Manage in Settings" link belongs to the Apps tab, the only one a pin applies to.</summary>
    public bool ShowsPinsLink => ActiveSection.Kind == StartupTab.Apps;

    [RelayCommand]
    private void ManagePins() => OpenSettingsRequested?.Invoke();

    /// <summary>True when the entry is pinned; matched by location and name, the way the guard finds it.</summary>
    private bool IsPinned(StartupEntry entry) =>
        StartupGuard.CanPin(entry) && _settings.Current.StartupManager.Pins.Any(pin => IsPinOf(pin, entry));

    private static bool IsPinOf(StartupPin pin, StartupEntry entry) =>
        string.Equals(pin.Location, entry.Location.ToString(), StringComparison.OrdinalIgnoreCase)
        && string.Equals(pin.Name, entry.Name, StringComparison.OrdinalIgnoreCase);

    internal async Task ToggleKeepOffAsync(StartupRowViewModel row)
    {
        var entry = row.Entry;
        if (!StartupGuard.CanPin(entry) || entry.Locked || IsBusy)
            return;

        var settings = _settings.Current.StartupManager;
        var wasPinned = IsPinned(entry);
        if (wasPinned)
        {
            settings.Pins.RemoveAll(pin => IsPinOf(pin, entry));
        }
        else if (!StartupGuard.TryPin(settings, entry, DateTimeOffset.Now))
        {
            SetStatus(Format("StartupChangeFailed", row.Name, Loc["AutostartChangeFailed"]), error: true);
            return;
        }

        ClearStatus();
        row.IsKeptOff = !wasPinned;
        _settings.SaveDeferred();
        if (wasPinned)
            return;

        // A new pin acts at once: the entry is switched off now, not at the next check.
        var pins = settings.Pins.ToList();
        await RunChangeAsync(async () =>
        {
            await Task.Run(() => _guard.Enforce(pins, _lifetime.Token), _lifetime.Token);
        });
    }
}
