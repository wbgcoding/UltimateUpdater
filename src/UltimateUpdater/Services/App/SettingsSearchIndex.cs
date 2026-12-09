using System.Globalization;
using System.Text;
using Raffinert.FuzzySharp;

namespace UltimateUpdater.Services.App;

public record SettingsSearchEntry(string Section, string Title, string Text, object Anchor);

public static class SettingsSearchIndex
{
    public static IReadOnlyList<SettingsSearchEntry> Search(IEnumerable<SettingsSearchEntry> entries, string query, int max = 8)
    {
        var needle = Normalize(query.Trim());
        if (needle.Length == 0 || max <= 0) return [];
        return entries.Select((entry, order) =>
        {
            var title = Normalize(entry.Title);
            var text = Normalize(entry.Text);
            var titleHit = title.Contains(needle, StringComparison.Ordinal);
            var textHit = text.Contains(needle, StringComparison.Ordinal);
            var score = titleHit ? 100 : textHit ? 90 : needle.Length < 3 ? 0 :
                Math.Max(Fuzz.PartialRatio(needle, title), Fuzz.TokenSetRatio(needle, title + " " + text));
            return (entry, order, titleHit, score);
        }).Where(x => x.score >= 75).OrderByDescending(x => x.score)
          .ThenByDescending(x => x.titleHit).ThenBy(x => x.order).Take(max).Select(x => x.entry).ToList();
    }

    /// <summary>Lower case, culture-invariant, with the accents of every locale folded away (umlauts to the plain
    /// vowel, sharp s to ss), so a query typed without accents still finds the accented word.</summary>
    private static string Normalize(string value)
    {
        var folded = value.ToLowerInvariant().Replace("ß", "ss").Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(folded.Length);
        foreach (var character in folded)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
                builder.Append(character);
        }

        return builder.ToString().Normalize(NormalizationForm.FormC);
    }
}
