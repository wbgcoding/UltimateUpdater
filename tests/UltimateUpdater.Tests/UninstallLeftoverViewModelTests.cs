using UltimateUpdater.Services.Uninstall;
using UltimateUpdater.ViewModels.Uninstall;

namespace UltimateUpdater.Tests;

public class UninstallLeftoverViewModelTests
{
    private static UninstallLeftoverItemViewModel Item(LeftoverKind kind, string path, bool preselected, LeftoverReason reason) =>
        new(new LeftoverItem(kind, LeftoverLane.User, path, "x", preselected, 10, Reason: reason), preselected, null);

    [Fact]
    public void An_unticked_item_explains_why()
    {
        LocalizationService.Instance.Apply("en");
        var unsure = Item(LeftoverKind.Folder, @"C:\Users\someone\AppData\Roaming\Notes", false, LeftoverReason.NameOnly);
        var sure = Item(LeftoverKind.Folder, @"C:\Program Files\Notes", true, LeftoverReason.InstallFolder);

        Assert.Equal("Found by name only", unsure.ReasonText);
        Assert.Equal("Not ticked: the match is not certain, so you decide.", unsure.WhyUntickedText);
        Assert.Equal("Install folder of the removed program", sure.ReasonText);
        Assert.Null(sure.WhyUntickedText);
    }

    [Fact]
    public void Every_reason_has_its_own_text_in_every_language()
    {
        foreach (var language in new[] { "en", "de", "ja" })
        {
            LocalizationService.Instance.Apply(language);
            var texts = Enum.GetValues<LeftoverReason>()
                .Where(reason => reason != LeftoverReason.None)
                .Select(reason => Item(LeftoverKind.Folder, @"C:\x", true, reason).ReasonText)
                .ToList();

            Assert.Equal(texts.Count, texts.Distinct().Count());
            Assert.All(texts, text => Assert.False(string.IsNullOrWhiteSpace(text)));
        }

        LocalizationService.Instance.Apply("en");
    }

    [Fact]
    public void Open_in_explorer_opens_the_folder_or_the_shortcuts_folder_and_never_a_registry_key()
    {
        var folder = Path.Combine(Path.GetTempPath(), "uu-leftover-open-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var opened = new List<string>();
            var folderItem = Item(LeftoverKind.Folder, folder, false, LeftoverReason.NameOnly);
            var shortcut = Item(LeftoverKind.Shortcut, Path.Combine(folder, "App.lnk"), true, LeftoverReason.ShortcutTargetGone);
            var key = Item(LeftoverKind.RegistryKey, @"HKCU\Software\Acme\App", true, LeftoverReason.PublisherAndNameKey);
            var gone = Item(LeftoverKind.Folder, Path.Combine(folder, "missing"), false, LeftoverReason.Other);
            foreach (var item in new[] { folderItem, shortcut, key, gone })
                item.Opener = opened.Add;

            Assert.True(folderItem.CanOpenInExplorer);
            Assert.False(key.CanOpenInExplorer);

            folderItem.OpenInExplorerCommand.Execute(null);
            shortcut.OpenInExplorerCommand.Execute(null);
            key.OpenInExplorerCommand.Execute(null);
            gone.OpenInExplorerCommand.Execute(null);

            Assert.Equal([folder, folder], opened);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
