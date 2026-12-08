using UltimateUpdater.Models;
using UltimateUpdater.Services.App;
using UltimateUpdater.Services.Sources;
using UltimateUpdater.Services.Sources.Shared;
using UltimateUpdater.ViewModels.Main;

namespace UltimateUpdater.Tests;

/// <summary>The "Runs" block of the row's hover text: the command a tool-driven source runs, or one sentence for a hand-off.</summary>
[Collection("UiLanguage")]
public class InstallDescriptionTests
{
    private sealed class SourceActions(IUpdateSource source) : IRowActions
    {
        public bool CanStart(UpdateItem item) => false;
        public bool CanUninstall(UpdateItem item) => false;
        public void Start(UpdateRowViewModel row) { }
        public void Uninstall(UpdateRowViewModel row) { }

        public InstallDescription? DescribeInstall(UpdateItem item) =>
            source.DescribeInstall(item) is { } text ? new InstallDescription(text, source.DescribesCommand) : null;
    }

    private static UpdateItem Item(string sourceId, string id = "Vendor.App") => new()
    {
        Id = id,
        SourceId = sourceId,
        Category = UpdateCategory.Software,
        Name = "App",
        InstalledVersion = "1.0",
        AvailableVersion = "1.1",
    };

    [Fact]
    public void Winget_row_describes_its_upgrade_command()
    {
        IUpdateSource source = new WingetSource(new LoggingService());
        var row = new UpdateRowViewModel(Item("winget"), actions: new SourceActions(source));

        Assert.True(source.DescribesCommand);
        Assert.StartsWith("winget upgrade --id Vendor.App --exact --silent", row.WhatRunsCommand);
        Assert.Null(row.WhatRunsSentence);
        Assert.True(row.HasWhatRuns);

        var scope = LocalizationService.Instance[row.NeedsAdmin ? "WhatRunsScopeMachine" : "WhatRunsScopeUser"];
        Assert.Contains(scope, row.WhatRunsText);
        Assert.Equal(row.NeedsAdmin, row.WhatRunsText.Contains(LocalizationService.Instance["InstallQueueNeedsAdminTooltip"]));
    }

    [Fact]
    public void A_command_line_source_describes_its_own_install_arguments()
    {
        IUpdateSource source = new GcloudComponentSource(new LoggingService());

        Assert.Equal("gcloud components update --quiet", source.DescribeInstall(Item("gcloud")));
        Assert.True(source.DescribesCommand);
    }

    [Fact]
    public void Windows_update_row_uses_the_sentence()
    {
        IUpdateSource source = new WindowsUpdateSource(new LoggingService());
        var row = new UpdateRowViewModel(Item("windowsupdate", "KB5000001"), actions: new SourceActions(source));

        Assert.False(source.DescribesCommand);
        Assert.Equal(LocalizationService.Instance["WhatRunsWindowsUpdate"], row.WhatRunsSentence);
        Assert.Null(row.WhatRunsCommand);
        Assert.Contains(LocalizationService.Instance["WhatRunsScopeMachine"], row.WhatRunsText);
    }

    [Fact]
    public void A_launcher_row_names_the_launcher()
    {
        IUpdateSource source = new SteamSource(new LoggingService());
        var row = new UpdateRowViewModel(Item("steam", "12345"), actions: new SourceActions(source));

        Assert.Equal(string.Format(LocalizationService.Instance["WhatRunsLauncher"], "Steam"), row.WhatRunsSentence);
    }

    [Fact]
    public void A_row_without_a_description_shows_no_block()
    {
        var row = new UpdateRowViewModel(Item("npm"));

        Assert.False(row.HasWhatRuns);
        Assert.Equal(string.Empty, row.WhatRunsText);
    }

    [Fact]
    public void Argument_with_spaces_is_quoted()
    {
        var text = InstallCommandText.Join(@"C:\Tools\tool.exe", ["install", "my package", "say \"hi\"", "plain"]);

        Assert.Equal("tool install \"my package\" \"say \\\"hi\\\"\" plain", text);
    }
}
