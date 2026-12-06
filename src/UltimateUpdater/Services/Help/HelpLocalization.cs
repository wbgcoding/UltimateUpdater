using System.Globalization;
using System.Resources;
using UltimateUpdater.Resources;

namespace UltimateUpdater.Services.Help;

/// <summary>
/// The help window's prose, kept apart from <c>Strings*.resx</c>: it ships in English and German only, and every other
/// UI language shows the English text (the neutral resource), while titles and buttons stay translated.
/// </summary>
public static class HelpLocalization
{
    private static readonly ResourceManager Manager = new("UltimateUpdater.Resources.HelpStrings", typeof(HelpLocalization).Assembly);

    /// <summary>The text for <paramref name="key"/> in the app's current UI language; the key itself when it is unknown.</summary>
    public static string Get(string key) => Get(key, Strings.Culture);

    internal static string Get(string key, CultureInfo? culture) =>
        Manager.GetString(key, culture ?? CultureInfo.CurrentUICulture) ?? key;
}
