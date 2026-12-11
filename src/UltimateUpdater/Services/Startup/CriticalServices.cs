using System.Collections.Frozen;

namespace UltimateUpdater.Services.Startup;

internal static class CriticalServices
{
    /// <summary>Names that are protected but missing on some builds (removed or not shipped), so a clean-Windows registry check skips them.</summary>
    internal static IReadOnlySet<string> OptionalNames { get; } = new[] { "SgrmBroker", "MDCoreSvc", "Sense", "TextInputManagementService" }
        .ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    internal static IReadOnlySet<string> Names { get; } = new[]
    {
        "RpcSs", "RpcEptMapper", "DcomLaunch", "LSM", "Winmgmt", "EventLog", "BFE", "mpssvc",
        "WinDefend", "WdNisSvc", "SecurityHealthService", "CryptSvc", "Dhcp", "Dnscache", "nsi", "NlaSvc",
        "Power", "PlugPlay", "ProfSvc", "Schedule", "SamSs", "gpsvc", "AudioEndpointBuilder", "Audiosrv",
        "BrokerInfrastructure", "CoreMessagingRegistrar", "SystemEventsBroker", "StateRepository", "TimeBrokerSvc",
        "UserManager", "LanmanWorkstation", "Wcmsvc", "WinHttpAutoProxySvc", "EventSystem", "SENS",
        "ShellHWDetection", "Themes", "TrustedInstaller", "wuauserv", "UsoSvc", "BITS", "msiserver", "KeyIso",
        "VaultSvc", "AppXSvc", "ClipSVC", "camsvc", "TokenBroker", "WlanSvc", "Netman", "netprofm", "iphlpsvc",
        "FontCache", "sppsvc", "LicenseManager", "WpnService", "CDPSvc", "DispBrokerDesktopSvc", "DeviceInstall",
        "DsmSvc", "StorSvc", "Appinfo", "seclogon",
        // Security services: switching one off weakens the PC without any visible symptom.
        "wscsvc", "Sense", "SgrmBroker", "MDCoreSvc",
        // Sign-in, policy, restore points and typing: a changed start type breaks Hello, AppLocker, domain sign-in, the
        // restore points the uninstaller relies on, IPsec policy or the keyboard on Windows 11.
        "NgcSvc", "NgcCtnrSvc", "WbioSrvc", "AppIDSvc", "Netlogon", "VSS", "swprv", "TextInputManagementService", "PolicyAgent",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
}
