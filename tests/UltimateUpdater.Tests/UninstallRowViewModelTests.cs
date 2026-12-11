using System.IO;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Platform;
using UltimateUpdater.Services.Uninstall;
using UltimateUpdater.ViewModels.Uninstall;

namespace UltimateUpdater.Tests;

/// <summary>What one row of the uninstaller offers: its context menu and the buttons next to it.</summary>
[Collection("UiLanguage")]
public class UninstallRowViewModelTests
{
    private sealed class Calls
    {
        public List<string> Launched { get; } = [];

        public List<string> Copied { get; } = [];
    }

    private static UninstallRowViewModel Row(InstalledProgramEntry entry, Calls calls, UninstallPlan? plan = null)
    {
        var listing = new UninstallListing(
            entry,
            plan ?? new UninstallPlan { Method = UninstallMethod.QuietString, Executable = @"C:\Program Files\X\u.exe", Elevated = true },
            new UninstallRisk(CleanupRiskLevel.Safe, UninstallRiskReason.Ordinary, true));
        var actions = new UninstallRowActions(new LoggingService(_ => { }));
        actions.Launch = calls.Launched.Add;
        actions.LaunchFolder = calls.Launched.Add;
        actions.SetClipboardText = calls.Copied.Add;
        return new UninstallRowViewModel(listing) { Actions = actions };
    }

    private static InstalledProgramEntry Entry(string name = "Acme Tool", string publisher = "Acme Inc", string installLocation = "") => new()
    {
        Key = $@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{name}",
        Kind = UninstallEntryKind.Program,
        Name = name,
        Publisher = publisher,
        InstallLocation = installLocation,
    };

