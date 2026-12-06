using System.Collections.Frozen;

namespace UltimateUpdater.Services.Startup;

internal static class CriticalServices
{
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
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
}
