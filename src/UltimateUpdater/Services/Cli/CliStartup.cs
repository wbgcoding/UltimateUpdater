using System.Globalization;
using System.IO;
using System.Text.Json;
using UltimateUpdater.Resources;

namespace UltimateUpdater.Services.Cli;

/// <summary>
/// What the command line needs before the settings are loaded: the one error line that follows the app language. The
/// language comes from a bounded read of settings.json, never from the settings service (loading that could write or
/// repair the file, and this runs while another copy owns it).
/// </summary>
internal static class CliStartup
{
    private const long MaxSettingsBytes = 4L * 1024 * 1024;

    /// <summary>The "already running" line in the app language, naming exit code 3.</summary>
    public static string AlreadyRunningText(string languageSetting)
    {
        var culture = ResolveCulture(languageSetting);
        return string.Format(culture, Strings.Get("CliAlreadyRunning", culture), CliRunner.ExitAlreadyRunning);
    }

    /// <summary>
    /// The saved language setting ("system" or a language code) or "system" when the file is missing, too large,
    /// unreadable or has no usable value.
    /// </summary>
    public static string ReadSavedLanguage(string settingsPath)
    {
        try
        {
            var info = new FileInfo(settingsPath);
            if (!info.Exists || info.Length > MaxSettingsBytes)
                return "system";

            using var stream = File.OpenRead(settingsPath);
            using var document = JsonDocument.Parse(stream, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });

            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (string.Equals(property.Name, "language", StringComparison.OrdinalIgnoreCase)
                    && property.Value.ValueKind == JsonValueKind.String)
                {
                    return property.Value.GetString() ?? "system";
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            // Falls back to the Windows language below.
        }

        return "system";
    }

    /// <summary>A shipped language code gives its culture, anything else the Windows display language (English when not shipped).</summary>
    internal static CultureInfo ResolveCulture(string languageSetting) =>
        LocalizationService.SupportedLanguages.Contains(languageSetting, StringComparer.Ordinal)
            ? new CultureInfo(languageSetting)
            : LocalizationService.ResolveSystemCulture(CultureInfo.InstalledUICulture);
}
