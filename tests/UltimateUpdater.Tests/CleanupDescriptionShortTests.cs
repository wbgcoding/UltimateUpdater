using System.Globalization;
using UltimateUpdater.Resources;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>Every cleanup row shows one short line under its title; the full sentence lives in the title tooltip.</summary>
public class CleanupDescriptionShortTests
{
    private static InstalledBrowser Fake(string id, string name, BrowserFamily family) =>
        new(id, name, family, [id], [new BrowserProfile("Default", $@"C:\fake\{id}\Default", $@"C:\fake\{id}\Default")]);

    /// <summary>The rows whose description is a plain key lookup: not the recycle bin (names its age limit), a custom task (its own summary) or a drive row (formatted with its media words and size).</summary>
    private static List<CleanupTarget> PlainRows()
    {
        CleanupCatalog.BrowsersForTest.Value =
        [
            Fake("edge", "Microsoft Edge", BrowserFamily.Chromium),
            Fake("firefox", "Firefox", BrowserFamily.Firefox),
        ];
        try
        {
            return CleanupCatalog.Build()
                .Where(t => t.Kind is not (CleanupKind.RecycleBin or CleanupKind.CustomTask) && t.DescriptionWordKeys.Count == 0)
                .ToList();
        }
        finally
        {
            CleanupCatalog.BrowsersForTest.Value = null;
        }
    }

    [Fact]
    public void Every_plain_row_has_a_short_description_in_every_language()
    {
        var rows = PlainRows();
        Assert.NotEmpty(rows);

        foreach (var row in rows)
        {
            var shortKey = CleanupItemViewModel.ShortDescriptionKey(row.DescriptionKey);
            foreach (var locale in new[] { "en", "de", "es", "fr", "it", "ja", "nl", "pl", "pt", "ro", "tr", "zh-Hans" })
            {
                var text = Strings.Get(shortKey, CultureInfo.GetCultureInfo(locale));
                Assert.False(string.IsNullOrWhiteSpace(text) || text == shortKey, $"{row.Id}: {shortKey} missing in {locale}");
            }
        }
    }

    [Fact]
    public void German_short_descriptions_fit_one_line()
    {
        foreach (var row in PlainRows())
        {
            var shortKey = CleanupItemViewModel.ShortDescriptionKey(row.DescriptionKey);
            var text = Strings.Get(shortKey, CultureInfo.GetCultureInfo("de"));
            Assert.True(text.Length <= 70, $"{shortKey} is {text.Length} characters in German");
            Assert.True(text.Length < Strings.Get(row.DescriptionKey, CultureInfo.GetCultureInfo("de")).Length || text.Length <= 45,
                $"{shortKey} is not shorter than its full text");
        }
    }
}
