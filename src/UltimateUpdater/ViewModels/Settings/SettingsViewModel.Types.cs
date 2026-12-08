using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Models.Settings;

namespace UltimateUpdater.ViewModels.Settings;

// The types nested in the settings view model: the network inventory row, the update status and the option rows.
public partial class SettingsViewModel : ObservableObject
{
    /// <summary>One row of outbound traffic this program itself generates, mirroring the outbound traffic table of the design notes; a test asserts both tables hold the same hosts. The calling code is a maintainer reference and is never shown.</summary>
    public sealed class NetworkTarget(string hosts, string purposeKey, string callingCode, IReadOnlyList<string> sourceIds)
        : ObservableObject
    {
        public string Hosts { get; } = hosts;

        public string CallingCode { get; } = callingCode;

        public IReadOnlyList<string> SourceIds { get; } = sourceIds;

        public string Purpose => LocalizationService.Instance[purposeKey];

        public void RefreshDisplay() => OnPropertyChanged(nameof(Purpose));

        public override string ToString() => $"{Hosts}: {Purpose}";
    }

    private enum UpdateStatus { None, Checking, Available, UpToDate, CheckFailed }

    /// <summary>Labelled the way the rows and provider pills label it. The id stays the storage key and never reaches the screen.</summary>
    public sealed partial class SourceToggle : ObservableObject
    {
        private readonly Action<string, bool> _onChanged;

        [ObservableProperty]
        private bool isEnabled;

        public SourceToggle(string id, bool enabled, Action<string, bool> onChanged, bool isNotInstalled = false)
        {
            Id = id;
            isEnabled = enabled;
            _onChanged = onChanged;
            IsNotInstalled = isNotInstalled;
        }

        public string Id { get; }

        /// <summary>The tool behind this source was not found the last time anything scanned for it (<c>ScanOrchestrator.IsKnownNotInstalled</c>); a snapshot when the window opens.</summary>
        public bool IsNotInstalled { get; }

        public string Display => SourceNames.Display(Id);

        public override string ToString() => Display;

        /// <summary>What this source is, how it works, where it comes from: shown as a hover tooltip.</summary>
        public string Description => SourceNames.Description(Id);

        partial void OnIsEnabledChanged(bool value) => _onChanged(Id, value);

        /// <summary>Display and Description are read from the resources in code, so a language switch must re-raise them.</summary>
        internal void RefreshDisplay()
        {
            OnPropertyChanged(nameof(Display));
            OnPropertyChanged(nameof(Description));
        }
    }

    /// <summary>One row in the permanently-excluded-paths list, with the same callback shape as <see cref="SourceToggle"/>.</summary>
    public sealed partial class ExcludedPathRow(string path, Action<string> onRelease) : ObservableObject
    {
        public string Path => path;

        public override string ToString() => path;

        [RelayCommand]
        private void Release() => onRelease(path);
    }

    public sealed class IntervalOption(int minutes, string resourceKey) : ObservableObject
    {
        public int Minutes => minutes;

        public string Display => LocalizationService.Instance[resourceKey];

        internal void RefreshDisplay() => OnPropertyChanged(nameof(Display));

        /// <summary>WPF's ComboBoxItem automation peer uses this as the item's accessible name when the bound object is not a string; without it a screen reader announces the .NET type name.</summary>
        public override string ToString() => Display;
    }

    public sealed class RetentionOption(int count) : ObservableObject
    {
        public int Count => count;

        public string Display => string.Format(LocalizationService.Instance["SettingsRegistryRetentionOption"], count);

        internal void RefreshDisplay() => OnPropertyChanged(nameof(Display));

        /// <summary>See <see cref="IntervalOption.ToString"/>.</summary>
        public override string ToString() => Display;
    }

    /// <summary>One choice of the hold-back setting: Off, 1 day, or N days.</summary>
    public sealed class HoldBackOption(int days) : ObservableObject
    {
        public int Days => days;

        public string Display => days switch
        {
            0 => LocalizationService.Instance["HoldBackOff"],
            1 => LocalizationService.Instance["HoldBackOneDay"],
            _ => string.Format(LocalizationService.Instance["HoldBackDays"], days),
        };

        internal void RefreshDisplay() => OnPropertyChanged(nameof(Display));

        /// <summary>See <see cref="IntervalOption.ToString"/>.</summary>
        public override string ToString() => Display;
    }

    public sealed class DayOption(int days, bool mixed = false) : ObservableObject
    {
        /// <summary>The value of the display-only "different per kind" entry of the combined retention choice.</summary>
        public const int MixedDays = -1;

        public int Days => days;

        /// <summary>True for the entry that only says logs and history differ; it is never a value to store.</summary>
        public bool IsMixed => mixed;

        public string Display => mixed
            ? LocalizationService.Instance["SettingsKeepForMixed"]
            : string.Format(LocalizationService.Instance["SettingsLogRetentionOption"], days);

        internal void RefreshDisplay() => OnPropertyChanged(nameof(Display));

        /// <summary>See <see cref="IntervalOption.ToString"/>.</summary>
        public override string ToString() => Display;
    }
}
