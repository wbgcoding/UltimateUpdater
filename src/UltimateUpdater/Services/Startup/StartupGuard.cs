using System.IO;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.Automation;

namespace UltimateUpdater.Services.Startup;

/// <summary>
/// Keeps the autostart entries the user marked "always keep off" switched off. An update that switches such an entry
/// back on (Discord does) is undone at the next app start and at sign-in. Only the own account's Run values and
/// startup folder are touched, through <see cref="StartupChanger"/> (the per-user approval value, nothing else), never
/// in the elevated worker. Silent by design: one log line and a counter per enforcement, no notification.
/// </summary>
internal sealed class StartupGuard
{
    internal const int MaxPins = AutomationSettingsNormalizer.MaxPins;

    private static readonly StartupLocation[] GuardedLocations = [StartupLocation.RunUser, StartupLocation.StartupFolderUser];

    private readonly LoggingService _logging;
    private readonly AutomationStateStore _state;
    private readonly Func<CancellationToken, IReadOnlyList<StartupEntry>> _read;
    private readonly Func<StartupEntry, bool, StartupChangeOutcome> _setEnabled;

    public StartupGuard(LoggingService logging, AutomationStateStore state, StartupAppReader reader, StartupChanger changer)
        : this(logging, state, reader.Read, changer.SetEnabled)
    {
    }

    internal StartupGuard(
        LoggingService logging, AutomationStateStore state,
        Func<CancellationToken, IReadOnlyList<StartupEntry>> read, Func<StartupEntry, bool, StartupChangeOutcome> setEnabled)
    {
        _logging = logging;
        _state = state;
        _read = read;
        _setEnabled = setEnabled;
    }

    /// <summary>The counter key of a pin, the same text as <see cref="StartupEntry.Id"/> of the entry it names.</summary>
    internal static string KeyOf(StartupPin pin) => $"{StartupKind.App}:{pin.Location}:{pin.Name}".ToLowerInvariant();

    /// <summary>True for an entry the guard may keep off: an app entry of the own account in Run or the startup folder.</summary>
    internal static bool CanPin(StartupEntry entry) =>
        entry.Kind == StartupKind.App && entry.Scope == StartupScope.User && Array.IndexOf(GuardedLocations, entry.Location) >= 0;

    /// <summary>Adds a pin for the entry. Refused for a machine entry, a task or service, a Store app, a run-once value,
    /// a name that is already pinned and a full list; the settings are not saved here.</summary>
    internal static bool TryPin(StartupManagerSettings settings, StartupEntry entry, DateTimeOffset now)
    {
        if (!CanPin(entry) || string.IsNullOrWhiteSpace(entry.Name) || settings.Pins.Count >= MaxPins)
            return false;

        var location = entry.Location.ToString();
        if (settings.Pins.Any(pin => string.Equals(pin.Location, location, StringComparison.OrdinalIgnoreCase)
                && string.Equals(pin.Name, entry.Name, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        settings.Pins.Add(new StartupPin
        {
            Location = location,
            Name = entry.Name,
            ExecutablePath = FallbackPathOf(entry.ExecutablePath),
            PinnedAt = now,
        });
        return true;
    }

    /// <summary>One pass over the pins. Returns how many entries it switched off. Never throws for a single entry.</summary>
    public int Enforce(IReadOnlyList<StartupPin> pins, CancellationToken cancellationToken = default)
    {
        if (pins.Count == 0)
            return 0;

        IReadOnlyList<StartupEntry> entries;
        try
        {
            entries = _read(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logging.Warn($"Startup guard: reading the entries failed ({ex.GetType().Name}).");
            return 0;
        }

        var enforced = 0;
        foreach (var pin in pins.Take(MaxPins))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Enum.TryParse(pin.Location, ignoreCase: true, out StartupLocation location)
                || Array.IndexOf(GuardedLocations, location) < 0)
            {
                continue;
            }

            if (Find(entries, pin, location) is not { Enabled: true } entry)
                continue;

            if (SwitchOff(entry))
            {
                _state.RecordGuardEnforcement(KeyOf(pin));
                _logging.Info($"Startup guard: kept off: {entry.Name}");
                enforced++;
            }
        }

        return enforced;
    }

    private bool SwitchOff(StartupEntry entry)
    {
        try
        {
            return _setEnabled(entry, false) == StartupChangeOutcome.Done;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logging.Warn($"Startup guard: switching an entry off failed ({ex.GetType().Name}).");
            return false;
        }
    }

    /// <summary>The entry of the pin: the same name in the same location, else a renamed value that starts the same
    /// program: the same FULL path of the pinned executable, and only when exactly one entry does. A bare file name is
    /// never enough (Squirrel apps all start through an Update.exe, many through javaw.exe).</summary>
    private static StartupEntry? Find(IReadOnlyList<StartupEntry> entries, StartupPin pin, StartupLocation location)
    {
        var candidates = entries.Where(entry => CanPin(entry) && entry.Location == location).ToList();
        var byName = candidates.FirstOrDefault(entry => string.Equals(entry.Name, pin.Name, StringComparison.OrdinalIgnoreCase));
        if (byName is not null)
            return byName;

        if (FallbackPathOf(pin.ExecutablePath) is not { } pinned)
            return null;

        var same = candidates.Where(entry => string.Equals(
            FallbackPathOf(entry.ExecutablePath), pinned, StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
        return same.Count == 1 ? same[0] : null;
    }

    /// <summary>The full path to recognise a renamed entry by; null when there is none or the program is a shell, script host or runtime that runs whatever its arguments say.</summary>
    private static string? FallbackPathOf(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || GenericHostPrograms.IsGenericHost(path))
            return null;

        var full = path.Trim().Trim('"');
        return Path.IsPathFullyQualified(full) ? full : null;
    }
}
