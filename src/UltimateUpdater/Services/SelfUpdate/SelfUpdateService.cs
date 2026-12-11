using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using UltimateUpdater.Services.Sources;

namespace UltimateUpdater.Services.SelfUpdate;

/// <param name="SignatureAsset">The release's <c>&lt;asset&gt;.sig</c>; null when the release carries none,
/// which the download then refuses.</param>
/// <param name="ChecksumSignatureAsset">The signature of the checksum file itself; null when the release has
/// none, which the download refuses the same way.</param>
public sealed record AvailableUpdate(
    string Version, ReleaseAsset Asset, ReleaseAsset ChecksumAsset, string ReleaseNotes, ReleaseAsset? SignatureAsset = null,
    ReleaseAsset? ChecksumSignatureAsset = null);

/// <summary>What a check concluded. <see cref="Failed"/> is "could not tell" (network, timeout, unreadable
/// feed), never to be shown as "up to date". <see cref="FoundManual"/> is a newer release this copy cannot
/// take by itself (a portable copy on ARM64: the only portable file is x64); it is only pointed at, never
/// downloaded.</summary>
public enum SelfUpdateCheckOutcome { None, Found, Failed, FoundManual }

/// <param name="ManualVersion">The newer version of a <see cref="SelfUpdateCheckOutcome.FoundManual"/> result.</param>
public sealed record SelfUpdateCheckResult(
    SelfUpdateCheckOutcome Outcome, AvailableUpdate? Update = null, string? ManualVersion = null);

/// <summary>Why a download did not produce a verified file: the network never delivered it, or what arrived
/// was refused by a verification step. <see cref="SignatureInvalid"/> is the signature check in particular:
/// missing, malformed or not matching the release key, which the user is told differently.</summary>
public enum SelfUpdateDownloadOutcome { Downloaded, NetworkFailed, VerificationFailed, SignatureInvalid }

/// <summary>Where a self-update is: bytes arriving, or the finished file being checked.</summary>
public enum SelfUpdatePhase { Downloading, Verifying }

/// <summary>What <see cref="SelfUpdateService.Apply"/> did: handed over to the new copy or the Setup, the user
/// declined the elevation prompt (the verified file is kept for a second try), or it failed.</summary>
public enum SelfUpdateApplyResult { Started, Declined, Failed }

/// <summary>One progress reading; <see cref="Total"/> is null when the server did not say how big the file
/// is.</summary>
public readonly record struct SelfUpdateProgress(SelfUpdatePhase Phase, long Read = 0, long? Total = null);

public sealed record SelfUpdateDownloadResult(SelfUpdateDownloadOutcome Outcome, string? Path = null);

/// <summary>
/// Self-update against GitHub Releases. Every step fails CLOSED: an unreadable
/// response, a missing checksum, a size mismatch or a digest mismatch all abort and delete the
/// download rather than proceeding. Nothing is ever executed that was not hash-verified first.
/// </summary>
public sealed partial class SelfUpdateService
{
    private const string ReleasesApi = "https://api.github.com/repos/wbgcoding/UltimateUpdater/releases";
    private const string ChecksumFileName = "SHA256SUMS.txt";

    /// <summary>Appended to an asset's name to get the file holding its signature.</summary>
    private const string SignatureSuffix = ".sig";

    /// <summary>Refuse anything implausibly large before writing it to disk.</summary>
    private const long MaxAssetBytes = 300L * 1024 * 1024;

    /// <summary>
    /// The shared client has no timeout on purpose: its 100 second default also covers reading the body,
    /// and these artifacts are well over 100 MB. Each operation carries its own deadline instead: seconds
    /// for the small JSON check, generous but finite for the download.
    /// </summary>
    private static readonly TimeSpan CheckTimeout = ExternalCallTimeouts.Long;

    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(30);

