using UltimateUpdater.Services.Cleanup.CustomTasks;

namespace UltimateUpdater.Tests;

public class CustomCleanupNamePatternTests
{
    private static readonly DateTime Now = new(2025, 7, 9, 15, 4, 0);

    [Fact]
    public void Renders_every_token_and_keeps_literal_text()
    {
        var pattern = "Copy {name}{ext} {dd}-{MM}-{yyyy} {yy} {HH}{mm} {task} {other}";
        var result = CustomCleanupNamePattern.Render(pattern, "Report.pdf", Now, "Weekly", zip: false, wholeTask: false);

        Assert.Equal("Copy Report.pdf 09-07-2025 25 1504 Weekly {other}", result);
        Assert.Equal(new[] { "{name}", "{ext}", "{dd}", "{MM}", "{yyyy}", "{yy}", "{HH}", "{mm}", "{task}" },
            CustomCleanupNamePattern.Tokens);
    }

    [Fact]
    public void Replaces_invalid_characters_and_keeps_unicode() =>
        Assert.Equal("Ä_報告___", CustomCleanupNamePattern.Render("Ä:{name}?*/", "報告.txt", Now));

    [Fact]
    public void Caps_the_name_without_breaking_a_surrogate_pair_or_the_zip_extension()
    {
        var pattern = new string('a', 115) + "📁" + new string('b', 20);
        var zipped = CustomCleanupNamePattern.Render(pattern, "report.txt", Now, "", zip: true, wholeTask: false);

        Assert.Equal(120, CustomCleanupNamePattern.Render(new string('a', 150), "report.txt", Now).Length);
        Assert.Equal(new string('a', 115) + ".zip", zipped);
    }

    [Theory]
    [InlineData("{name}", "April.2025.zip")]
    [InlineData("{name}.ZIP", "April.2025.ZIP")]
    public void Appends_zip_only_when_missing_and_keeps_a_whole_task_name(string pattern, string expected) =>
        Assert.Equal(expected, CustomCleanupNamePattern.Render(pattern, "April.2025", Now, "April.2025", zip: true, wholeTask: true));

    [Fact]
    public void Does_not_treat_replacement_text_as_another_token() =>
        Assert.Equal("{yyyy}.zip", CustomCleanupNamePattern.Render("{task}", "a.txt", Now, "{yyyy}", zip: true, wholeTask: false));
}
