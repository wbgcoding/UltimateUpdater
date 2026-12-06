using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Models.Settings;

namespace UltimateUpdater.ViewModels.Settings;

// The outbound-traffic inventory shown in the About section.
public partial class SettingsViewModel : ObservableObject
{
    /// <summary>The full inventory, regardless of what is installed; <see cref="NetworkTargets"/> is what the window shows. Same order and grouping as the design doc's table, which is updated first.</summary>
    public static IReadOnlyList<NetworkTarget> NetworkTargetCatalog { get; } =
    [
        new(
            "api.github.com, release-assets.githubusercontent.com, objects.githubusercontent.com",
            "NetPurposeSelfUpdate",
            "SelfUpdate/*UpdateChannel.cs, SelfUpdate/UpdateMetadata.cs, SelfUpdate/UpdateDownload.cs, Sources/DevTools/GitHubReleaseSource.cs, Sources/SelfUpdatingToolSource.cs",
            []),
        new(
            "gitlab.com",
            "NetPurposeChangelog",
            "ViewModels/MainViewModel.cs",
            []),
        new(
            "www.nvidia.com, gfwsl.geforce.com",
            "NetPurposeNvidia",
            "Sources/Drivers/NvidiaDriverSource.cs",
            ["nvidia-driver"]),
        new(
            "pypi.org, registry.npmjs.org, community.chocolatey.org, api.nuget.org, rubygems.org, repo.packagist.org, static.rust-lang.org, www.powershellgallery.com, nodejs.org, www.python.org",
            "NetPurposePackageMeta",
            "Sources/PackageManagers/*.cs, PipxSource.cs, UvToolSource.cs, VoltaSource.cs, PyenvWinSource.cs",
            []),
        new(
            "dl.google.com, storage.googleapis.com, marketplace.visualstudio.com",
            "NetPurposeSdkMeta",
            "Sources/DevTools/AndroidSdkSource.cs, VsCodeExtensionSource.cs, FlutterSource.cs",
            []),
        new(
            "api.steampowered.com",
            "NetPurposeSteam",
            "Sources/Launchers/SteamSource.cs",
            ["steam"]),
        new(
            "registry.ollama.ai",
            "NetPurposeOllamaRemote",
            "Sources/DevTools/OllamaSource.cs",
            ["ollama"]),
        new(
            "127.0.0.1:11434",
            "NetPurposeOllamaLocal",
            "Sources/DevTools/OllamaSource.cs",
            ["ollama"]),
    ];

    /// <summary>The rows shown: everything whose owning sources are not all known to be missing. An empty <see cref="NetworkTarget.SourceIds"/> means the row is tied to no source and always shows (self-update, changelog fetch). A snapshot at construction, like <see cref="SourceToggles"/>.</summary>
    public IReadOnlyList<NetworkTarget> NetworkTargets { get; }

    public bool HasNetworkTargets => NetworkTargets.Count > 0;
}
