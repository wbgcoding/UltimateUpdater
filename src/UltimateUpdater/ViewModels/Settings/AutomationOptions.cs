using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace UltimateUpdater.ViewModels.Settings;

/// <summary>One entry of a combo box on the automation page: a value and its localised text.</summary>
public sealed class ChoiceOption<T>(T value, Func<string> label) : ObservableObject
{
    public T Value => value;

    public string Display => label();

    /// <summary>The text comes from the resources in code, so a language switch must re-raise it.</summary>
    internal void RefreshDisplay() => OnPropertyChanged(nameof(Display));

    /// <summary>WPF's ComboBoxItem automation peer uses this as the item's accessible name when the bound object is not a string.</summary>
    public override string ToString() => Display;
}

/// <summary>One program of the automatic update list or of the "never automatically" list, with a button that takes it off.</summary>
public sealed partial class PackageKeyRow(string key, string name, Action<string> onRelease) : ObservableObject
{
    public string Key => key;

    public string Name => name;

    public override string ToString() => name;

    [RelayCommand]
    private void Release() => onRelease(key);
}

/// <summary>One source in the automatic update's source list. Checked means the run includes it.</summary>
public sealed partial class AutoUpdateSourceToggle : ObservableObject
{
    private readonly Action<string, bool> _onChanged;
    private bool _silent;

    [ObservableProperty]
    private bool isChecked;

    public AutoUpdateSourceToggle(string id, bool isChecked, Action<string, bool> onChanged)
    {
        Id = id;
        this.isChecked = isChecked;
        _onChanged = onChanged;
    }

    public string Id { get; }

    public string Display => SourceNames.Display(Id);

    public override string ToString() => Display;

    partial void OnIsCheckedChanged(bool value)
    {
        if (!_silent)
            _onChanged(Id, value);
    }

    /// <summary>Writes the state back without telling the owner (it normalised the list itself).</summary>
    internal void SetSilently(bool value)
    {
        _silent = true;
        try
        {
            IsChecked = value;
        }
        finally
        {
            _silent = false;
        }
    }

    internal void RefreshDisplay() => OnPropertyChanged(nameof(Display));
}

/// <summary>One program kept off at startup, with how often the guard switched it off again.</summary>
public sealed partial class StartupPinRow(string key, string name, int count, Action<string> onRelease) : ObservableObject
{
    public string Key => key;

    public string Name => name;

    public int Count => count;

    public bool HasCount => count > 0;

    public string CountText => string.Format(LocalizationService.Instance["StartupGuardCount"], count);

    public override string ToString() => name;

    internal void RefreshDisplay() => OnPropertyChanged(nameof(CountText));

    [RelayCommand]
    private void Release() => onRelease(key);
}
