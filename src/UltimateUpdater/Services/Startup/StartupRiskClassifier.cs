using System.IO;
using UltimateUpdater.Services.Cleanup;
using static UltimateUpdater.Services.Startup.StartupReadHelpers;

namespace UltimateUpdater.Services.Startup;

internal static class StartupRiskClassifier
{
    private static readonly string[] DriverVendors =
    [
        "Realtek", "Synaptics", "ELAN", "Intel", "AMD", "NVIDIA", "Dolby", "Conexant", "Logitech", "Razer", "Corsair",
    ];

    private static readonly string[] SecurityVendors =
    [
        "ESET", "Kaspersky", "Bitdefender", "Avast", "AVG", "Avira", "Norton", "McAfee",
        "Sophos", "Trend Micro", "Malwarebytes", "F-Secure", "G DATA",
    ];

    internal static StartupEntry Classify(StartupEntry entry, string? windowsDirectory)
    {
        ArgumentNullException.ThrowIfNull(entry);

        var path = CleanText(entry.ExecutablePath);
        var publisher = CleanText(entry.Publisher);
        var isService = entry.Kind == StartupKind.Service;
        var critical = isService && CriticalServices.Names.Contains(entry.ServiceName ?? entry.Name);
        var microsoftTask = entry.Kind == StartupKind.Task &&
            entry.TaskPath is { Length: <= MaxValueLength } taskPath &&
            taskPath.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase);
        var microsoftService = isService && (IsUnderWindows(path, windowsDirectory) ||
            string.Equals(publisher, "Microsoft Corporation", StringComparison.OrdinalIgnoreCase));
        var locked = entry.Locked || entry.IsOwn || critical;

        StartupEntry Rated(CleanupRiskLevel level, StartupRiskReason reason) => entry with
        {
            Risk = level,
            RiskReason = reason,
            IsSystem = entry.IsSystem || critical || microsoftService || microsoftTask,
            Locked = locked,
        };

        // A missing executable never removes an existing lock or makes a system or security entry safe.
        if (critical)
            return Rated(CleanupRiskLevel.Risky, StartupRiskReason.SystemCritical);
        if (microsoftTask)
            return Rated(CleanupRiskLevel.Considered, StartupRiskReason.Microsoft);
        if (IsSecuritySoftware(entry, path, publisher))
            return Rated(CleanupRiskLevel.Risky, StartupRiskReason.Security);
        if (microsoftService)
            return Rated(CleanupRiskLevel.Considered, StartupRiskReason.Microsoft);
        if (entry.TargetMissing && !locked && !entry.IsSystem)
            return Rated(CleanupRiskLevel.Safe, StartupRiskReason.BrokenTarget);
        if (ContainsDriverVendor(path) || ContainsDriverVendor(publisher))
            return Rated(CleanupRiskLevel.Considered, StartupRiskReason.DriverHelper);
        if (entry.Kind == StartupKind.App && entry.Scope == StartupScope.Machine)
            return Rated(CleanupRiskLevel.Considered, StartupRiskReason.MachineScope);

        return Rated(CleanupRiskLevel.Safe, StartupRiskReason.None);
    }

    internal static string? ReasonKey(StartupRiskReason reason) => reason switch
    {
        StartupRiskReason.SystemCritical => "StartupRiskSystemCritical",
        StartupRiskReason.Microsoft => "StartupRiskMicrosoft",
        StartupRiskReason.DriverHelper => "StartupRiskDriverHelper",
        StartupRiskReason.Security => "StartupRiskSecurity",
        StartupRiskReason.MachineScope => "StartupRiskMachineScope",
        StartupRiskReason.BrokenTarget => "StartupRiskBrokenTarget",
        _ => null,
    };

    private static bool IsSecuritySoftware(StartupEntry entry, string? path, string? publisher)
    {
        if (entry.Kind is not (StartupKind.App or StartupKind.Service))
            return false;

        return string.Equals(entry.Name, "Windows Security", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(entry.DisplayName, "Windows Security", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(entry.Name, "SecurityHealth", StringComparison.OrdinalIgnoreCase) ||
            (entry.Location == StartupLocation.StoreApp &&
                entry.Name.StartsWith(@"Microsoft.SecHealthUI_8wekyb3d8bbwe\", StringComparison.OrdinalIgnoreCase)) ||
            IsWindowsSecurityImage(Path.GetFileName(path)) ||
            (publisher is not null && SecurityVendors.Any(vendor => ContainsSecurityVendor(publisher, vendor)));
    }

    private static bool IsWindowsSecurityImage(string? fileName) =>
        string.Equals(fileName, "SecurityHealthSystray.exe", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(fileName, "SecHealthUI.exe", StringComparison.OrdinalIgnoreCase);

    private static bool ContainsDriverVendor(string? value) =>
        value is not null && DriverVendors.Any(vendor => value.Contains(vendor, StringComparison.OrdinalIgnoreCase));

    private static bool ContainsSecurityVendor(string publisher, string vendor)
    {
        for (var start = 0; start < publisher.Length;)
        {
            var match = publisher.IndexOf(vendor, start, StringComparison.OrdinalIgnoreCase);
            if (match < 0)
                return false;

            var end = match + vendor.Length;
            // Accept names like NortonLifeLock, but do not match brand fragments inside unrelated names.
            if ((match == 0 || !char.IsLetterOrDigit(publisher[match-1])) &&
                (vendor != "AVG" || end == publisher.Length || !char.IsLetterOrDigit(publisher[end])))
            {
                return true;
            }

            start = end;
        }

        return false;
    }

    private static bool IsUnderWindows(string? image, string? windowsDirectory)
    {
        if (image is null || string.IsNullOrWhiteSpace(windowsDirectory))
            return false;

        var root = windowsDirectory.TrimEnd('\\', '/').Replace('/', '\\');
        if (root.Length < 3 || !char.IsAsciiLetter(root[0]) || root[1] != ':' || root[2] != '\\')
            return false;

        var path = image.Replace('/', '\\');
        if (!path.StartsWith(root + '\\', StringComparison.OrdinalIgnoreCase))
            return false;

        // Check the spelling only. A path is inventory data and must not lead to file or network access.
        var relative = path[(root.Length + 1)..];
        return relative.IndexOfAny([':', '*', '?', '<', '>', '|', '"']) < 0 &&
            !relative.Any(char.IsControl) &&
            relative.Split('\\').All(segment => segment.Length > 0 && segment.TrimEnd('.', ' ') == segment);
    }
}
