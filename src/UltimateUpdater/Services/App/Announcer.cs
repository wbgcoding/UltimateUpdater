using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;

namespace UltimateUpdater.Services.App;

/// <summary>
/// Speaks a short text through a screen reader without moving the focus: a UI Automation notification raised on the
/// window's peer. Progress is spoken politely (a newer one replaces an older one), a result is important and not
/// dropped. Must be called on the thread of <c>anchor</c>.
/// </summary>
public static class Announcer
{
    /// <summary>Identifies the announcements of this app to a client that filters notifications by activity.</summary>
    public const string ActivityId = "UltimateUpdater.Progress";

    public static void Announce(UIElement anchor, string text, bool important)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;

        // WPF has no AutomationEvents value for notifications, so ListenerExists cannot tell whether a client listens; the raise is cheap without one.
        try
        {
            var peer = UIElementAutomationPeer.FromElement(anchor) ?? UIElementAutomationPeer.CreatePeerForElement(anchor);
            peer?.RaiseNotificationEvent(
                important ? AutomationNotificationKind.ActionCompleted : AutomationNotificationKind.Other,
                important ? AutomationNotificationProcessing.ImportantMostRecent : AutomationNotificationProcessing.MostRecent,
                text,
                ActivityId);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException or ArgumentException)
        {
            // A client that went away mid-call must never break the run that announced.
        }
    }
}
