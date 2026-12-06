using UltimateUpdater.Models;
using UltimateUpdater.Services.Scan;

namespace UltimateUpdater.ViewModels.Main;

// Which rows start out ticked after a scan.
public partial class MainViewModel
{
    /// <summary>
    /// Whether a freshly found row starts out ticked. Only an installable, not ignored row can be; the rule that
    /// ticks it is the preselected critical updates. A jump to a new main version and a version still held back
    /// (see <see cref="HoldBack"/>) are never ticked on their own.
    /// Ticking only selects: nothing is installed before the user presses "Update selected".
    /// </summary>
    private bool ShouldPreselect(UpdateItem item, bool ignored) =>
        item.CanInstall && !ignored
        && !IsHeldBack(item)
        && item.IsCritical && _settings.Current.Install.PreselectCritical
        && !VersionJump.IsMajorJump(item.InstalledVersion, item.AvailableVersion);

    private bool IsHeldBack(UpdateItem item) =>
        HoldBack.IsHeldBack(item.PublishDate, _settings.Current.Install.HoldBackDays, _clock.GetUtcNow());
}
