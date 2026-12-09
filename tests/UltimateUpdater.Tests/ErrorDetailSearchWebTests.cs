using UltimateUpdater.ViewModels.Popups;

namespace UltimateUpdater.Tests;

/// <summary>"Search the web" on the error window: a browser search with the program name and the code, nothing else.</summary>
public class ErrorDetailSearchWebTests
{
    private static ErrorDetailViewModel Build(string name, string detail, string? explanation = null) =>
        new(name, "winget", "1.0 → 2.0", detail, new LoggingService(), explanation);

    [Fact]
    public void Search_url_has_only_name_and_code()
    {
        var viewModel = Build("7-Zip", @"Installer failed. See C:\Users\someone\AppData\Local\Temp\log.txt, error 0x80070005 at step 3");

        Assert.True(viewModel.ShowSearchWebButton);
        Assert.Equal("https://www.google.com/search?q=%227-Zip%22%200x80070005", viewModel.SearchWebUrl);
        Assert.DoesNotContain("someone", viewModel.SearchWebUrl!);
        Assert.DoesNotContain("1.0", viewModel.SearchWebUrl!);
    }

    [Fact]
    public void A_decimal_code_is_written_as_a_number_and_the_name_is_encoded()
    {
        var viewModel = Build("Notepad++ & Co", "Something failed with error code 1603 and no more detail.");

        Assert.Equal("https://www.google.com/search?q=%22Notepad%2B%2B%20%26%20Co%22%201603", viewModel.SearchWebUrl);
    }

    [Fact]
    public void The_command_opens_exactly_that_address()
    {
        var viewModel = Build("7-Zip", "failed with error 0x80070005");
        var opened = new List<string>();
        viewModel.WebOpener = opened.Add;

        viewModel.SearchWebCommand.Execute(null);

        Assert.Equal([viewModel.SearchWebUrl!], opened);
    }

    [Fact]
    public void No_button_without_an_unknown_code()
    {
        var noCode = Build("7-Zip", "Something went wrong. No further detail.");
        var explained = Build("7-Zip", "Installer failed with exit code: 1602", explanation: "already explained");
        var opened = new List<string>();
        noCode.WebOpener = opened.Add;

        Assert.False(noCode.ShowSearchWebButton);
        Assert.Null(noCode.SearchWebUrl);
        Assert.False(explained.ShowSearchWebButton);

        noCode.SearchWebCommand.Execute(null);
        Assert.Empty(opened);
    }
}
