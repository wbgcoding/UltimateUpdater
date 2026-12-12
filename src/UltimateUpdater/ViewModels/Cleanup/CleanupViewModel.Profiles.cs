using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Views.Cleanup;

namespace UltimateUpdater.ViewModels.Cleanup;

/// <summary>One entry of the window's profile picker.</summary>
public sealed record CleanupProfileOption(string Id, string Name, bool IsBuiltIn)
{
    /// <summary>Tooltip and screen reader name of the row's delete button (user profiles only).</summary>
    public string DeleteTooltip => LocalizationService.Instance["CleanupProfileDeleteTooltip"];

    /// <summary>A drop-down box shows the picked item through this when it has no template of its own (a
    /// settings combo with only a display path), and the accessible name is taken from it.</summary>
    public override string ToString() => Name;
}

/// <summary>
/// The profile picker: choosing a profile ticks exactly what it stands for, a hand-made change shows the save button,
/// and the last used profile is applied when the window opens. A profile only ever decides which rows are ticked;
/// the hand-picked entries inside a row (leftover installs, drivers, Python versions) keep their own defaults.
/// </summary>
public partial class CleanupViewModel
{
    private CleanupProfileStore? _profileStore;

    /// <summary>What the chosen profile ticks, so a changed tick is noticed without asking the store on every click.</summary>
    private IReadOnlySet<string> _profileTicks = new HashSet<string>();

    /// <summary>Set while a profile's ticks are written to the rows or the option list is rebuilt: the change events that causes are not the user's.</summary>
    private bool _applyingProfile;

    private CleanupProfileStore ProfileStore => _profileStore ??= new CleanupProfileStore(_settings, _logging);

    /// <summary>Standard, Thorough, then the user's profiles by name. Empty until the catalogue exists.</summary>
    public ObservableCollection<CleanupProfileOption> ProfileOptions { get; } = [];

    [ObservableProperty]
    private CleanupProfileOption? selectedProfile;

    /// <summary>True while the ticked rows differ from the chosen profile: the cue to offer saving them.</summary>
    [ObservableProperty]
    private bool isSelectionModified;

    partial void OnSelectedProfileChanged(CleanupProfileOption? value)
    {
        // The picker briefly reports no selection while its list is rebuilt: not a choice.
        if (_applyingProfile || value is null || !IsChoosing)
            return;

        ApplyProfile(value.Id, markUsed: true);
    }

    /// <summary>Called once the rows exist (and the older saved selection was migrated): fills the picker and applies the profile used last.</summary>
    private void InitializeProfiles()
    {
        try
        {
            RebuildProfileOptions(ProfileStore.LastUsedId);
            ApplyProfile(SelectedProfile?.Id ?? CleanupProfileIds.Standard, markUsed: false);
        }
        catch (Exception ex)
        {
            // The picker is a convenience: a broken settings file must not take the window down with it. The rows keep their own defaults.
            _logging.Error("Cleanup: the profiles could not be loaded.", ex);
        }
    }

    /// <summary>Re-reads the profile list, e.g. after a save, a delete or a language change, and selects <paramref name="selectId"/> (Standard when it is gone).</summary>
    private void RebuildProfileOptions(string selectId)
    {
        var wasApplying = _applyingProfile;
        _applyingProfile = true;
        try
        {
            ProfileOptions.Clear();
            foreach (var profile in ProfileStore.All())
                ProfileOptions.Add(new CleanupProfileOption(profile.Id, profile.Name, CleanupProfileIds.IsBuiltIn(profile.Id)));

            SelectedProfile = ProfileOptions.FirstOrDefault(o => string.Equals(o.Id, selectId, StringComparison.Ordinal))
                ?? ProfileOptions.FirstOrDefault();
        }
        finally
        {
            _applyingProfile = wasApplying;
        }
    }

    /// <summary>Ticks exactly what the profile stands for, over the catalogue as it is on this PC.</summary>
    private void ApplyProfile(string id, bool markUsed)
    {
        var ids = ProfileStore.ResolveSelection(id, Items.Select(i => i.Target).ToList());
        _profileTicks = ids;

        _applyingProfile = true;
        try
        {
            foreach (var item in Items)
                item.IsSelected = ids.Contains(item.Target.Id);
        }
        finally
        {
            _applyingProfile = false;
        }

        UpdateSelectionModified();
        RefreshTotals();

        if (markUsed)
            ProfileStore.MarkUsed(id);
    }

