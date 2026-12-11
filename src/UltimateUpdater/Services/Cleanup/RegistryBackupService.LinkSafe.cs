using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace UltimateUpdater.Services.Cleanup;

public static partial class RegistryBackupService
{
    /// <summary>
    /// True only for a genuine registry symlink. A value named <c>SymbolicLinkValue</c> of type REG_LINK is
    /// not proof by itself: the raw <c>RegSetValueExW</c> call can plant it on an ordinary key (proven in
    /// <c>RegistryBackupExportFormatTests</c>), a decoy that would make a real key silently vanish from
    /// the backup, with deletion then proceeding over data that was never saved.
    /// <see cref="HasSymbolicLinkMarker"/> is only the cheap PREFILTER (a real link always carries the
    /// marker); when the marker is present, <see cref="IsRealLink"/> decides via the key's own
    /// resolution behavior, which a same-user attacker cannot forge.
    /// </summary>
    private static bool HasSymbolicLinkMarker(SafeRegistryHandle handle) =>
        TryReadRawValueWithRetry(handle, "SymbolicLinkValue", out var regType, out _) && regType == RegLinkType;

    /// <summary>Test seam: a live registry link cannot be created from a test without NtCreateKey, so a test
    /// plants the marker value on an ordinary scratch key and decides here whether it counts as a real link.
    /// Per async flow, so a parallel test never sees another test's detector.</summary>
    internal static readonly AsyncLocal<Func<SafeRegistryHandle, string, SafeRegistryHandle, bool>?> RealLinkDetectorForTest = new();

