using UltimateUpdater.Models;
using UltimateUpdater.Services.App;

namespace UltimateUpdater.Tests;

/// <summary>The row menu's copy entries: what lands on the clipboard and when an entry is offered.</summary>
[Trait("Layer", "UI")]
public class UpdateRowCopyTests
{
    private static UpdateRowViewModel Row(string id, string name, string installed = "1.0", string available = "2.0") =>
        new(new UpdateItem
        {
            Id = id,
            SourceId = "winget",
            Category = UpdateCategory.Software,
            Name = name,
            InstalledVersion = installed,
            AvailableVersion = available,
        });

    private static void WithClipboard(Action<string> writer, Action body)
    {
        var before = UpdateRowViewModel.ClipboardWriter;
        UpdateRowViewModel.ClipboardWriter = writer;
        try
        {
            WpfHarness.OnUiThread(body);
        }
        finally
        {
            UpdateRowViewModel.ClipboardWriter = before;
        }
    }

    [Fact]
    public void Copy_version_change_format()
    {
        var copied = new List<string>();
        WithClipboard(copied.Add, () =>
        {
            var row = Row("Mozilla.Firefox", "Firefox", "130.0", "131.0.2");
            row.CopyVersionChangeCommand.Execute(null);
            row.CopyNameCommand.Execute(null);
            row.CopyIdCommand.Execute(null);
        });

        Assert.Equal(["Firefox: 130.0 -> 131.0.2", "Firefox", "Mozilla.Firefox"], copied);
        Assert.DoesNotContain(copied, text => text.Contains('\u2013') || text.Contains('\u2014') || text.Contains('\u2192'));
    }

    /// <summary>A name a registry entry wrote can start like a formula: the single-value copies defuse it like the list copy does.</summary>
    [Fact]
    public void Copy_name_and_version_change_defuse_a_name_that_starts_like_a_formula()
    {
        var copied = new List<string>();
        WithClipboard(copied.Add, () =>
        {
            var row = Row("Vendor.Tool", "=HYPERLINK(\"http://x\",\"click\")", "1.0", "2.0");
            row.CopyNameCommand.Execute(null);
            row.CopyVersionChangeCommand.Execute(null);
        });

        Assert.Equal(["'=HYPERLINK(\"http://x\",\"click\")", "'=HYPERLINK(\"http://x\",\"click\"): 1.0 -> 2.0"], copied);
    }

    [Fact]
    public void Copy_id_hidden_when_equal_to_name()
    {
        WithClipboard(_ => { }, () =>
        {
            Assert.False(Row("git", "Git").CanCopyId);
            Assert.False(Row("git", "Git").CopyIdCommand.CanExecute(null));
            Assert.True(Row("Git.Git", "Git").CanCopyId);
            Assert.False(Row("x", "X", installed: "1.0", available: "").CanCopyVersionChange);
        });
    }

    [Fact]
    public void Busy_clipboard_shows_the_error()
    {
        var warnings = new List<string>();
        var before = Dialogs.WarnObserverForTests;
        Dialogs.WarnObserverForTests = warnings.Add;
        try
        {
            App.ForceAttendedForTest = true;
            WithClipboard(_ => throw new System.Runtime.InteropServices.COMException("CLIPBRD_E_CANT_OPEN", unchecked((int)0x800401D0)), () =>
            {
                Row("Mozilla.Firefox", "Firefox").CopyNameCommand.Execute(null);
                });
        }
        finally
        {
            App.ForceAttendedForTest = false;
            Dialogs.WarnObserverForTests = before;
        }

        Assert.Single(warnings);
        Assert.Equal(LocalizationService.Instance["CopyRowFailed"], warnings[0]);
    }
}
