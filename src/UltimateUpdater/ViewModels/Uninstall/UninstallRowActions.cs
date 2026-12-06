using System.Runtime.InteropServices;
using UltimateUpdater.Services.Platform;

namespace UltimateUpdater.ViewModels.Uninstall;

/// <summary>
/// What the uninstaller's menus do to the outside world: open something through the shell launcher, put text on the
/// clipboard. One instance is shared by every row and the window's own list menu, so a test replaces the two
/// delegates in one place.
/// </summary>
internal sealed class UninstallRowActions(LoggingService logging)
{
    /// <summary>Hands a folder path or an allowed URI to <see cref="UriLauncher.LaunchDetached"/>, which refuses anything else.</summary>
    internal Action<string> Launch { get; set; } = target => UriLauncher.LaunchDetached(target, logging);

    internal Action<string> SetClipboardText { get; set; } = System.Windows.Clipboard.SetText;

    /// <summary>Puts <paramref name="text"/> on the clipboard; false when another program holds it open at that moment.</summary>
    internal bool TryCopy(string text)
    {
        try
        {
            SetClipboardText(text);
            return true;
        }
        catch (ExternalException ex)
        {
            logging.Warn($"Uninstaller: the clipboard could not be written: {ex.Message}");
            return false;
        }
    }
}
