using System.Collections.Generic;
using UltimateUpdater.Models;

namespace UltimateUpdater.Tests;

/// <summary>A language switch must re-raise every row text that is built in code.</summary>
public class UpdateRowLocalizedTextTests
{
    [Fact]
    public void A_language_change_refreshes_the_stop_button_tooltip()
    {
        var row = new UpdateRowViewModel(new UpdateItem
        {
            Id = "x",
            SourceId = "winget",
            Category = UpdateCategory.Software,
            Name = "Example",
        });
        var raised = new List<string?>();
        row.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        row.RefreshLocalizedText();

        Assert.Contains(nameof(UpdateRowViewModel.StopSingleTooltip), raised);
    }
}