    /// <summary>Compares the ticked rows with what the chosen profile ticks. Cheap enough for every tick: a few dozen ids.
    /// A saved profile never ticks a row reserved for its own click (see <see cref="CleanupHeadlessRules.AllowsBulkSelection"/>),
    /// so for it only the other rows are compared: ticking a reserved row cannot make the selection differ from what
    /// was just saved. The built-in profiles are compared on every row.</summary>
    private void UpdateSelectionModified()
    {
        if (_applyingProfile || SelectedProfile is null)
            return;

        var comparedRows = SelectedProfile is { IsBuiltIn: false }
            ? Items.Where(i => CleanupHeadlessRules.AllowsBulkSelection(i.Target))
            : Items;
        IsSelectionModified = comparedRows.Any(i => i.IsSelected != _profileTicks.Contains(i.Target.Id));
    }

    /// <summary>Back to what the recommended profile ticks. The same as picking Standard.</summary>
    [RelayCommand]
    private void RestoreDefaultSelection()
    {
        var standard = ProfileOptions.FirstOrDefault(o => o.Id == CleanupProfileIds.Standard);
        if (standard is not null && !Equals(SelectedProfile, standard))
        {
            SelectedProfile = standard;
            return;
        }

        ApplyProfile(CleanupProfileIds.Standard, markUsed: true);
    }

    /// <summary>Asks for a name, then keeps the ticked rows under it. The name dialog is prefilled with the chosen user profile's name, so saving over it is one click.</summary>
    [RelayCommand]
    private void SaveCurrentSelection()
    {
        var suggested = SelectedProfile is { IsBuiltIn: false } current ? current.Name : string.Empty;
        if (CleanupProfileNameDialog.Ask(suggested) is { } name)
            SaveSelectionAs(name);
    }

    /// <summary>Stores the ticked rows as a profile of that name (an existing one of the same name is overwritten), selects it and remembers it as the last used one. A built-in or empty name is refused and changes nothing.</summary>
    internal void SaveSelectionAs(string name)
    {
        var selection = Items.ToDictionary(i => i.Target.Id, i => i.IsSelected, StringComparer.Ordinal);

        CleanupProfile saved;
        try
        {
            saved = ProfileStore.Save(name, selection);
        }
        catch (ArgumentException ex)
        {
            _logging.Warn($"Cleanup: the profile was not saved ({ex.Message})");
            return;
        }

        ProfileStore.MarkUsed(saved.Id);
        RebuildProfileOptions(saved.Id);
        _profileTicks = ProfileStore.ResolveSelection(saved.Id, Items.Select(i => i.Target).ToList());
        UpdateSelectionModified();
    }

    /// <summary>Asks, then deletes a user profile. A built-in profile has no such command: it is ignored.</summary>
    [RelayCommand]
    private void DeleteProfile(CleanupProfileOption? option)
    {
        if (option is null or { IsBuiltIn: true })
            return;

        var confirmed = Dialogs.Confirm(
            string.Format(Loc["CleanupProfileDeleteHeadline"], option.Name),
            Loc["CleanupProfileDeleteBody"],
            destructive: true);

        if (confirmed)
            DeleteProfileConfirmed(option);
    }

    /// <summary>Deletes the profile. Deleting the chosen one switches to Standard, which ticks Standard's rows.</summary>
    internal void DeleteProfileConfirmed(CleanupProfileOption option)
    {
        if (option.IsBuiltIn || !ProfileStore.Delete(option.Id))
            return;

        var wasSelected = SelectedProfile is { } selected && selected.Id == option.Id;
        RebuildProfileOptions(wasSelected ? CleanupProfileIds.Standard : SelectedProfile?.Id ?? CleanupProfileIds.Standard);

        if (wasSelected)
            ApplyProfile(CleanupProfileIds.Standard, markUsed: true);
        else
            UpdateSelectionModified();
    }
}
