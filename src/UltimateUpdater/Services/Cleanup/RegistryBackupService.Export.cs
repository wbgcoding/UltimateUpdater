using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace UltimateUpdater.Services.Cleanup;

public static partial class RegistryBackupService
{
    /// <summary>
    /// Builds the same text a `reg export &lt;rootKey&gt;` would have written, straight from the live
    /// registry, depth first: the root key's header and values, then each subkey's section the same way,
    /// so a category's whole subtree ends up in one section. Read-only, no process, no file.
    /// <paramref name="logging"/> is optional so tests can call this without a real
    /// <see cref="LoggingService"/>; a skipped registry link is then simply not reported.
    /// </summary>
    internal static string ExportKeyTreeText(
        string rootKey, LoggingService? logging = null, CancellationToken cancellationToken = default) =>
        ExportKeyTreeTextOrNull(rootKey, logging, cancellationToken)
        ?? new StringBuilder(RegHeader).Append("\r\n").Append("\r\n").ToString();

    /// <summary>The export text, or null when the root could not be opened: it is gone, or a link on the
    /// way (an HKCU root is walked segment by segment, so a link in the MIDDLE of the path counts, not only
    /// one on the last segment).</summary>
    internal static string? ExportKeyTreeTextOrNull(
        string rootKey, LoggingService? logging = null, CancellationToken cancellationToken = default,
        long maxExportBytes = MaxExportBytes, int maxValueBytes = MaxValueBytes, bool valuesOnly = false)
    {
        var sb = new StringBuilder(RegHeader).Append("\r\n").Append("\r\n");

        var separator = rootKey.IndexOf('\\');
        if (separator <= 0)
            return null;

        var hive = rootKey[..separator];
        var subPath = rootKey[(separator + 1)..];

        RegistryKey? key;
        if (hive == "HKCU")
        {
            key = OpenHkcuLinkSafe(subPath, writable: false, logging, throwOnOtherFailure: true);
        }
        else if (hive == "HKLM")
        {
            key = OpenKeyForExport(
                Registry.LocalMachine.Handle, subPath, rootKey, depth: 0, logging,
                followRootLink: FollowsRootLink(rootKey));
        }
        else
        {
            return null;
        }

        if (key is null)
            return null;

        using (key)
            ExportKeyRecursive(key, rootKey, sb, depth: 0, logging, cancellationToken, maxExportBytes, maxValueBytes, valuesOnly);

        return sb.ToString();
    }