    [Fact]
    public void Open_folder_is_offered_only_for_an_existing_absolute_folder()
    {
        var folder = Path.Combine(Path.GetTempPath(), "uu-row-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var calls = new Calls();
            var existing = Row(Entry(installLocation: folder), calls);
            Assert.True(existing.HasFolder);
            existing.OpenFolderCommand.Execute(null);
            Assert.Equal([folder], calls.Launched);

            Assert.False(Row(Entry(installLocation: Path.Combine(folder, "gone")), new Calls()).HasFolder);
            Assert.False(Row(Entry(installLocation: "relative\\folder"), new Calls()).HasFolder);
            Assert.False(Row(Entry(installLocation: @"\\server\share\app"), new Calls()).HasFolder);
            Assert.False(Row(Entry(installLocation: string.Empty), new Calls()).HasFolder);

            var refused = new Calls();
            Row(Entry(installLocation: @"\\server\share\app"), refused).OpenFolderCommand.Execute(null);
            Assert.Empty(refused.Launched);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Copy_command_prefers_the_quiet_string()
    {
        var calls = new Calls();
        var both = Row(Entry() with { QuietUninstallString = "\"C:\\A\\u.exe\" /S", UninstallString = "\"C:\\A\\u.exe\"" }, calls);
        Assert.True(both.HasUninstallCommand);
        both.CopyUninstallCommandCommand.Execute(null);
        Assert.Equal(["\"C:\\A\\u.exe\" /S"], calls.Copied);

        var normalOnly = new Calls();
        Row(Entry() with { UninstallString = "\"C:\\A\\u.exe\"" }, normalOnly).CopyUninstallCommandCommand.Execute(null);
        Assert.Equal(["\"C:\\A\\u.exe\""], normalOnly.Copied);

        var none = new Calls();
        var bare = Row(Entry(), none);
        Assert.False(bare.HasUninstallCommand);
        bare.CopyUninstallCommandCommand.Execute(null);
        Assert.Empty(none.Copied);
        Assert.Empty(none.Launched);
    }

    [Fact]
    public void Copy_name_puts_the_name_on_the_clipboard()
    {
        var calls = new Calls();
        Row(Entry("Acme Tool"), calls).CopyNameCommand.Execute(null);
        Assert.Equal(["Acme Tool"], calls.Copied);
    }

    [Fact]
    public void Search_the_web_escapes_the_name_and_uses_https_only()
    {
        var calls = new Calls();
        var row = Row(Entry("A&B #1 = 100%", "Acme Inc"), calls);

        Assert.StartsWith("https://duckduckgo.com/?q=", row.SearchWebUrl, StringComparison.Ordinal);
        Assert.True(UriLauncher.IsAllowedUri(row.SearchWebUrl));
        Assert.Equal(row.SearchWebUrl.IndexOf('?'), row.SearchWebUrl.LastIndexOf('?'));
        var query = row.SearchWebUrl["https://duckduckgo.com/?q=".Length..];
        Assert.DoesNotContain('&', query);
        Assert.DoesNotContain('#', query);
        Assert.DoesNotContain(' ', query);
        Assert.Equal("A&B #1 = 100% Acme Inc", Uri.UnescapeDataString(query));

        row.SearchWebCommand.Execute(null);
        Assert.Equal([row.SearchWebUrl], calls.Launched);
    }

    private static UninstallRowViewModel RowOf(UninstallEntryKind kind, bool selectable, Calls calls)
    {
        var entry = Entry() with { Kind = kind };
        var plan = selectable
            ? new UninstallPlan { Method = UninstallMethod.QuietString, Executable = @"C:\Program Files\X\u.exe" }
            : new UninstallPlan { Method = UninstallMethod.Refused };
        var listing = new UninstallListing(entry, plan, new UninstallRisk(CleanupRiskLevel.Safe, UninstallRiskReason.Ordinary, selectable));
        var actions = new UninstallRowActions(new LoggingService(_ => { }));
        actions.Launch = calls.Launched.Add;
        return new UninstallRowViewModel(listing) { Actions = actions };
    }

    [Fact]
    public void The_Windows_Apps_button_shows_only_on_a_locked_program_or_a_refused_row()
    {
        LocalizationService.Instance.Apply("en");
        var calls = new Calls();

        Assert.True(RowOf(UninstallEntryKind.Program, selectable: false, calls).ShowsOpenWindowsApps);
        Assert.True(RowOf(UninstallEntryKind.StoreApp, selectable: false, calls).ShowsOpenWindowsApps);
        Assert.False(RowOf(UninstallEntryKind.Program, selectable: true, calls).ShowsOpenWindowsApps);
        Assert.False(RowOf(UninstallEntryKind.Driver, selectable: false, calls).ShowsOpenWindowsApps);
        Assert.False(RowOf(UninstallEntryKind.WindowsUpdate, selectable: false, calls).ShowsOpenWindowsApps);
        Assert.False(RowOf(UninstallEntryKind.Package, selectable: false, calls).ShowsOpenWindowsApps);

        var refused = RowOf(UninstallEntryKind.Program, selectable: true, calls);
        refused.State = UninstallRowState.Failed;
        refused.Reason = "Something else went wrong.";
        Assert.False(refused.ShowsOpenWindowsApps);
        refused.Reason = LocalizationService.Instance["UninstallRefusedUntrusted"];
        Assert.False(refused.ShowsOpenWindowsApps);    // the text alone says nothing: only the planner's refusal counts
        refused.WasRefused = true;
        Assert.True(refused.ShowsOpenWindowsApps);
    }

    [Fact]
    public void A_refused_row_keeps_the_Windows_Apps_button_after_a_language_switch()
    {
        var calls = new Calls();
        var refused = RowOf(UninstallEntryKind.Program, selectable: true, calls);
        var changed = new List<string?>();
        refused.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        LocalizationService.Instance.Apply("en");
        try
        {
            refused.Reason = LocalizationService.Instance["UninstallNotRemovable"];
            refused.WasRefused = true;
            refused.State = UninstallRowState.Failed;
            Assert.True(refused.ShowsOpenWindowsApps);

            LocalizationService.Instance.Apply("de");

            Assert.True(refused.ShowsOpenWindowsApps);
            Assert.Contains(nameof(UninstallRowViewModel.ShowsOpenWindowsApps), changed);
        }
        finally
        {
            LocalizationService.Instance.Apply("en");
        }
    }

    [Fact]
    public void The_Windows_Apps_button_opens_only_the_apps_page_of_Windows_Settings()
    {
        var calls = new Calls();
        var row = RowOf(UninstallEntryKind.Program, selectable: false, calls);

        row.OpenWindowsAppsCommand.Execute(null);

        Assert.Equal(["ms-settings:appsfeatures"], calls.Launched);
        Assert.True(UriLauncher.IsAllowedUri(calls.Launched[0]));
    }

    [Fact]
    public void Change_and_repair_are_offered_only_where_the_entry_allows_them()
    {
        const string Code = "{12345678-ABCD-4EF0-9A1B-0123456789AB}";
        var calls = new Calls();
        var plain = Row(Entry(), calls);
        Assert.False(plain.HasModifyCommand);
        Assert.False(plain.HasRepairCommand);

        var modify = Row(Entry() with { ModifyPath = @"C:\Program Files\X\setup.exe /modify" }, calls);
        Assert.True(modify.HasModifyCommand);
        Assert.False(modify.HasRepairCommand);
        Assert.False(Row(Entry() with { ModifyPath = @"C:\Program Files\X\setup.exe", NoModify = true }, calls).HasModifyCommand);

        Assert.True(Row(Entry() with { MsiProductCode = Code }, calls).HasRepairCommand);
        Assert.False(Row(Entry() with { MsiProductCode = Code, NoRepair = true }, calls).HasRepairCommand);
    }
}
