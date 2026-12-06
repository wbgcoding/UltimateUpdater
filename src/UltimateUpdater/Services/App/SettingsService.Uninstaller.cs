using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Uninstall;

namespace UltimateUpdater.Services.App;

public sealed partial class SettingsService
{
    private static void NormalizeUninstallerFilter(AppSettings settings)
    {
        settings.UninstallerFilterRisks = KnownEnumNames<CleanupRiskLevel>(settings.UninstallerFilterRisks);
        settings.UninstallerFilterKinds = KnownEnumNames<UninstallEntryKind>(settings.UninstallerFilterKinds);
        settings.UninstallerFilterMinMegabytes = Math.Clamp(
            settings.UninstallerFilterMinMegabytes, 0, AppSettings.MaxUninstallerFilterMegabytes);
        // Unknown or missing text (hand edit) means the default level.
        if (settings.UninstallerSuggestionSensitivity is not { } level
            || !Enum.GetNames<UninstallSuggestionSensitivity>().Contains(level, StringComparer.Ordinal))
            settings.UninstallerSuggestionSensitivity = nameof(UninstallSuggestionSensitivity.Normal);
    }

    private static List<string> KnownEnumNames<T>(List<string>? names) where T : struct, Enum =>
        names is null ? [] : Enum.GetNames<T>().Intersect(names, StringComparer.Ordinal).ToList();
}