    /// <summary>
    /// True only when <paramref name="linkHandle"/> (opened WITH <c>REG_OPTION_OPEN_LINK</c>) actually
    /// resolves to a DIFFERENT underlying key than the very same name opened WITHOUT that option: a genuine
    /// link's plain open follows it to its target elsewhere, while a decoy's plain open lands right back on
    /// itself. Each open's own NT key name (<see cref="TryGetNtKeyName"/>, via <c>NtQueryKey</c>) is what
    /// gets compared, the one thing a same-user attacker cannot forge, unlike a value's name or type.
    /// </summary>
    private static bool IsRealLink(SafeRegistryHandle parentHandle, string subKeyName, SafeRegistryHandle linkHandle)
    {
        if (RealLinkDetectorForTest.Value is { } fake)
            return fake(parentHandle, subKeyName, linkHandle);

        var linkName = TryGetNtKeyName(linkHandle);
        if (linkName is null)
            return true; // could not verify; treat it as a real link rather than risk following a decoy

        var result = RegOpenKeyExW(parentHandle, subKeyName, ulOptions: 0, KeyRead, out var plainHandle);
        using (plainHandle)
        {
            if (result != ErrorSuccess || plainHandle.IsInvalid)
                return true;

            var plainName = TryGetNtKeyName(plainHandle);
            return plainName is null || !string.Equals(linkName, plainName, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// The key's own NT path as <c>NtQueryKey(KeyNameInformation)</c> reports it, straight off the handle;
    /// two calls, the same Win32/NT idiom as <see cref="TryReadRawValueWithRetry"/>: the first just to
    /// learn the required size, the second to actually read into a buffer sized for it. Returns null on any
    /// failure, callers treat that as "could not verify" rather than crash.
    /// </summary>
    private static string? TryGetNtKeyName(SafeRegistryHandle handle)
    {
        if (handle.IsInvalid)
            return null;

        NtQueryKey(handle, KeyNameInformationClass, [], 0, out var neededBytes);
        if (neededBytes <= 4)
            return null;

        var buffer = new byte[neededBytes];
        var status = NtQueryKey(handle, KeyNameInformationClass, buffer, buffer.Length, out _);
        if (status < 0)
            return null;

        var nameLength = BitConverter.ToInt32(buffer, 0);
        if (nameLength <= 0 || nameLength > buffer.Length - 4)
            return null;

        return Encoding.Unicode.GetString(buffer, 4, nameLength);
    }

    [DllImport("ntdll.dll")]
    private static extern int NtQueryKey(
        SafeRegistryHandle keyHandle, int keyInformationClass, byte[] keyInformation, int length, out int resultLength);

    /// <summary>
    /// Opens <paramref name="subKey"/> relative to <paramref name="hKey"/> with <c>REG_OPTION_OPEN_LINK</c>
    /// (an ordinary, non-link key opened this way behaves like a normal open). Used for BOTH the backup
    /// root (<paramref name="hKey"/> a hive handle, <paramref name="subKey"/> the rest of the root's path)
    /// and every recursive child (the parent's open handle, a single path segment).
    ///
    /// Only ERROR_FILE_NOT_FOUND (the key vanished between the existence check and this open, the same
    /// harmless race as in <see cref="TryReadRawValueWithRetry"/>) means "nothing to add". Every OTHER
    /// failure, access-denied above all (a same-user HKCU key can carry a deny-read ACE that blocks even
    /// this elevated process), throws, and the callers fail the WHOLE backup closed: otherwise a root key
    /// with real, un-backed-up data would pass as a header-only "success" that deletion proceeds over.
    ///
    /// A key carrying the <c>SymbolicLinkValue</c> marker (<see cref="HasSymbolicLinkMarker"/>) is
    /// verified through <see cref="IsRealLink"/> before being trusted as a link; at the backup ROOT
    /// (<paramref name="depth"/> 0) even an unverified marker fails the whole backup closed, since a
    /// silent skip there is the "success but empty" shape this guards against.
    /// </summary>
    internal static RegistryKey? OpenKeyForExport(
        SafeRegistryHandle hKey, string subKey, string fullPathForLog, int depth, LoggingService? logging,
        bool followRootLink = false)
    {
        var result = RegOpenKeyExW(hKey, subKey, RegOptionOpenLink, KeyRead, out var linkHandle);
        if (result == ErrorFileNotFound)
        {
            linkHandle.Dispose();
            return null;
        }

        if (result != ErrorSuccess || linkHandle.IsInvalid)
        {
            linkHandle.Dispose();
            throw new IOException($"could not open registry key '{fullPathForLog}' (Win32 error {result}).");
        }

        if (HasSymbolicLinkMarker(linkHandle))
        {
            if (IsRealLink(hKey, subKey, linkHandle))
            {
                if (depth == 0 && !followRootLink)
                {
                    // Throwing (not returning null) is what fails the whole backup closed: a null here would
                    // come back as a header-only section that still counts as a successful backup.
                    linkHandle.Dispose();
                    throw new IOException($"registry key '{fullPathForLog}' is a link; refusing to back up or clean what it points at.");
                }

                if (depth == 0)
                {
                    // A caller-NAMED backup root (unlike a link found while recursing) is not attacker-controlled
                    // content: it is the fixed set of roots RegistryCleanupScanner already scans and deletes
                    // through, and that path opens keys the ORDINARY way, transparently following exactly this
                    // kind of real link (WOW6432Node\...\App Paths is one on 64-bit Windows, proven by
                    // RegistryBackupExportFormatTests). Refusing to look past a verified real link at the root
                    // would make every entry under it un-backup-able and therefore un-deletable. So it is
                    // followed (opened WITHOUT REG_OPTION_OPEN_LINK) and the backup covers the SAME data the
                    // scan and delete operate on. Below the root a verified real link is skipped, never
                    // followed: the caller never asked for that path, only for what recursion found beneath
                    // something it trusts.
                    linkHandle.Dispose();
                    var plainResult = RegOpenKeyExW(hKey, subKey, ulOptions: 0, KeyRead, out var plainHandle);
                    if (plainResult != ErrorSuccess || plainHandle.IsInvalid)
                    {
                        plainHandle.Dispose();
                        throw new IOException($"could not open registry key '{fullPathForLog}' (Win32 error {plainResult}).");
                    }

                    logging?.Warn($"Registry cleanup: '{fullPathForLog}' is a registry link at the backup root; following it to its target rather than refusing the whole backup.");
                    return RegistryKey.FromHandle(plainHandle);
                }

                logging?.Warn($"Registry cleanup: '{fullPathForLog}' is a registry link; skipping it rather than following it.");
                linkHandle.Dispose();
                return null;
            }

            // A decoy: the marker value is present but the key does not actually resolve anywhere else.
            // Falls through and is backed up as the ordinary key it actually is, root or not.
        }

        return RegistryKey.FromHandle(linkHandle);
    }

    /// <summary>
    /// Opens an HKCU path one segment at a time, each with its own REG_OPTION_OPEN_LINK open and link
    /// check, and returns null when any segment (the last included) is a real link, does not exist or
    /// cannot be opened. Plain <c>OpenSubKey</c> follows a link at every component, and a user-writable HKCU
    /// key can be turned into a link to HKLM by an unprivileged process, which the elevated cleanup would
    /// then read and delete through.
    /// </summary>
    internal static RegistryKey? OpenHkcuLinkSafe(
        string subPath, bool writable, LoggingService? logging = null, bool throwOnOtherFailure = false)
    {
        // Only the per-user hive mounts its classes through a link that is followed (see
        // IsClassesMountPosition), so the exception is enabled here and nowhere else.
        return OpenBelowLinkSafe(
            Registry.CurrentUser.Handle, subPath, writable, logging, "HKCU", allowClassesMount: true, throwOnOtherFailure: throwOnOtherFailure);
    }

    /// <summary>
    /// The per-segment walk behind <see cref="OpenHkcuLinkSafe"/>, from any already open key: each segment is
    /// opened with REG_OPTION_OPEN_LINK and a real link anywhere (the last segment included) ends the walk
    /// with null. <paramref name="start"/> itself is not examined; the caller chose it. Write rights go only
    /// to the last segment.
    /// </summary>
    internal static RegistryKey? OpenBelowLinkSafe(
        SafeRegistryHandle start, string relativePath, bool writable, LoggingService? logging,
        string displayRoot = "HKCU", bool allowClassesMount = false, bool throwOnOtherFailure = false)
    {
        var segments = relativePath.Split('\\');
        if (segments.Any(string.IsNullOrEmpty))
            return null;

        var parent = start;
        SafeRegistryHandle? ownedParent = null;

        for (var i = 0; i < segments.Length; i++)
        {
            var rights = i == segments.Length - 1 && writable ? KeyReadWrite : KeyRead;
            var result = RegOpenKeyExW(parent, segments[i], RegOptionOpenLink, rights, out var handle);
            if (result != ErrorSuccess || handle.IsInvalid)
            {
                handle.Dispose();
                ownedParent?.Dispose();

                // A backup must fail closed on a key it cannot read (a deny ACE on a root with real
                // data), only a key that is simply not there may pass as "nothing to back up".
                if (throwOnOtherFailure && result != ErrorFileNotFound)
                    throw new IOException($"could not open registry key '{displayRoot}\\{string.Join('\\', segments[..(i + 1)])}' (Win32 error {result}).");

                return null;
            }

            if (HasSymbolicLinkMarker(handle) && IsRealLink(parent, segments[i], handle))
            {
                var mounted = allowClassesMount && IsClassesMountPosition(segments, i)
                    ? OpenOwnClassesMount(parent, segments[i], rights)
                    : null;
                if (mounted is null)
                {
                    logging?.Warn($"Registry cleanup: '{displayRoot}\\{string.Join('\\', segments[..(i + 1)])}' is a registry link; not following it.");
                    handle.Dispose();
                    ownedParent?.Dispose();
                    return null;
                }

                handle.Dispose();
                handle = mounted;
            }

            ownedParent?.Dispose();
            ownedParent = handle;
            parent = handle;
        }

        return RegistryKey.FromHandle(ownedParent!);
    }

    /// <summary>True only for the second segment of <c>Software\Classes</c>: the one place Windows mounts
    /// the per-user classes hive. A link named "Classes" anywhere else is an ordinary link.</summary>
    internal static bool IsClassesMountPosition(string[] segments, int index) =>
        index == 1 && segments[0].Equals("Software", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Windows itself mounts the per-user classes hive at<c>HKCU\Software\Classes</c> through a real
    /// registry link (to <c>\Registry\User\&lt;own SID&gt;_Classes</c>), so refusing every link would make
    /// every cleanup root under it unreachable. That one link, recognised by the target it resolves to
    /// (the user's own classes hive, which the same user owns anyway), is followed; any other link is not.
    /// Returns the opened target, or null when <paramref name="name"/> is not that mount.
    /// </summary>
    private static SafeRegistryHandle? OpenOwnClassesMount(SafeRegistryHandle parent, string name, int rights)
    {
        if (!name.Equals("Classes", StringComparison.OrdinalIgnoreCase))
            return null;

        var sid = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value;
        if (sid is null)
            return null;

        var result = RegOpenKeyExW(parent, name, ulOptions: 0, rights, out var plain);
        if (result == ErrorSuccess && !plain.IsInvalid
            && string.Equals(TryGetNtKeyName(plain), $@"\REGISTRY\USER\{sid}_Classes", StringComparison.OrdinalIgnoreCase))
        {
            return plain;
        }

        plain.Dispose();
        return null;
    }

    /// <summary>How <see cref="DeleteKeyTreeLinkSafe"/> ended; anything but Deleted means the finding does
    /// not count.</summary>
    internal enum KeyTreeDeleteStatus
    {
        Deleted,

        /// <summary>The top key is not there (any more).</summary>
        NotFound,

        /// <summary>A real link inside the tree, or the tree is deeper than the cap: nothing was deleted.</summary>
        RefusedLink,

        /// <summary>A key of the tree could not be opened for delete: nothing was deleted.</summary>
        OpenFailed,

        /// <summary>A key refused the delete (swapped, or gained a child since it was opened); the
        /// NTSTATUS says which. Keys below it may already be gone.</summary>
        DeleteFailed,
    }

    private const int KeyEnumerateSubKeys = 0x0008;
    private const int KeyQueryValue = 0x0001;
    private const int DeleteRight = 0x00010000;
    private const int StatusKeyDeleted = unchecked((int)0xC000017C);

    /// <summary>
    /// Deletes <paramref name="name"/> below <paramref name="parent"/> and everything under it without ever
    /// resolving a name twice. Phase 1 opens the whole subtree key by key, each relative to its parent's
    /// handle with REG_OPTION_OPEN_LINK, and keeps every handle; a real link, a failed open or a tree
    /// deeper than the cap refuses the WHOLE finding with nothing deleted (a bottom-up delete would
    /// otherwise remove siblings before a link further along is met). Phase 2 deletes bottom-up through those
    /// same handles with NtDeleteKey: a key swapped since phase 1 reports STATUS_KEY_DELETED and a key that
    /// gained a child since reports STATUS_CANNOT_DELETE, so neither takes anything it was not shown.
    /// <paramref name="betweenPhases"/> is the test seam that runs after the handles are held.
    /// </summary>
    internal static KeyTreeDeleteStatus DeleteKeyTreeLinkSafe(
        SafeRegistryHandle parent, string name, out int ntStatus, Action? betweenPhases = null)
    {
        ntStatus = 0;
        var held = new List<RegistryKey>();
        var postOrder = new List<RegistryKey>();
        try
        {
            var opened = OpenTreeForDelete(parent, name, 0, held, postOrder);
            if (opened != KeyTreeDeleteStatus.Deleted)
                return opened;

            betweenPhases?.Invoke();

            foreach (var key in postOrder)
            {
                // NtDeleteKey on a key somebody else already deleted can still report success, which would
                // count a delete this run did not make; a query on the dead handle fails with KEY_DELETED.
                try
                {
                    _ = key.SubKeyCount;
                }
                catch (IOException)
                {
                    ntStatus = StatusKeyDeleted;
                    return KeyTreeDeleteStatus.DeleteFailed;
                }

                ntStatus = NtDeleteKey(key.Handle);
                if (ntStatus != 0)
                    return KeyTreeDeleteStatus.DeleteFailed;
            }

            return KeyTreeDeleteStatus.Deleted;
        }
        finally
        {
            foreach (var key in held)
                key.Dispose();
        }
    }

    /// <summary>Phase 1. Returns Deleted to mean "opened without a problem".</summary>
    private static KeyTreeDeleteStatus OpenTreeForDelete(
        SafeRegistryHandle parent, string name, int depth, List<RegistryKey> held, List<RegistryKey> postOrder)
    {
        if (depth > MaxKeyDepth)
            return KeyTreeDeleteStatus.RefusedLink;

        var result = RegOpenKeyExW(
            parent, name, RegOptionOpenLink, DeleteRight | KeyEnumerateSubKeys | KeyQueryValue, out var handle);
        if (result == ErrorFileNotFound)
        {
            handle.Dispose();
            // A child that went away since its parent was listed is simply not there to delete.
            return depth == 0 ? KeyTreeDeleteStatus.NotFound : KeyTreeDeleteStatus.Deleted;
        }

        if (result != ErrorSuccess || handle.IsInvalid)
        {
            handle.Dispose();
            return KeyTreeDeleteStatus.OpenFailed;
        }

        var key = RegistryKey.FromHandle(handle);
        held.Add(key);
        if (HasSymbolicLinkMarker(handle) && IsRealLink(parent, name, handle))
            return KeyTreeDeleteStatus.RefusedLink;

        string[] children;
        try
        {
            children = key.GetSubKeyNames();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return KeyTreeDeleteStatus.OpenFailed;
        }

        foreach (var child in children)
        {
            var childStatus = OpenTreeForDelete(handle, child, depth + 1, held, postOrder);
            if (childStatus != KeyTreeDeleteStatus.Deleted)
                return childStatus;
        }

        postOrder.Add(key);
        return KeyTreeDeleteStatus.Deleted;
    }

    [DllImport("ntdll.dll")]
    private static extern int NtDeleteKey(SafeRegistryHandle keyHandle);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int RegOpenKeyExW(
        SafeRegistryHandle hKey, string lpSubKey, uint ulOptions, int samDesired, out SafeRegistryHandle phkResult);
}
