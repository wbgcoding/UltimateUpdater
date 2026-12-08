using UltimateUpdater.Models;
using UltimateUpdater.Services.Scan;

namespace UltimateUpdater.ViewModels.Main;

// Which rows start out ticked after a scan.
public partial class MainViewModel
{
    /// <summary>
    /// Whether a freshly found row starts out ticked. Only an installable, not ignored, not held-back row can be.
    /// Two rules tick it: the package is on the user's "always tick" list (a new main version does not block that,
    /// the user asked for it by name), or it is critical and critical updates are preselected (a jump to a new main
    /// version is never ticked by that rule alone; see <see cref="HoldBack"/> for the held-back rows).
    /// Ticking only selects: nothing is installed before the user presses "Update selected".
    /// </summary>
    private bool ShouldPreselect(UpdateItem item, bool ignored) =>
        item.CanInstall && !ignored && !IsHeldBack(item)
        && (IsAlwaysSelected(item)
            || (item.IsCritical && _settings.Current.Install.PreselectCritical
                && !VersionJump.IsMajorJump(item.InstalledVersion, item.AvailableVersion)));

    private bool IsAlwaysSelected(UpdateItem item) => _settings.Current.AlwaysSelect.Contains(PackageKey(item));

    /// <summary>The row menu's "Always tick" toggle: adds or removes the package on the list. Turning it on ticks the row now, as the next search would; turning it off leaves the tick alone.</summary>
    void IRowActions.ToggleAlwaysSelect(UpdateRowViewModel row)
    {
        var key = PackageKey(row.Item);
        if (row.IsAlwaysSelected)
        {
            _settings.Current.AlwaysSelect.Remove(key);
            row.IsAlwaysSelected = false;
        }
        else
        {
            if (!_settings.Current.AlwaysSelect.Contains(key))
                _settings.Current.AlwaysSelect.Add(key);
            row.IsAlwaysSelected = true;
            if (row.CanInstall && !row.IsIgnored && !row.IsSnoozed && !row.IsHeldBack)
                row.IsSelected = true;
        }

        Persist();
    }

    private bool IsHeldBack(UpdateItem item) =>
        HoldBack.IsHeldBack(item.PublishDate, _settings.Current.Install.HoldBackDays, _clock.GetUtcNow());
}