    /// <summary>GitHub serves release downloads from release-assets.githubusercontent.com; the older
    /// objects.githubusercontent.com host stays allowed for assets still redirected there.</summary>
    private static readonly string[] AllowedHosts =
        ["api.github.com", "github.com", "release-assets.githubusercontent.com", "objects.githubusercontent.com"];

    /// <summary>Name prefix of the per-download staging folder (see <c>DownloadVerifiedAsync</c>).</summary>
    internal const string StagingFolderPrefix = "UltimateUpdater-update-";

    /// <summary>Letters and digits only: an extension taken from a release asset gets no more than that.</summary>
    private static readonly System.Buffers.SearchValues<char> SafeExtensionChars =
        System.Buffers.SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789");

    private readonly HttpClient _httpClient;
    private readonly LoggingService _logging;
    private readonly IUpdateChannel _channel;

    /// <summary>Holds the verified artifact open so it cannot be swapped before it is executed.</summary>
    private FileStream? _verified;

    /// <summary>The pin of a Setup that was started and may still run from its file. Kept apart from
    /// <see cref="_verified"/> so a later download (a cancelled quit lets the user click Install again)
    /// cannot release it and let the file be replaced under the running Setup.</summary>
    private FileStream? _handedOverSetup;

    /// <summary>The digest the verified artifact actually hashed to; see <see cref="ApplyPortable"/>.</summary>
    private string? _verifiedDigest;

    /// <summary>The version the currently held artifact was verified as; carried from download to apply
    /// purely so the "applied" log line can name it; <see cref="Apply"/> only ever takes a path.</summary>
    private string? _verifiedVersion;

    /// <summary>Where the running image lives; a test points it at a temp folder so the portable swap never
    /// touches the test host's own executable.</summary>
    private readonly Func<string?>? _currentImagePath;

    /// <summary>The key releases must be signed with; a test passes its own so no real key is ever needed.</summary>
    private readonly string _publicKeyPem;

    /// <summary>Whether this copy was set up by the installer; decides which asset it may take. A test passes its
    /// own.</summary>
    private readonly Func<bool> _isInstalled;

    /// <summary>Starts the installer for an installed copy; a test replaces it so no process is ever
    /// launched.</summary>
    private readonly Func<ProcessStartInfo, Process?> _startSetup;

    /// <summary>The app's logs folder, whose <c>setup</c> subfolder takes the install log of the Setup this
    /// service starts; null means no log. A test that replaces the Setup start never writes to the real
    /// folder.</summary>
    private readonly Func<string?> _setupLogsDirectory;

    /// <summary>The architecture this copy runs as; null is the process architecture. A test passes its own.</summary>
    private readonly Architecture? _architecture;

    public SelfUpdateService(
        HttpClient httpClient, LoggingService logging, IUpdateChannel channel, Func<string?>? currentImagePath = null,
        string? publicKeyPem = null, Func<bool>? isInstalled = null, Func<ProcessStartInfo, Process?>? startSetup = null,
        string? setupLogsDirectory = null, Architecture? architecture = null)
    {
        _architecture = architecture;
        _isInstalled = isInstalled ?? (() => AppPaths.IsInstalled);
        _startSetup = startSetup ?? Process.Start;
        _setupLogsDirectory = () => setupLogsDirectory ?? (startSetup is null ? AppPaths.LogsDirectory : null);
        _httpClient = httpClient;
        _logging = logging;
        _channel = channel;
        _currentImagePath = currentImagePath;
        _publicKeyPem = publicKeyPem ?? ReleaseSignature.ReleasePublicKeyPem;
    }

    /// <summary>
    /// The running version including a prerelease suffix ("0.4.0-beta.1"), which the assembly version cannot
    /// carry. The csproj sets InformationalVersion to $(Version) without the commit hash.
    /// </summary>
    public static string CurrentVersion { get; } = ReadCurrentVersion();

    private static string ReadCurrentVersion()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
            return informational.Split('+')[0];

