using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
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
/// feed), never to be shown as "up to date".</summary>
public enum SelfUpdateCheckOutcome { None, Found, Failed }

public sealed record SelfUpdateCheckResult(SelfUpdateCheckOutcome Outcome, AvailableUpdate? Update = null);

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

    public SelfUpdateService(
        HttpClient httpClient, LoggingService logging, IUpdateChannel channel, Func<string?>? currentImagePath = null,
        string? publicKeyPem = null, Func<bool>? isInstalled = null, Func<ProcessStartInfo, Process?>? startSetup = null,
        string? setupLogsDirectory = null)
    {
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

    /// <summary>True when the running copy sits in a Program Files folder, i.e. it was installed for all
    /// users (the per-user and portable folders are user-writable and live elsewhere).</summary>
    internal static bool IsMachineScopeInstall(string? baseDirectory, IReadOnlyList<string> programFilesRoots)
    {
        if (string.IsNullOrWhiteSpace(baseDirectory))
            return false;

        string dir;
        try
        {
            dir = Path.GetFullPath(baseDirectory);
        }
        catch (Exception)
        {
            return false;
        }

        foreach (var root in programFilesRoots)
        {
            if (string.IsNullOrWhiteSpace(root))
                continue;

            var prefix = Path.GetFullPath(root).TrimEnd('\\', '/') + "\\";
            if (dir.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    /// <summary>
    /// How the verified setup is started. For an all-users install it is started elevated right here, while
    /// the verified file is still pinned, so Setup never has to start its own file again by path to get
    /// elevation. A per-user install needs no elevation.
    /// </summary>
    internal static ProcessStartInfo BuildSetupStartInfo(string verifiedPath, bool machineScope, string? setupLogPath = null)
    {
        var info = new ProcessStartInfo { UseShellExecute = true };
        ConfigureSetupStartInfo(info, verifiedPath, machineScope, setupLogPath);
        return info;
    }

    private static void ConfigureSetupStartInfo(
        ProcessStartInfo info, string verifiedPath, bool machineScope, string? setupLogPath)
    {
        info.FileName = verifiedPath;
        // SILENT, not VERYSILENT: Setup shows its own progress window, so the seconds after this app has
        // gone are not a blank screen. FORCECLOSEAPPLICATIONS: without it Setup refuses to replace a
        // running copy and exits with code 5, having done nothing. RELAUNCH=1 starts this app again once
        // Setup is finished: the Restart Manager offers to do that and does not do it
        // reliably, so it is asked for explicitly. FROMAPP tells Setup the app itself started it, which is the
        // only run that may close a busy app without asking.
        info.Arguments = "/SILENT /SUPPRESSMSGBOXES /NORESTART /FORCECLOSEAPPLICATIONS /RELAUNCH=1 /FROMAPP";
        // /LOG: a silent update that fails would otherwise leave no trace at all. The path is built here, never
        // taken from outside, and a path that cannot be quoted safely just means no log. Not for the elevated
        // Setup: it would create and overwrite that file as administrator inside a folder this user owns, where
        // a junction put in its place could redirect the write. It logs to its own default (SetupLogging=yes)
        // in the temp folder of the elevated context.
        if (!machineScope && SetupLog.Argument(setupLogPath) is { } logArgument)
            info.Arguments += " " + logArgument;
        // The elevated Setup runs from a staging folder under %TEMP%, which any process of this user can write
        // to. That is acceptable because the folder is fresh, randomly named and holds only the pinned,
        // signature-verified file, and because Inno Setup 6 protects its Setup against DLL preloading (6.3
        // added further measures on top of the earlier ones), so a file planted next to it is not loaded.
        // Nothing else is trusted to be in that folder.
        if (machineScope)
            info.Verb = "runas";
    }

    /// <summary>Makes room for this Setup's install log and returns its path; null when logging is off, the
    /// Setup runs elevated (<paramref name="machineScope"/>: it logs to its own default) or the folder cannot be
    /// made, which never stops the update. The folder must exist before Setup starts: Setup exits with an error
    /// and no log when the folder of <c>/LOG</c> is missing.</summary>
    internal string? PrepareSetupLog(bool machineScope)
    {
        if (machineScope)
            return null;

        try
        {
            var logs = _setupLogsDirectory();
            if (logs is null)
                return null;

            Directory.CreateDirectory(SetupLog.FolderFor(logs));
            SetupLog.Prune(logs, SetupLog.KeepCount - 1);
            return SetupLog.PathFor(logs, DateTime.Now);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _logging.Warn($"Self-update: the install log folder is not available: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Applies a verified artifact. Portable: swap the running exe aside and restart. Installed:
    /// run the verified installer silently, which updates in place and keeps settings.
    /// </summary>
    public SelfUpdateApplyResult Apply(string verifiedPath)
    {
        // Only the artifact THIS service verified and still holds open may be applied. Without these two
        // the method is a "run any file you name" entry point, and the portable digest comparison further
        // down silently passes when there is no digest to compare against.
        if (_verified is null || _verifiedDigest is null)
        {
            _logging.Error("Self-update: refusing to apply an artifact that was not verified in this session.");
            return SelfUpdateApplyResult.Failed;
        }

        if (!string.Equals(
                Path.GetFullPath(verifiedPath), Path.GetFullPath(_verified.Name), StringComparison.OrdinalIgnoreCase))
        {
            _logging.Error("Self-update: refusing to apply a file other than the verified one.");
            return SelfUpdateApplyResult.Failed;
        }

        // The installer keeps running from this file after we return, so only the portable path and
        // every failure path may delete it. What an installed update leaves behind is cleared by
        // SweepStaleDownloads on a later start, once it is old enough that no setup can still use it.
        var artifactStillInUse = false;
        var declined = false;
        var version = _verifiedVersion ?? "?";
        var installed = verifiedPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && _isInstalled();

        try
        {
            if (installed)
            {
                var machineScope = IsMachineScopeInstall(AppContext.BaseDirectory, ProgramFilesPaths.Roots());
                try
                {
                    var setupInfo = new ProcessStartInfo { UseShellExecute = true };
                    ConfigureSetupStartInfo(setupInfo, verifiedPath, machineScope, PrepareSetupLog(machineScope));
                    _startSetup(setupInfo)?.Dispose();
                }
                catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
                {
                    // The user declined the elevation prompt: nothing was started, nothing changes. The
                    // verified file stays pinned so a second click does not download it again.
                    _logging.EventFailed(ActivityLog.SelfUpdate, "apply cancelled: the elevation prompt was declined");
                    declined = true;
                    return SelfUpdateApplyResult.Declined;
                }

                artifactStillInUse = true;
                _logging.Event(ActivityLog.SelfUpdate, ActivityLog.SelfUpdateApplied(version, portable: false));
                return SelfUpdateApplyResult.Started;
            }

            if (ApplyPortable(verifiedPath))
            {
                _logging.Event(ActivityLog.SelfUpdate, ActivityLog.SelfUpdateApplied(version, portable: true));
                return SelfUpdateApplyResult.Started;
            }

            return SelfUpdateApplyResult.Failed;
        }
        catch (Exception ex)
        {
            // Everything, not a list: File.Move and File.Copy also raise NotSupportedException and
            // ArgumentException, and an update that cannot be applied must report a failure, never
            // take the app down.
            _logging.EventFailed(ActivityLog.SelfUpdate, $"apply failed: {ex.Message}");
            return SelfUpdateApplyResult.Failed;
        }
        finally
        {
            if (declined)
            {
                // Nothing started: the pinned, verified file waits for the next click.
            }
            else if (artifactStillInUse)
            {
                // Setup is already running (elevated for an all-users install, so it never starts its own
                // file again by path) and keeps running from this file after we return, so the pin is kept
                // until this process exits and the file is neither released nor deleted here.
                _handedOverSetup?.Dispose();
                _handedOverSetup = _verified;
                _verified = null;
                _verifiedDigest = null;
                _verifiedVersion = null;
            }
            else
            {
                ReleaseVerified();
                TryDeleteStaged(verifiedPath);
            }
        }
    }

    /// <summary>
    /// A running exe cannot be overwritten, but it CAN be renamed, so move it aside, put the new
    /// one in its place, and restart. If the swap fails halfway the old exe is moved back.
    /// </summary>
    private bool ApplyPortable(string verifiedPath) =>
        ApplyPortable(
            verifiedPath, _currentImagePath is null ? Environment.ProcessPath : _currentImagePath(), _verifiedDigest);

    /// <summary>The swap itself, with the image path and the verified digest passed in so a test can run it
    /// against a temp folder.</summary>
    internal bool ApplyPortable(string verifiedPath, string? currentPath, string? verifiedDigest)
    {
        if (currentPath is null)
            return false;

        var backupPath = currentPath + ".old";
        TryDelete(backupPath);

        // ElevationService holds this same file open (FileShare.Read, no delete) for the app's whole
        // lifetime so nobody else can rename it out from under a future elevated job, but that means we
        // cannot rename it either until we let go on purpose.
        var lockedImage = ElevationService.ReleaseSelfImageLock();

        try
        {
            File.Move(currentPath, backupPath);
        }
        catch (Exception ex)
        {
            // Nothing was moved, so the running image is still the original: take the lock back, or the
            // rest of the session runs with nothing stopping a swap before the next elevated launch.
            _logging.EventFailed(ActivityLog.SelfUpdate, $"apply: could not move the running image aside: {ex.Message}");
            ElevationService.RelockSelfImage(_logging, currentPath, lockedImage);
            return false;
        }

        try
        {
            return SwapIn(verifiedPath, currentPath, backupPath, verifiedDigest, lockedImage);
        }
        catch (Exception ex)
        {
            // Whatever failed after the original was moved aside, the original goes back and the lock with it.
            _logging.EventFailed(ActivityLog.SelfUpdate, $"apply: swap failed unexpectedly, rolling back: {ex.Message}");
            try
            {
                RollBack(backupPath, currentPath, _logging, lockedImage);
            }
            catch (Exception rollbackFailure)
            {
                _logging.EventFailed(ActivityLog.SelfUpdate, $"apply: rollback failed: {rollbackFailure.Message}");
            }

            return false;
        }
    }

    private bool SwapIn(string verifiedPath, string currentPath, string backupPath, string? verifiedDigest, (uint VolumeSerial, ulong FileIndex)? lockedImage)
    {
        // The pin on the DOWNLOAD proves the downloaded bytes are the verified ones, but what gets
        // started is the COPY, and between File.Copy and Process.Start any process running as this user
        // could rewrite it, so the app would launch something no checksum ever covered. The copy
        // is therefore pinned the same way (FileShare.Read: no write, no delete, the loader may still read
        // it) and re-hashed through that very handle before it is started. A mismatch rolls back.
        FileStream? copyPin = null;
        try
        {
            File.Copy(verifiedPath, currentPath, overwrite: true);
            copyPin = new FileStream(currentPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logging.EventFailed(ActivityLog.SelfUpdate, $"apply: swap failed, rolled back: {ex.Message}");
            copyPin?.Dispose();
            RollBack(backupPath, currentPath, _logging, lockedImage);
            return false;
        }

        // The handle stays open THROUGH the launch; dropping it before Process.Start would reopen the
        // very window this closes.
        using (copyPin)
        {
            // Blocking is safe here: the only caller, Apply(), always runs inside
            // Task.Run(() => _selfUpdate.Apply(...)) (MainViewModel.SelfUpdate.cs), never on the dispatcher.
            var copyDigest = ComputeSha256Async(copyPin, CancellationToken.None).GetAwaiter().GetResult();
            if (verifiedDigest is not { } expected || !CryptographicOperations.FixedTimeEquals(
                    Convert.FromHexString(copyDigest), Convert.FromHexString(expected)))
            {
                _logging.EventFailed(ActivityLog.SelfUpdate, "apply: installed copy does not match verified artifact, rolled back");
                copyPin.Dispose();
                RollBack(backupPath, currentPath, _logging, lockedImage);
                return false;
            }

            // Starting the new copy belongs INSIDE the transaction: a new exe that is in place but cannot
            // start must be rolled back, not left with the working old one sitting beside it as a .old
            // file nobody looks at.
            try
            {
                _startSetup(new ProcessStartInfo
                {
                    FileName = currentPath,
                    // The new copy waits for this process before it takes the single-instance lock.
                    Arguments = $"{AfterUpdateHandoff.Argument} {Environment.ProcessId}",
                    UseShellExecute = true,
                })?.Dispose();
            }
            catch (Exception ex)
            {
                // Everything, not a list, same reasoning as the catch in Apply above: Process.Start's
                // failure surface here is unbounded (Win32Exception, missing shell association, and more),
                // and whatever it is, the swap must roll back rather than leave the new exe stuck in place
                // unable to start.
                _logging.EventFailed(ActivityLog.SelfUpdate, $"apply: new copy would not start, rolled back: {ex.Message}");
                copyPin.Dispose();
                RollBack(backupPath, currentPath, _logging, lockedImage);
                return false;
            }
        }

        // The image at this path is now the new copy, which no lock vouches for: until this process exits,
        // an elevated start would launch it by path.
        ElevationService.RefuseElevation(_logging, "a self-update is handing over to the new copy");
        return true;
    }

    /// <summary>
    /// Puts the old image back and re-takes the anti-swap lock that had to be given up for the rename.
    /// Without the second half, a failed update left the app running for the rest of the session with
    /// nothing holding its own exe open, and the elevated worker is started BY PATH, which is exactly what
    /// that lock exists to protect. <see cref="ElevationService.RelockSelfImage"/> fails closed on its own
    /// (elevation is refused for the session if it cannot retake the handle, or the file put back is not
    /// the one <paramref name="lockedImage"/> names), so this needs no second answer for that case.
    /// </summary>
    internal static void RollBack(string backupPath, string currentPath, LoggingService logging, (uint VolumeSerial, ulong FileIndex)? lockedImage)
    {
        try
        {
            TryDelete(currentPath);
            File.Move(backupPath, currentPath);
        }
        catch
        {
            // The old image did not come back, so what sits at the path may be the unverified copy: do not
            // lock it as if it were trusted, refuse elevation for the session instead.
            ElevationService.RefuseElevation(logging, "the previous image could not be restored after a failed update");
            throw;
        }

        ElevationService.RelockSelfImage(logging, currentPath, lockedImage);
    }

    /// <summary>
    /// Removes downloaded setups an earlier update left behind. Only names this class itself produces
    /// qualify (<c>UltimateUpdater-</c>, 32 hex digits, <c>.exe</c>) and only once they are old enough that
    /// no setup can still be running from them. Reparse points are skipped, never followed, and a file
    /// that cannot be removed is logged and left, never thrown.
    /// </summary>
    internal static void SweepStaleDownloads(string tempDirectory, TimeSpan minimumAge, LoggingService logging)
    {
        try
        {
            var cutoff = DateTime.UtcNow - minimumAge;
            foreach (var path in Directory.EnumerateFiles(tempDirectory, "UltimateUpdater-*.exe"))
            {
                if (!DownloadNamePattern().IsMatch(Path.GetFileName(path)))
                    continue;

                try
                {
                    var info = new FileInfo(path);
                    if (info.Attributes.HasFlag(FileAttributes.ReparsePoint) || info.LastWriteTimeUtc > cutoff)
                        continue;

                    info.Delete();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    logging.Warn($"Could not remove an old update download: {ex.Message}");
                }
            }

            // The current layout: one fresh staging folder per download, holding the setup. The setup file
            // goes by the same name and age rules; the folder only when it is then empty (non-recursive).
            foreach (var folder in Directory.EnumerateDirectories(tempDirectory, StagingFolderPrefix + "*"))
            {
                if (!StagingFolderPattern().IsMatch(Path.GetFileName(folder)))
                    continue;

                try
                {
                    var folderInfo = new DirectoryInfo(folder);
                    if (folderInfo.Attributes.HasFlag(FileAttributes.ReparsePoint))
                        continue;

                    foreach (var file in folderInfo.EnumerateFiles("UltimateUpdater-*.exe"))
                    {
                        if (DownloadNamePattern().IsMatch(file.Name)
                            && !file.Attributes.HasFlag(FileAttributes.ReparsePoint)
                            && file.LastWriteTimeUtc <= cutoff)
                            file.Delete();
                    }

                    if (folderInfo.LastWriteTimeUtc <= cutoff && !folderInfo.EnumerateFileSystemInfos().Any())
                        folderInfo.Delete(recursive: false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    logging.Warn($"Could not remove an old update download folder: {ex.Message}");
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logging.Warn($"Could not look for old update downloads: {ex.Message}");
        }
    }

    [GeneratedRegex(@"^UltimateUpdater-[0-9a-fA-F]{32}\.exe$", RegexOptions.CultureInvariant)]
    private static partial Regex DownloadNamePattern();

    [GeneratedRegex(@"^UltimateUpdater-update-[0-9a-fA-F]{32}$", RegexOptions.CultureInvariant)]
    private static partial Regex StagingFolderPattern();

    /// <summary>Deletes the leftover from a previous portable update; safe to call on every start.</summary>
    public static void CleanupPreviousUpdate()
    {
        var currentPath = Environment.ProcessPath;
        if (currentPath is not null)
            TryDelete(currentPath + ".old");
    }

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
        var names = AcceptedAssetNames(_isInstalled(), release.Version, architecture);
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
