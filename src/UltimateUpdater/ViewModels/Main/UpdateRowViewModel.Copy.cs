using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Services.App;

namespace UltimateUpdater.ViewModels.Main;

// The row menu's "Copy" entries: name, package id, and "Name: old -> new" for a bug report or a chat message.
// A single value stays exactly as shown (no formula defusing like the list copy): it goes to a chat, a search box or a terminal, where a leading apostrophe on "@scope/pkg" would be wrong.
public partial class UpdateRowViewModel
{
    /// <summary>Where copied text goes; a test swaps in its own (the real clipboard is shared with the user's session).</summary>
    internal static Action<string> ClipboardWriter { get; set; } = System.Windows.Clipboard.SetText;

    /// <summary>The id a person reads (pip's composite id collapses to the package name).</summary>
    internal string PackageId => DisplayId;

    /// <summary>The id says nothing beyond the name when both read the same, so the menu skips it.</summary>
    public bool CanCopyId =>
        !string.IsNullOrWhiteSpace(PackageId) && !string.Equals(PackageId, Name, StringComparison.OrdinalIgnoreCase);

    /// <summary>Only a row that really goes from one version to another has a change to copy.</summary>
    public bool CanCopyVersionChange =>
        !string.IsNullOrWhiteSpace(InstalledVersion) && !string.IsNullOrWhiteSpace(AvailableVersion);

    /// <summary>"Name: 1.0 -> 2.0", with a plain ASCII arrow so every target takes it as typed.</summary>
    internal string VersionChangeText => $"{Name}: {InstalledVersion} -> {AvailableVersion}";

    public string CopyMenuHeader => LocalizationService.Instance["CopyMenu"];

    public string CopyNameHeader => LocalizationService.Instance["CopyName"];

    public string CopyIdHeader => LocalizationService.Instance["CopyId"];

    public string CopyVersionChangeHeader => LocalizationService.Instance["CopyVersionChange"];

    [RelayCommand]
    private void CopyName() => CopyText(Name);

    [RelayCommand(CanExecute = nameof(CanCopyId))]
    private void CopyId() => CopyText(PackageId);

    [RelayCommand(CanExecute = nameof(CanCopyVersionChange))]
    private void CopyVersionChange() => CopyText(VersionChangeText);

    /// <summary>Another program can hold the clipboard for a moment; that is told to the user instead of failing silently.</summary>
    private static void CopyText(string text)
    {
        try
        {
            ClipboardWriter(text);
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            Dialogs.Warn(LocalizationService.Instance["CopyRowFailed"]);
        }
    }
}
