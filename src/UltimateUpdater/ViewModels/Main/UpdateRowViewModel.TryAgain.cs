using System.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Services.App;

namespace UltimateUpdater.ViewModels.Main;

// The row menu's "Try again": the three ways to repeat a failed install (normally, with the installer window,
// reinstalling from scratch) behind one entry. A single applicable way runs directly; several open a submenu.
public partial class UpdateRowViewModel
{
    /// <summary>How many of the retry variants apply to this row right now.</summary>
    public int TryAgainVariantCount =>
        (ShowRetryButton ? 1 : 0) + (ShowRetryInteractiveButton ? 1 : 0) + (ShowReinstallButton ? 1 : 0);

    /// <summary>Exactly one variant applies: the menu shows a plain "Try again" that runs it.</summary>
    public bool ShowTryAgainEntry => TryAgainVariantCount == 1;

    /// <summary>Several variants apply: the menu shows "Try again" as a submenu.</summary>
    public bool ShowTryAgainMenu => TryAgainVariantCount > 1;

    public string TryAgainHeader => LocalizationService.Instance["TryAgain"];

    public string TryAgainNormalHeader => LocalizationService.Instance["TryAgainNormal"];

    public string TryAgainInteractiveHeader => LocalizationService.Instance["TryAgainInteractive"];

    public string TryAgainReinstallHeader => LocalizationService.Instance["TryAgainReinstall"];

    /// <summary>Runs the one variant that applies; the plain retry wins when it is among them.</summary>
    [RelayCommand]
    private void TryAgain()
    {
        if (ShowRetryButton)
            RunRetry();
        else if (ShowRetryInteractiveButton)
            _actions?.RetryInteractive(this);
        else if (ShowReinstallButton)
            _actions?.Reinstall(this);
    }

    /// <summary>Keeps the entry's visibility in step with the three flags it is derived from.</summary>
    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(ShowRetryButton) or nameof(ShowRetryInteractiveButton) or nameof(ShowReinstallButton))
        {
            OnPropertyChanged(nameof(TryAgainVariantCount));
            OnPropertyChanged(nameof(ShowTryAgainEntry));
            OnPropertyChanged(nameof(ShowTryAgainMenu));
        }
    }
}
