using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Startup;

namespace UltimateUpdater.ViewModels.Startup;

/// <summary>One autostart entry in the Startup window's table: what it is, how it stands, how much care it needs.</summary>
public sealed partial class StartupRowViewModel : ObservableObject
{
    internal StartupRowViewModel(StartupEntry entry)
    {
        Entry = entry;
        impact = entry.Impact;
    }

    /// <summary>What the row shows. Replaced in place by <see cref="Update"/> when a fresh read changes the entry.</summary>
    internal StartupEntry Entry { get; private set; }

    /// <summary>Builds the menu from the owning view model's current state; set by the owner. A row shown without one (the review harness) has an empty menu.</summary>
    internal Func<StartupRowViewModel, IReadOnlyList<StartupMenuItem>>? MenuFactory { get; set; }

    private static LocalizationService Loc => LocalizationService.Instance;

    public string Id => Entry.Id;

    public StartupKind Kind => Entry.Kind;

    public string Name => Entry.DisplayName;

    public string Publisher => Entry.Publisher ?? string.Empty;

    /// <summary>The command line the entry runs (an app) or the program of a service or task.</summary>
    public string CommandText => Entry.Command ?? Entry.ExecutablePath ?? string.Empty;

    /// <summary>Which cell set the row shows: each tab has its own columns.</summary>
    public bool IsApp => Entry.Kind == StartupKind.App;

    public bool IsService => Entry.Kind == StartupKind.Service;

    public bool IsTask => Entry.Kind == StartupKind.Task;

    public bool IsSystem => Entry.IsSystem;

    /// <summary>Windows needs this entry; every change is off and the row shows a lock.</summary>
    public bool IsLocked => Entry.Locked;

    /// <summary>Set by the owner while system entries are shown: the row is dimmed.</summary>
    [ObservableProperty]
    private bool isGreyed;

    /// <summary>"Always keep off" is on for this entry.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KeptOffText))]
    private bool isKeptOff;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ImpactText))]
    private StartupImpact impact;

    public string KeptOffText => Loc["StartupKeptOffBadge"];

    public bool IsEnabled => Entry.Kind == StartupKind.Service ? Entry.StartType is not StartupServiceStartType.Disabled : Entry.Enabled;

    public string StatusText => Entry.Kind switch
    {
        StartupKind.Service => Loc[Entry.IsRunning ? "StartupServiceRunning" : "StartupServiceStopped"],
        _ => Loc[Entry.Enabled ? "StartupEnabled" : "StartupDisabled"],
    };

    public string ImpactText => Impact switch
    {
        StartupImpact.High => Loc["StartupImpactHigh"],
        StartupImpact.Medium => Loc["StartupImpactMedium"],
        StartupImpact.Low => Loc["StartupImpactLow"],
        StartupImpact.None => Loc["StartupImpactNone"],
        _ => Loc["StartupImpactNotMeasured"],
    };

    public string StartTypeText => Entry.StartType is { } type ? StartTypeName(type) : string.Empty;

    internal static string StartTypeName(StartupServiceStartType type) => Loc[StartTypeKey(type)];

    internal static string StartTypeKey(StartupServiceStartType type) => type switch
    {
        StartupServiceStartType.Automatic => "StartupTypeAutomatic",
        StartupServiceStartType.AutomaticDelayed => "StartupTypeDelayed",
        StartupServiceStartType.Manual => "StartupTypeManual",
        _ => "StartupTypeDisabled",
    };

    public string TriggerText
    {
        get
        {
            var triggers = Entry.Triggers;
            var parts = new List<string>();
            if (triggers.HasFlag(StartupTaskTriggers.Logon))
                parts.Add(Loc["StartupTriggerLogon"]);
            if (triggers.HasFlag(StartupTaskTriggers.Boot))
                parts.Add(Loc["StartupTriggerBoot"]);
            if (triggers.HasFlag(StartupTaskTriggers.Time))
                parts.Add(Loc["StartupTriggerTime"]);
            if (triggers.HasFlag(StartupTaskTriggers.Other) || parts.Count == 0)
                parts.Add(Loc["StartupTriggerOther"]);

            return string.Join(", ", parts);
        }
    }

    public string LastRunText => Entry.LastRun is { } at && at.Year > 1999
        ? at.ToString("g", CultureInfo.CurrentCulture)
        : Loc["StartupNever"];

    public string NextRunText => Entry.NextRun is { } at && at.Year > 1999 ? at.ToString("g", CultureInfo.CurrentCulture) : string.Empty;

    public CleanupRiskLevel RiskLevel => Entry.Risk;

    /// <summary>Considered (yellow) and Risky (red) get a dot, a safe entry none.</summary>
    public bool HasRiskDot => Entry.Risk != CleanupRiskLevel.Safe;

    public bool IsRisky => Entry.Risk == CleanupRiskLevel.Risky;

    /// <summary>The sentence behind the risk dot and the lock; empty for an entry nothing is said about.</summary>
    public string ReasonText => Entry.RiskReason switch
    {
        StartupRiskReason.SystemCritical => Loc["StartupRiskSystemCritical"],
        StartupRiskReason.Microsoft => Loc["StartupRiskMicrosoft"],
        StartupRiskReason.DriverHelper => Loc["StartupRiskDriverHelper"],
        StartupRiskReason.Security => Loc["StartupRiskSecurity"],
        StartupRiskReason.MachineScope => Loc["StartupRiskMachineScope"],
        StartupRiskReason.BrokenTarget => Loc["StartupRiskBrokenTarget"],
        _ => string.Empty,
    };

    /// <summary>What the lock says: a locked row is never changed from here.</summary>
    public string InfoText => IsLocked ? Loc["StartupRiskSystemCritical"] : string.Empty;

    /// <summary>The full name (the cell trims a long one), the reason text and the command line, one under the other.</summary>
    public string Tooltip => string.Join(Environment.NewLine, new[] { Name, ReasonText, CommandText }.Where(line => line.Length > 0));

    public bool HasTooltip => Tooltip.Length > 0;

    /// <summary>The menu as it stands now; built on each call so it follows the pins, the route and the lock.</summary>
    public IReadOnlyList<StartupMenuItem> Menu => MenuFactory?.Invoke(this) ?? [];

    /// <summary>Takes a fresh read of the same entry, keeping the row (and its place in the list).</summary>
    internal void Update(StartupEntry entry)
    {
        Entry = entry;
        OnPropertyChanged(string.Empty);
    }

    public void RefreshText() => OnPropertyChanged(string.Empty);
}
