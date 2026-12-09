using UltimateUpdater.Services.Cleanup;
using Subject = UltimateUpdater.Services.Uninstall.UninstallRiskClassifier.Subject;

namespace UltimateUpdater.Services.Uninstall;

internal static partial class UninstallRiskRules
{
    /// <summary>True when the entry is a launcher or an anti-cheat service (the GamePlatform table): such an entry keeps its own
    /// rule even when it sits in a game folder.</summary>
    internal static bool IsGamePlatform(Subject subject) => GamePlatform.Matches(subject);

    private static UninstallRisk? RateMicrosoft(Subject subject)
    {
        if (subject.Kind == UninstallEntryKind.StoreApp)
        {
            // A Store app is Microsoft's by its family's publisher id; a missing family falls back to the certificate.
            var microsoft = UninstallRiskClassifier.HasMicrosoftPublisherId(subject.Family)
                || (subject.Family.Length == 0 && MicrosoftPublisher.Matches(subject));
            if (!microsoft)
                return null;

            if (StorePowerShell.Matches(subject))
                return Rated(CleanupRiskLevel.Considered, UninstallRiskReason.DevRuntime);

            return StoreAllowlist.Matches(subject)
                ? Rated(CleanupRiskLevel.Considered, UninstallRiskReason.Microsoft)
                : Rated(CleanupRiskLevel.Risky, UninstallRiskReason.Microsoft);
        }

        if (subject.Kind != UninstallEntryKind.Program || !MicrosoftPublisher.Matches(subject))
            return null;

        if (MicrosoftPowerShell.Matches(subject))
            return Rated(CleanupRiskLevel.Considered, UninstallRiskReason.DevRuntime);

        if (MicrosoftSync.Matches(subject))
            return Rated(CleanupRiskLevel.Considered, UninstallRiskReason.Sync);

        return MicrosoftAllowlist.Matches(subject)
            ? Rated(CleanupRiskLevel.Considered, UninstallRiskReason.Microsoft)
            : Rated(CleanupRiskLevel.Risky, UninstallRiskReason.Microsoft);
    }

}