        return assembly.GetName().Version?.ToString(3) ?? "0.0.0";
    }

    public bool IsAvailable => _channel.IsAvailable;

    /// <summary>
    /// None when there is nothing newer (or the release carries no verifiable artifact); Failed when the
    /// check itself could not be completed, so the caller never reports "up to date" for it.
    /// </summary>
    public async Task<SelfUpdateCheckResult> CheckAsync(CancellationToken cancellationToken)
    {
        if (!_channel.IsAvailable)
            return new SelfUpdateCheckResult(SelfUpdateCheckOutcome.None);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(CheckTimeout);

        try
        {
            var json = await _channel.GetStringAsync(_httpClient, ReleasesApi, deadline.Token);
            if (json is null)
                return new SelfUpdateCheckResult(SelfUpdateCheckOutcome.Failed);

            // The channel decides whether pre-releases count; the shipping channel takes none.
            if (!UpdateManifest.TryParseRelease(json, _channel.AllowPrereleases, out var release))
            {
                _logging.EventFailed(ActivityLog.SelfUpdate, "check: the release feed could not be read");
                return new SelfUpdateCheckResult(SelfUpdateCheckOutcome.Failed);
            }

            if (release is null || !UpdateManifest.IsNewer(CurrentVersion, release.Version))
                return new SelfUpdateCheckResult(SelfUpdateCheckOutcome.None);

            // No download exists for this copy: say so instead of reporting "up to date" forever. Nothing is
            // fetched or verified here, the user takes the setup from the release page.
            if (!_isInstalled() && (_architecture ?? RuntimeInformation.ProcessArchitecture) == Architecture.Arm64)
            {
                _logging.Event(ActivityLog.SelfUpdate, ActivityLog.SelfUpdateFound(release.Version) + " (manual: portable copy on ARM64)");
                return new SelfUpdateCheckResult(SelfUpdateCheckOutcome.FoundManual, ManualVersion: release.Version);
            }

            var asset = SelectAssetForThisMachine(release);
            var checksums = release.Assets.FirstOrDefault(a =>
                string.Equals(a.Name, ChecksumFileName, StringComparison.OrdinalIgnoreCase));

            if (asset is null || checksums is null)
            {
                // an unsigned/unverifiable release is not an update we will take
                _logging.EventFailed(ActivityLog.SelfUpdate, "check: no verified artifact for this release");
                return new SelfUpdateCheckResult(SelfUpdateCheckOutcome.None);
            }

            _logging.Event(ActivityLog.SelfUpdate, ActivityLog.SelfUpdateFound(release.Version));
            // A release without a signature file is still offered: the download refuses it with the signature
            // message, so the user learns why instead of the update silently never appearing.
            var signature = release.Assets.FirstOrDefault(a =>
                string.Equals(a.Name, asset.Name + SignatureSuffix, StringComparison.OrdinalIgnoreCase));
            var checksumSignature = release.Assets.FirstOrDefault(a =>
                string.Equals(a.Name, ChecksumFileName + SignatureSuffix, StringComparison.OrdinalIgnoreCase));

            return new SelfUpdateCheckResult(
                SelfUpdateCheckOutcome.Found,
                new AvailableUpdate(release.Version, asset, checksums, release.ReleaseNotes, signature, checksumSignature));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // our own deadline, not the caller's: a check that hangs is a failed check, not a cancelled app
            _logging.EventFailed(ActivityLog.SelfUpdate, "check timed out");
            return new SelfUpdateCheckResult(SelfUpdateCheckOutcome.Failed);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            _logging.EventFailed(ActivityLog.SelfUpdate, $"check failed: {ex.Message}");
            return new SelfUpdateCheckResult(SelfUpdateCheckOutcome.Failed);
        }
    }

    /// <summary>
    /// Downloads and verifies the artifact. On success the result carries the verified file path; otherwise
    /// nothing is left on disk and the outcome says whether the network failed (worth retrying) or a
    /// verification step refused the file (not).
    /// </summary>
    public async Task<SelfUpdateDownloadResult> DownloadVerifiedAsync(
        AvailableUpdate update, CancellationToken cancellationToken, IProgress<SelfUpdateProgress>? progress = null)
    {
        var callerToken = cancellationToken;

        // Nothing from the release feed may shape this path. The version is the raw tag name, and
        // ParseSemver discards a "+build" suffix, so a tag carrying path separators would pass the
        // is-this-newer check and have the download land outside %TEMP%. The GUID names the file; the
        // extension is the only thing taken from the asset, and only after it is checked.
        var extension = Path.GetExtension(update.Asset.Name);
        if (extension.Length is 0 or > 8 || extension.AsSpan(1).ContainsAnyExcept(SafeExtensionChars))
            extension = ".bin";

        // A fresh folder of its own, created right before the download: the installer may elevate and load
        // DLLs from the folder it runs in, which the shared temp root (writable by any process of this
        // user) must never be.
        var stagingFolder = FileDeletion.NewStagingFolderPath(Path.GetTempPath(), StagingFolderPrefix);
        var targetPath = Path.Combine(stagingFolder, $"UltimateUpdater-{Guid.NewGuid():N}{extension}");

        // Everything below runs under the caller's token AND this deadline.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(DownloadTimeout);
        cancellationToken = deadline.Token;

        // A verified download of an earlier attempt that is still pinned (it was never started) is dropped
        // now, file and folder with it, instead of being orphaned when the pin is replaced below. One that
        // already handed over to a running Setup has no digest left and stays untouched.
        if (_verified is not null && _verifiedDigest is not null)
            DiscardVerified(_verified.Name);

        // Every way out except a verified file leaves nothing behind: pin released, file and folder removed.
        var succeeded = false;
        try
        {
            // Refused before a single byte of the installer is fetched: with no usable key or no signature
            // file the download could only end in a refusal.
            if (!ReleaseSignature.IsUsableKey(_publicKeyPem))
            {
                _logging.EventFailed(ActivityLog.SelfUpdate, "no usable release key is built in; refusing the update");
                return new SelfUpdateDownloadResult(SelfUpdateDownloadOutcome.SignatureInvalid);
            }

            // The artifact signature covers bytes only, so the name decides what Apply does with them: a signed
            // portable exe renamed to a Setup name would otherwise be started elevated as an installer. Only the
            // exact name for this install kind is taken.
            var acceptedNames = AcceptedAssetNames(_isInstalled(), update.Version);
            if (!acceptedNames.Contains(update.Asset.Name, StringComparer.Ordinal))
            {
                _logging.EventFailed(ActivityLog.SelfUpdate, $"'{update.Asset.Name}' is not the artifact this install takes; refusing the update");
                return new SelfUpdateDownloadResult(SelfUpdateDownloadOutcome.SignatureInvalid);
            }

            if (update.SignatureAsset is null || update.ChecksumSignatureAsset is null)
            {
                _logging.EventFailed(ActivityLog.SelfUpdate, "release is missing a signature file");
                return new SelfUpdateDownloadResult(SelfUpdateDownloadOutcome.SignatureInvalid);
            }

            var signatureText = await _channel.GetStringAsync(_httpClient, ChooseUrl(update.SignatureAsset), cancellationToken);
            if (signatureText is null)
                return new SelfUpdateDownloadResult(SelfUpdateDownloadOutcome.NetworkFailed);

            var checksumBody = await _channel.GetStringAsync(_httpClient, ChooseUrl(update.ChecksumAsset), cancellationToken);
            if (checksumBody is null)
                return new SelfUpdateDownloadResult(SelfUpdateDownloadOutcome.NetworkFailed);

            var checksumSignatureText = await _channel.GetStringAsync(_httpClient, ChooseUrl(update.ChecksumSignatureAsset), cancellationToken);
            if (checksumSignatureText is null)
                return new SelfUpdateDownloadResult(SelfUpdateDownloadOutcome.NetworkFailed);

            // No digest from the checksum file is trusted before the release key has signed that file: the
            // artifact signature alone would let someone with write access to the release swap in an older
            // signed artifact under a newer tag.
            using (var checksumBytes = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(checksumBody)))
            {
                if (!ReleaseSignature.Verify(checksumBytes, checksumSignatureText, _publicKeyPem))
                {
                    _logging.EventFailed(ActivityLog.SelfUpdate, "signature check failed for the checksum file; refusing the update");
                    return new SelfUpdateDownloadResult(SelfUpdateDownloadOutcome.SignatureInvalid);
                }
            }

            var signedVersion = UpdateManifest.ReadSignedVersion(checksumBody);
            if (signedVersion is null || !UpdateManifest.IsSameVersion(signedVersion, update.Version)
                || !UpdateManifest.IsNewer(CurrentVersion, signedVersion))
            {
                _logging.EventFailed(ActivityLog.SelfUpdate, "the signed version does not match the offered one or is not newer; refusing the update");
                return new SelfUpdateDownloadResult(SelfUpdateDownloadOutcome.SignatureInvalid);
            }

            var checksums = UpdateManifest.ParseChecksums(checksumBody);
            if (!checksums.TryGetValue(update.Asset.Name, out var expectedDigest))
            {
                _logging.EventFailed(ActivityLog.SelfUpdate, $"no checksum listed for '{update.Asset.Name}'");
                return new SelfUpdateDownloadResult(SelfUpdateDownloadOutcome.VerificationFailed);
            }

            if (update.Asset.Size > MaxAssetBytes)
            {
                _logging.EventFailed(ActivityLog.SelfUpdate, "artifact exceeds the size limit");
                return new SelfUpdateDownloadResult(SelfUpdateDownloadOutcome.VerificationFailed);
            }

            Directory.CreateDirectory(stagingFolder);
            progress?.Report(new SelfUpdateProgress(SelfUpdatePhase.Downloading));
            var downloadProgress = progress is null ? null : new DownloadProgressAdapter(progress);
            if (!await _channel.DownloadAsync(
                    _httpClient, ChooseUrl(update.Asset), targetPath, MaxAssetBytes, cancellationToken, downloadProgress))
            {
                // a refused or truncated download still created the file; the finally removes it
                _logging.EventFailed(ActivityLog.SelfUpdate, $"download of '{update.Asset.Name}' failed or was refused");
                return new SelfUpdateDownloadResult(SelfUpdateDownloadOutcome.NetworkFailed);
            }

            _logging.Event(ActivityLog.SelfUpdate, ActivityLog.SelfUpdateDownloaded(update.Asset.Name, update.Asset.Size));
            progress?.Report(new SelfUpdateProgress(SelfUpdatePhase.Verifying));

            // Opened before hashing and held until the file has been started. Without a handle any
            // process running as this user can rewrite the file in %TEMP% between the hash and the
            // launch, and what runs is then not what was verified, which defeats the one control the
            // whole self-update rests on. FileShare.Read denies write and delete to everyone else
            // while still letting the loader read the image.
            _verified?.Dispose();
            _verified = new FileStream(targetPath, FileMode.Open, FileAccess.Read, FileShare.Read);

            var actualDigest = await ComputeSha256Async(_verified, cancellationToken);
            if (!CryptographicOperations.FixedTimeEquals(
                    Convert.FromHexString(actualDigest),
                    Convert.FromHexString(expectedDigest)))
            {
                _logging.EventFailed(ActivityLog.SelfUpdate, $"checksum mismatch for '{update.Asset.Name}', discarded");
                return new SelfUpdateDownloadResult(SelfUpdateDownloadOutcome.VerificationFailed);
            }

            // The checksum only proves the file matches the checksum file, and both come from the same
            // release. The signature proves the release owner's key made this exact file; it is checked
            // through the same handle, so the bytes verified are the bytes that run.
            if (!ReleaseSignature.Verify(_verified, signatureText, _publicKeyPem))
            {
                _logging.EventFailed(ActivityLog.SelfUpdate, $"signature check failed for '{update.Asset.Name}', discarded");
                return new SelfUpdateDownloadResult(SelfUpdateDownloadOutcome.SignatureInvalid);
            }

            // Second opinion from the installed antivirus, on the file the checksum just proved is the one
            // the release published (opt-in, off by default, and fail-open: no scanner never blocks an update). A
            // detection here means the published artifact itself is bad; refuse it (the finally releases the
            // handle and removes the file) so nothing unverified stays on disk.
            var scan = await new Security.MalwareScanner(_logging).ScanFileAsync(targetPath, cancellationToken);
            if (scan.IsThreat)
            {
                _logging.EventFailed(ActivityLog.SelfUpdate, $"antivirus flagged '{update.Asset.Name}' ({scan.Detail}), discarded");
                return new SelfUpdateDownloadResult(SelfUpdateDownloadOutcome.VerificationFailed);
            }

            _verifiedDigest = actualDigest;
            _verifiedVersion = update.Version;
            _logging.Event(ActivityLog.SelfUpdate, ActivityLog.SelfUpdateVerified(update.Version));
            succeeded = true;
            return new SelfUpdateDownloadResult(SelfUpdateDownloadOutcome.Downloaded, targetPath);
        }
        catch (OperationCanceledException) when (!callerToken.IsCancellationRequested)
        {
            // our own deadline, not the caller's: a download that never finishes is a network failure
            _logging.EventFailed(ActivityLog.SelfUpdate, "download timed out");
            return new SelfUpdateDownloadResult(SelfUpdateDownloadOutcome.NetworkFailed);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or FormatException)
        {
            // UnauthorizedAccessException: a locked or read-only TEMP; FormatException: a digest that is not hex.
            // Both end the attempt as a failed download, never as an applied one.
            _logging.EventFailed(ActivityLog.SelfUpdate, $"download failed: {ex.Message}");
            return new SelfUpdateDownloadResult(SelfUpdateDownloadOutcome.NetworkFailed);
        }
        finally
        {
            if (!succeeded)
            {
                ReleaseVerified();
                TryDeleteStaged(targetPath);
            }
        }
    }

    /// <summary>Hands the channel's byte counts on as download-phase readings.</summary>
    private sealed class DownloadProgressAdapter(IProgress<SelfUpdateProgress> target) : IProgress<(long Read, long? Total)>
    {
        public void Report((long Read, long? Total) value) =>
            target.Report(new SelfUpdateProgress(SelfUpdatePhase.Downloading, value.Read, value.Total));
    }

    /// <summary>Gives up a verified download that will not be started: drops the pin and removes the staged
    /// file.</summary>
    internal void DiscardVerified(string path)
    {
        if (_handedOverSetup is not null
            && string.Equals(_handedOverSetup.Name, path, StringComparison.OrdinalIgnoreCase))
        {
            _handedOverSetup.Dispose();
            _handedOverSetup = null;
        }

        ReleaseVerified();
        TryDeleteStaged(path);
    }

    /// <summary>The path of the verified artifact held for <paramref name="version"/>, or null when none is
    /// held for it (or the file is gone). A held file survives a declined elevation prompt, so a second click
    /// on the banner starts the Setup again instead of downloading it a second time.</summary>
    public string? VerifiedPathFor(string version)
    {
        if (_verified is null || _verifiedDigest is null || _verifiedVersion is null
            || !UpdateManifest.IsSameVersion(_verifiedVersion, version))
            return null;

        return File.Exists(_verified.Name) ? _verified.Name : null;
    }

    public bool HasVerified(string version) => VerifiedPathFor(version) is not null;

    /// <summary>Drops a held verified artifact that is not the one for <paramref name="version"/> (a newer
    /// release replaced it). A Setup that is already running from its file is not touched.</summary>
    public void DiscardVerifiedExcept(string version)
    {
        if (_verified is not null && _verifiedDigest is not null && !HasVerified(version))
            DiscardVerified(_verified.Name);
    }

    /// <summary>Drops a held verified artifact that was never started, at app exit. A Setup that is already
    /// running from its file is not touched.</summary>
    public void DiscardUnstartedVerified()
    {
        if (_verified is not null && _verifiedDigest is not null)
            DiscardVerified(_verified.Name);
    }

    /// <summary>Drops the handle that pins the verified artifact (see DownloadVerifiedAsync).</summary>
    private void ReleaseVerified()
    {
        _verified?.Dispose();
        _verified = null;
        _verifiedDigest = null;
        _verifiedVersion = null;
    }

    /// <summary>Win32 ERROR_CANCELLED: what a declined UAC prompt reports.</summary>
    private const int ErrorCancelled = 1223;

    /// <summary>
    /// The fixed portable artifact name build.bat produces: no version, no architecture, and no
    /// "Portable" in it. It must match dist\ exactly: if these drift apart, a portable build can
    /// never find its own update asset. No spaces either: GitHub turns a space in an uploaded file
    /// name into a dot, so the asset would no longer carry this name.
    /// </summary>
    private const string PortableAssetName = "UltimateUpdater.exe";

    // Both architectures use the same installer. An ARM64 portable copy accepts no download because
    // the only portable release file is x64 and would replace the ARM64 executable.
    internal ReleaseAsset? SelectAssetForThisMachine(ReleaseInfo release, Architecture? architecture = null)
    {
        var names = AcceptedAssetNames(_isInstalled(), release.Version, architecture ?? _architecture);
        if (names.Count == 0)
        {
            _logging.EventFailed(ActivityLog.SelfUpdate, "check: portable copy on ARM64, no matching download; use the setup");
            return null;
        }

        foreach (var name in names)
        {
            var asset = release.Assets.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.Ordinal));
            if (asset is not null)
                return asset;
        }

        return null;
    }

    /// <summary>The asset name this install kind prefers for <paramref name="version"/>.</summary>
    internal static string ExpectedAssetName(bool installed, string version) =>
        installed ? $"UltimateUpdater-Setup-{version}.exe" : PortableAssetName;

    /// <summary>
    /// Every asset name this install kind may take for <paramref name="version"/>, preferred first. The
    /// installer used to be called "Setup-UltimateUpdater-&lt;version&gt;.exe" and releases still ship a
    /// byte-identical copy under that name for the installed copies that look for it; the exact name is
    /// still required, never a pattern.
    /// </summary>
    internal static IReadOnlyList<string> AcceptedAssetNames(bool installed, string version, Architecture? architecture = null)
    {
        if (installed)
            return [ExpectedAssetName(true, version), $"Setup-UltimateUpdater-{version}.exe"];

        return (architecture ?? RuntimeInformation.ProcessArchitecture) == Architecture.Arm64
            ? []
            : [PortableAssetName];
    }

    private static string ChooseUrl(ReleaseAsset asset) =>
        string.IsNullOrEmpty(asset.DownloadUrl) ? asset.ApiUrl : asset.DownloadUrl;

    internal static bool IsAllowedUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        uri.Scheme == Uri.UriSchemeHttps &&
        AllowedHosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase);

    /// <summary>Hashes through the caller's own handle, so the bytes hashed are the bytes it holds.</summary>
    private static async Task<string> ComputeSha256Async(FileStream stream, CancellationToken cancellationToken)
    {
        stream.Position = 0;
        var hash = await SHA256.HashDataAsync(stream, cancellationToken);
        stream.Position = 0;
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static void TryDelete(string path) => FileDeletion.TryDelete(path);

    private static void TryDeleteStaged(string path) => FileDeletion.TryDeleteStaged(path, StagingFolderPrefix);
}