    /// <summary>
    /// Whether a real registry link at the very root of a backup is followed to its target. Only HKLM roots
    /// are: a 64-bit Windows install redirects some of them (WOW6432Node) through such a link. An HKCU
    /// root sits in a hive the unprivileged user fully owns, so a link there is a planted redirect and the
    /// elevated run must not read, or later delete, what it points at.
    /// </summary>
    internal static bool FollowsRootLink(string rootKey) =>
        rootKey.StartsWith(@"HKLM\", StringComparison.Ordinal);

    /// <summary>The largest single registry value the backup reads. The key tree sits in a hive the
    /// unprivileged user writes, and the elevated worker allocates whatever size a value reports, so an
    /// unbounded read lets that user exhaust the worker's memory.</summary>
    internal const int MaxValueBytes = 16 * 1024 * 1024;

    /// <summary>The largest export, counted in bytes of the file written (UTF-16, so two per character). Past
    /// it the backup fails and, because the caller deletes only after a backup exists, nothing under the root
    /// is touched.</summary>
    internal const long MaxExportBytes = 256L * 1024 * 1024;

    /// <summary>The size on disk of <paramref name="chars"/> characters: the backup is written as UTF-16.</summary>
    private static long BytesOnDisk(long chars) => 2L * chars;

    internal static void EnsureValueFits(long size, string valueName, string? keyPath, int maxValueBytes = MaxValueBytes)
    {
        if (size > maxValueBytes)
            throw new IOException($"registry value '{valueName}' under '{keyPath}' is {size} bytes, over the {maxValueBytes} byte backup limit; refusing to back it up.");
    }

    internal static void EnsureExportFits(long total, string keyPath, long maxExportBytes)
    {
        if (total > maxExportBytes)
            throw new IOException($"the registry export under '{keyPath}' grew past the {maxExportBytes} byte backup limit; refusing to back it up.");
    }

    private static void EnsureNameIsWritable(string name, string kind, string keyPath)
    {
        foreach (var c in name)
        {
            if (c < ' ')
                throw new IOException($"a registry {kind} name under '{keyPath}' contained the control character U+{(int)c:X4}; refusing to back it up.");
        }
    }

    private static void ExportKeyRecursive(
        RegistryKey key, string keyPath, StringBuilder sb, int depth, LoggingService? logging, CancellationToken cancellationToken,
        long maxExportBytes, int maxValueBytes, bool valuesOnly = false)
    {
        // Per key, not per root: one root can hold a very large tree, and Stop must not wait for all of it.
        // Cancelling abandons the export, so the caller deletes nothing.
        cancellationToken.ThrowIfCancellationRequested();

        sb.Append('[').Append(ToFullHiveName(keyPath)).Append(']').Append("\r\n");

        foreach (var valueName in key.GetValueNames())
        {
            AppendValueLine(sb, key, valueName, keyPath, maxValueBytes);
            EnsureExportFits(BytesOnDisk(sb.Length), keyPath, maxExportBytes);
        }

        sb.Append("\r\n");

        // Only the key's own values (a service key whose subkeys the user cannot read): nothing below it is walked.
        if (valuesOnly)
            return;

        foreach (var subKeyName in key.GetSubKeyNames())
        {
            // The depth cap, unchanged in spirit: a same-user link cycle must never recurse without
            // end (an uncatchable StackOverflow would kill the elevated worker outright). Checked before
            // the child is even opened.
            if (depth + 1 > MaxKeyDepth)
                throw new IOException($"registry key nesting under '{keyPath}' exceeded the depth cap of {MaxKeyDepth}.");

            EnsureNameIsWritable(subKeyName, "key", keyPath);

            var childPath = $@"{keyPath}\{subKeyName}";

            // Opened relative to THIS key's own already-open handle, one path segment at a time.
            // REG_OPTION_OPEN_LINK only protects the FINAL component of the path it is given, so
            // re-resolving the full path from the root would follow any INTERMEDIATE ancestor that is a
            // link. One segment at a time gives every level its own OPEN_LINK-protected open and link check.
            using var child = OpenKeyForExport(key.Handle, subKeyName, childPath, depth + 1, logging);
            if (child is null)
                continue; // vanished, or a confirmed real link (already logged by OpenKeyForExport)

            ExportKeyRecursive(child, childPath, sb, depth + 1, logging, cancellationToken, maxExportBytes, maxValueBytes, valuesOnly);
        }
    }

    /// <summary>
    /// Reads each value by its RAW Win32 type and bytes (<see cref="TryReadRawValueWithRetry"/>), never
    /// through <see cref="RegistryKey.GetValueKind"/>/<see cref="RegistryKey.GetValue(string)"/>: .NET's
    /// wrapper WIDENS an oversized REG_DWORD (a same-user value of 5-8 bytes comes back as a QWORD, longer
    /// as a raw <c>byte[]</c> that <c>Convert.ToInt64</c> cannot cast, which would abort every registry
    /// cleanup on such a value). Reading raw type and bytes keeps the emitted tag matching the value's
    /// ACTUAL byte length.
    /// </summary>
    private static void AppendValueLine(StringBuilder sb, RegistryKey key, string valueName, string keyPath, int maxValueBytes)
    {
        // RegQueryValueExW's lpValueName is marshaled as a null-terminated string; a
        // name with an EMBEDDED NUL would silently query a DIFFERENT, shorter value than the one just
        // enumerated (whatever text precedes the first NUL). There is no way to marshal around that here,
        // so a name shaped like this fails the whole backup closed rather than silently reading, or
        // silently omitting, the wrong value.
        if (valueName.Contains('\0'))
            throw new IOException($"a registry value name under '{keyPath}' contained an embedded NUL character; refusing to read it.");

        // A line break or any other control character in a name cannot be written into a REGEDIT5 line:
        // the file would come out malformed yet still count as a good backup, and the deletion that follows
        // trusts that backup. Failing the whole backup is the only closed outcome, since the backup is per
        // root key and the caller deletes everything once it returns a path.
        EnsureNameIsWritable(valueName, "value", keyPath);

        // Read BEFORE the name is written to the section, and ERROR_FILE_NOT_FOUND (the
        // value vanished between GetValueNames and this read) writes NOTHING for it, not even the name.
        // The old `hex(0):` placeholder for ANY read failure meant a restore could recreate a value that
        // never existed, or paper over a real read error as if the value were simply empty.
        if (!TryReadRawValueWithRetry(key.Handle, valueName, out var regType, out var raw, keyPath, maxValueBytes))
            return;

        sb.Append(valueName.Length == 0 ? "@" : $"\"{EscapeRegText(valueName)}\"").Append('=');

        switch (regType)
        {
            case RegSzType:
                AppendStringValue(sb, raw);
                break;

            case RegExpandSzType:
                sb.Append("hex(2):").Append(ToHexBytes(raw));
                break;

            case RegMultiSzType:
                sb.Append("hex(7):").Append(ToHexBytes(raw));
                break;

            case RegBinaryType:
                sb.Append("hex:").Append(ToHexBytes(raw));
                break;

            case RegDwordType:
                // The shorthand is only correct for an exact 4-byte value; anything else (5-8 bytes would be
                // cut to 4, anything longer is uncastable) is written as the exact raw
                // bytes under the same type tag instead of guessing at a 32-bit value that was never there.
                if (raw.Length == 4)
                    sb.Append("dword:").Append(BitConverter.ToUInt32(raw).ToString("x8"));
                else
                    sb.Append("hex(4):").Append(ToHexBytes(raw));
                break;

            case RegQwordType:
                // hex(b) is the REG_QWORD type tag regardless of the raw byte count; a real 8-byte QWORD
                // and an oversized/undersized one are both written the exact same way, from the raw bytes.
                sb.Append("hex(b):").Append(ToHexBytes(raw));
                break;

            default:
                // Unknown/rare types (REG_DWORD_BIG_ENDIAN, REG_LINK, the three resource-list kinds, or
                // anything future) always round-trip as their own raw type tag and raw bytes; nothing here
                // ever loses data by pretending to know a shape it does not.
                sb.Append("hex(").Append(regType.ToString("x")).Append("):").Append(ToHexBytes(raw));
                break;
        }

        sb.Append("\r\n");
    }

    /// <summary>
    /// A REG_SZ read raw as UTF-16LE, with exactly one trailing NUL terminator trimmed if the registry
    /// stored one (`reg export` never writes it back). <paramref name="raw"/> only gets a quoted string
    /// when re-encoding the decoded text reproduces the EXACT same bytes, which catches every way a
    /// REG_SZ can fail to be clean UTF-16 (odd byte length, lone surrogate half: <see cref="Encoding.Unicode"/>
    /// silently replaces those). An embedded NUL (it would cut the string dead on import) and a raw CR/LF
    /// (it would corrupt REGEDIT5's single-line quoted format) are checked separately, since both
    /// round-trip fine as .NET text. Any other control character (a tab, an escape) is not something the
    /// quoted form promises to carry through a restore either. Any of these sends the value to
    /// <c>hex(1):</c> (REG_SZ's own type tag) with the exact raw bytes.
    /// </summary>
    private static void AppendStringValue(StringBuilder sb, byte[] raw)
    {
        var text = Encoding.Unicode.GetString(raw);
        var trailingNulStripped = false;
        if (text.EndsWith('\0'))
        {
            text = text[..^1];
            trailingNulStripped = true;
        }

        if (!RoundTripsCleanly(text, raw, trailingNulStripped) || text.Any(char.IsControl))
        {
            sb.Append("hex(1):").Append(ToHexBytes(raw));
            return;
        }

        sb.Append('"').Append(EscapeRegText(text)).Append('"');
    }

    /// <summary>
    /// True only when re-encoding <paramref name="text"/> reproduces <paramref name="raw"/> byte for byte
    /// (minus the one trailing NUL already stripped out of <paramref name="text"/>, if there was one). Any
    /// mismatch, including one caused by an odd raw length or a lone surrogate half that
    /// <see cref="Encoding.Unicode"/> silently replaced on decode, means the quoted form would not be the
    /// same data, so this returns false rather than risk it.
    /// </summary>
    private static bool RoundTripsCleanly(string text, byte[] raw, bool trailingNulStripped)
    {
        try
        {
            var reEncoded = Encoding.Unicode.GetBytes(text);
            var expected = trailingNulStripped ? raw[..^2] : raw;
            return reEncoded.AsSpan().SequenceEqual(expected);
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    /// <summary>
    /// Reads one value's RAW Win32 type and bytes straight off <paramref name="handle"/>, bypassing every
    /// interpretation <see cref="RegistryKey.GetValue(string)"/> applies. Two calls, the Win32 idiom: the
    /// first with a null buffer to learn size and type, the second to read.
    ///
    /// A value that GROWS between the calls comes back as ERROR_MORE_DATA on the second; this retries with
    /// the newly reported size, bounded by <see cref="MaxSizeRetries"/> so a forever-growing value cannot
    /// spin. ERROR_FILE_NOT_FOUND on EITHER call (the value vanished since GetValueNames/the marker check)
    /// returns false, the only case treated as "nothing to write"; every other error throws and fails the
    /// whole backup closed.
    /// </summary>
    private static bool TryReadRawValueWithRetry(
        SafeRegistryHandle handle, string valueName, out uint regType, out byte[] raw, string? keyPath = null,
        int maxValueBytes = MaxValueBytes) =>
        TryReadRawValueWithRetryCore(MaxSizeRetries, valueName, _ => OneRawReadAttempt(handle, valueName, keyPath, maxValueBytes), out regType, out raw);

    /// <summary>Outcome of one size-query-then-read attempt, the unit <see cref="TryReadRawValueWithRetryCore"/> retries.</summary>
    internal enum RawReadOutcome { Success, MoreData, NotFound }

    internal readonly record struct RawReadAttempt(RawReadOutcome Outcome, uint RegType, byte[] Raw);

    /// <summary>
    /// One real size-query-then-read pair against the live registry, the same two Win32 calls
    /// <see cref="TryReadRawValueWithRetry"/> always used. Extracted so <see cref="TryReadRawValueWithRetryCore"/>
    /// can be driven by a fake attempt delegate in tests, deterministically, with no real thread racing a
    /// real registry key.
    /// </summary>
    private static RawReadAttempt OneRawReadAttempt(SafeRegistryHandle handle, string valueName, string? keyPath, int maxValueBytes)
    {
        uint size = 0;
        var sizeResult = RegQueryValueExSize(handle, valueName, IntPtr.Zero, out var regType, IntPtr.Zero, ref size);
        if (sizeResult == ErrorFileNotFound)
            return new RawReadAttempt(RawReadOutcome.NotFound, regType, []);
        if (sizeResult != ErrorSuccess)
            throw new IOException($"could not query registry value '{valueName}' (Win32 error {sizeResult}).");

        if (size == 0)
            return new RawReadAttempt(RawReadOutcome.Success, regType, []);

        // Before the allocation: the size is whatever a user-writable value reports.
        EnsureValueFits(size, valueName, keyPath, maxValueBytes);

        var buffer = new byte[size];
        var dataResult = RegQueryValueExData(handle, valueName, IntPtr.Zero, out regType, buffer, ref size);
        if (dataResult == ErrorSuccess)
        {
            if (size != buffer.Length)
                Array.Resize(ref buffer, (int)size);
            return new RawReadAttempt(RawReadOutcome.Success, regType, buffer);
        }

        if (dataResult == ErrorFileNotFound)
            return new RawReadAttempt(RawReadOutcome.NotFound, regType, []);
        if (dataResult == ErrorMoreData)
            return new RawReadAttempt(RawReadOutcome.MoreData, regType, []); // grew again between the size query and the read; retry with the fresh size

        throw new IOException($"could not read registry value '{valueName}' (Win32 error {dataResult}).");
    }

    /// <summary>
    /// The bounded retry loop itself, independent of where an attempt's result comes from. Production calls
    /// this through <see cref="OneRawReadAttempt"/> against the live registry; tests call it with a fake
    /// <paramref name="attempt"/> delegate that reports "more data" (or "more data" then success) on demand,
    /// so the "kept growing" exception and the successful-after-a-regrow path are both deterministic, no
    /// background thread racing a real key needed.
    /// </summary>
    internal static bool TryReadRawValueWithRetryCore(
        int maxRetries, string valueName, Func<int, RawReadAttempt> attempt, out uint regType, out byte[] raw)
    {
        regType = 0;
        raw = [];

        for (var i = 0; i < maxRetries; i++)
        {
            var result = attempt(i);
            if (result.Outcome == RawReadOutcome.NotFound)
                return false;
            if (result.Outcome == RawReadOutcome.Success)
            {
                regType = result.RegType;
                raw = result.Raw;
                return true;
            }
            // MoreData: grew again between the size query and the read; retry with the fresh size
        }

        throw new IOException($"registry value '{valueName}' kept growing across {maxRetries} read attempts; refusing to guess at its size.");
    }

    [DllImport("advapi32.dll", EntryPoint = "RegQueryValueExW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int RegQueryValueExSize(
        SafeRegistryHandle hKey, string lpValueName, IntPtr lpReserved, out uint lpType, IntPtr lpData, ref uint lpcbData);

    [DllImport("advapi32.dll", EntryPoint = "RegQueryValueExW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int RegQueryValueExData(
        SafeRegistryHandle hKey, string lpValueName, IntPtr lpReserved, out uint lpType, byte[] lpData, ref uint lpcbData);

    private static string ToHexBytes(IReadOnlyList<byte> bytes)
    {
        if (bytes.Count == 0)
            return string.Empty;

        var sb = new StringBuilder(bytes.Count * 3 - 1);
        for (var i = 0; i < bytes.Count; i++)
        {
            if (i > 0)
                sb.Append(',');
            sb.Append(bytes[i].ToString("x2"));
        }

        return sb.ToString();
    }

    /// <summary>Backslash and quote are the only characters a REGEDIT5 string needs escaped.</summary>
    private static string EscapeRegText(string value) =>
        value.Replace("\\", "\\\\").Replace("\"", "\\\"");

    /// <summary><c>reg export</c> always writes the long hive name, never the <c>HKLM</c>/<c>HKCU</c>
    /// shorthand this app's own key paths use internally.</summary>
    internal static string ToFullHiveName(string keyPath)
    {
        var separator = keyPath.IndexOf('\\');
        var (hive, rest) = separator <= 0 ? (keyPath, string.Empty) : (keyPath[..separator], keyPath[separator..]);

        var full = hive switch
        {
            "HKLM" => "HKEY_LOCAL_MACHINE",
            "HKCU" => "HKEY_CURRENT_USER",
            _ => hive,
        };

        return full + rest;
    }
}
