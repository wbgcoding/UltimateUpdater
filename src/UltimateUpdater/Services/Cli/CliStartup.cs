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

    /// <summary>
    /// Moves the process into the system folder. A command line run starts in whatever folder the caller stands in, and
    /// the tools it launches (pip, dotnet tool, cargo, vcpkg, rustup, bun) read code or configuration from the current
    /// directory and its parents; a repository the user merely changed into must never steer them. Called before any
    /// service is built. <paramref name="setCurrent"/> is the test seam; the default sets the real working directory.
    /// </summary>
    public static void EnterSafeWorkingDirectory(Action<string>? setCurrent = null)
    {
        var target = Environment.SystemDirectory;
        try
        {
            (setCurrent ?? SetCurrentDirectory)(target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // The caller's folder may be gone or locked; the run goes on and its children keep that folder.
        }
    }

    private static void SetCurrentDirectory(string path) => Environment.CurrentDirectory = path;

    /// <summary>The "already running" line in the app language, naming exit code 3.</summary>
    public static string AlreadyRunningText(string languageSetting)
    {
        var culture = ResolveCulture(languageSetting);
        return string.Format(culture, Strings.Get("CliAlreadyRunning", culture), CliRunner.ExitAlreadyRunning);
    }

    /// <summary>The "cannot take the lock" line in the app language: the name is held by something that is not this user's copy.</summary>
    public static string LockUnavailableText(string languageSetting)
    {
        var culture = ResolveCulture(languageSetting);
        return string.Format(culture, Strings.Get("CliLockUnavailable", culture), CliRunner.ExitAlreadyRunning);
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
