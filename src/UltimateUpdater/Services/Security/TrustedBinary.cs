using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace UltimateUpdater.Services.Security;

/// <summary>
/// Authenticode check for an executable the ELEVATED worker is about to launch.
/// Tools are resolved through %PATH%, and winget is reachable only through
/// %LOCALAPPDATA%\Microsoft\WindowsApps, a directory the user can write without admin. Any process running
/// as this user could drop its own winget.exe there and have it run with the administrator token granted
/// to this app. Both signature forms must be handled: winget.exe, powershell.exe and notepad.exe are
/// catalog-signed on Windows 11 and carry no embedded signature, so the file's hash is looked up in the
/// system catalogs first, as Windows does, and only then is the embedded signature tried.
/// </summary>
internal static class TrustedBinary
{
    private static readonly Guid GenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    private const uint UiNone = 2;
    private const uint RevokeNone = 0;
    private const uint ChoiceFile = 1;
    private const uint ChoiceCatalog = 2;
    private const uint StateActionVerify = 1;
    private const uint StateActionClose = 2;
    private const uint SaferFlag = 0x100;
    // Never block an install on a CRL fetch: revocation is not checked, so no network call is made.
    private const uint CacheOnlyUrlRetrieval = 0x1000;

    private const int MaxPath = 260;

    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustFileInfo
    {
        public uint cbStruct;
        [MarshalAs(UnmanagedType.LPWStr)] public string pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustCatalogInfo
    {
        public uint cbStruct;
        public uint dwCatalogVersion;
        [MarshalAs(UnmanagedType.LPWStr)] public string pcwszCatalogFilePath;
        [MarshalAs(UnmanagedType.LPWStr)] public string pcwszMemberTag;
        [MarshalAs(UnmanagedType.LPWStr)] public string pcwszMemberFilePath;
        public IntPtr hMemberFile;
        public IntPtr pbCalculatedFileHash;
        public uint cbCalculatedFileHash;
        public IntPtr pcCatalogContext;
        public IntPtr hCatAdmin;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustData
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pUnionInfo;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        [MarshalAs(UnmanagedType.LPWStr)] public string? pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CatalogInfo
    {
        public uint cbStruct;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = MaxPath)] public string wszCatalogFile;
    }

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid actionId, ref WinTrustData data);

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptCATAdminAcquireContext2(
        out IntPtr catAdmin, IntPtr subsystem, string hashAlgorithm, IntPtr strongHashPolicy, uint flags);

    [DllImport("wintrust.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptCATAdminCalcHashFromFileHandle2(
        IntPtr catAdmin, SafeFileHandle file, ref uint hashSize, byte[]? hash, uint flags);

    [DllImport("wintrust.dll", SetLastError = true)]
    private static extern IntPtr CryptCATAdminEnumCatalogFromHash(
        IntPtr catAdmin, byte[] hash, uint hashSize, uint flags, ref IntPtr previousCatInfo);

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptCATCatalogInfoFromContext(IntPtr catInfo, ref CatalogInfo info, uint flags);

    [DllImport("wintrust.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptCATAdminReleaseCatalogContext(IntPtr catAdmin, IntPtr catInfo, uint flags);

    [DllImport("wintrust.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptCATAdminReleaseContext(IntPtr catAdmin, uint flags);

    /// <summary>The outcome of one signature attempt: a transient failure (the catalog database busy, a
    /// sharing violation, a provider error that says nothing about the file) is told apart from a file that
    /// really is not signed.</summary>
    internal enum SignVerdict { Signed, NotSigned, Transient }

    internal readonly record struct SignCheck(SignVerdict Verdict, string Detail);

    /// <summary>How many times a transient failure is tried, and the pause (times the attempt number) between.</summary>
    internal const int MaxAttempts = 4;
    private const int PauseMilliseconds = 500;

    private const int ErrorNotFound = 1168;
    private const int ErrorFileNotFound = 2;
    private const int ErrorNoMoreItems = 259;
    private const int CryptENotFound = unchecked((int)0x80092004);

    /// <summary>
    /// True for a file Windows itself would consider signed, by catalog or embedded signature.
    /// <paramref name="pinned"/> is the handle the caller holds open across the launch: given one, both forms
    /// read their bytes through it instead of reopening the path, so the answer is about the file that will
    /// actually run. Null answers for the path, fine for a question that is not about launching anything.
    /// </summary>
    public static bool IsSigned(string path, FileStream? pinned = null) => IsSigned(path, pinned, out _);

    /// <summary>
    /// As <see cref="IsSigned(string, FileStream?)"/>, with the reason for a refusal. A failure of the lookup
    /// itself (not of the file) is retried a few times after a short pause, because a catalog database busy
    /// with a Windows servicing job answers wrongly for a moment; a file that verifies on no attempt stays
    /// refused, and the verdict "signed" only ever comes from a verification that succeeded.
    /// </summary>
    public static bool IsSigned(string path, FileStream? pinned, out string? refusal)
    {
        refusal = null;
        if (string.IsNullOrWhiteSpace(path) || (pinned is null && !File.Exists(path)))
        {
            refusal = "file not found";
            return false;
        }

        return SignedWithRetry(
            () => CheckOnce(() => CatalogCheck(path, pinned), () => EmbeddedCheck(path, pinned)),
            attempt => Thread.Sleep(PauseMilliseconds * attempt),
            out refusal);
    }

    /// <summary>The retry rule, with the attempt and the pause injected so a test can drive it.</summary>
    internal static bool SignedWithRetry(Func<SignCheck> attempt, Action<int> pause, out string? refusal)
    {
        refusal = null;
        for (var number = 1; number <= MaxAttempts; number++)
        {
            SignCheck check;
            try
            {
                check = attempt();
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                // No way to tell a real tool from a planted one: refuse, do not guess.
                refusal = ex.GetType().Name;
                return false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                check = new SignCheck(SignVerdict.Transient, $"{ex.GetType().Name}: {ex.Message}");
            }

            if (check.Verdict == SignVerdict.Signed)
                return true;

            refusal = check.Verdict == SignVerdict.Transient ? $"{check.Detail}, attempt {number} of {MaxAttempts}" : check.Detail;
            if (check.Verdict != SignVerdict.Transient)
                return false;

            if (number < MaxAttempts)
                pause(number);
        }

        return false;
    }

    /// <summary>Catalog first, embedded second, as Windows does. A catalog lookup that failed for a reason of
    /// its own wins over the embedded answer: a catalog-signed file has no embedded signature, so the second
    /// attempt says "not signed" about it every time.</summary>
    internal static SignCheck CheckOnce(Func<SignCheck> catalog, Func<SignCheck> embedded)
    {
        var fromCatalog = catalog();
        if (fromCatalog.Verdict == SignVerdict.Signed)
            return fromCatalog;

        var fromFile = embedded();
        if (fromFile.Verdict == SignVerdict.Signed)
            return fromFile;

        return fromCatalog.Verdict == SignVerdict.Transient ? fromCatalog
            : fromFile.Verdict == SignVerdict.Transient ? fromFile
            : new SignCheck(SignVerdict.NotSigned, $"not signed (catalog: {fromCatalog.Detail}; file: {fromFile.Detail})");
    }

    /// <summary>A WinVerifyTrust result that is a statement about the file (no signature, bad digest, an
    /// untrusted chain, a refused policy) and not about the machinery.</summary>
    internal static bool IsDefinitiveVerdict(int code) =>
        ((code >> 16) & 0xFFFF) == 0x800B
        || code is unchecked((int)0x80096010) // TRUST_E_BAD_DIGEST
            or unchecked((int)0x80092026) // CRYPT_E_SECURITY_SETTINGS
            or unchecked((int)0x80092009); // CRYPT_E_NO_MATCH

    internal static SignCheck FromTrustCode(int code, string what) =>
        code == 0 ? new SignCheck(SignVerdict.Signed, what)
        : new SignCheck(IsDefinitiveVerdict(code) ? SignVerdict.NotSigned : SignVerdict.Transient, $"{what} 0x{code:X8}");

    /// <param name="verifyOverride">Test seam: judges each catalog context instead of WinVerifyTrust, so a test
    /// can walk the real enumeration of a system file past its first catalog.</param>
    internal static bool IsCatalogSigned(string path, FileStream? pinned, Func<IntPtr, bool>? verifyOverride = null) =>
        CatalogCheck(path, pinned, verifyOverride).Verdict == SignVerdict.Signed;

    internal static SignCheck CatalogCheck(string path, FileStream? pinned, Func<IntPtr, bool>? verifyOverride = null)
    {
        if (!CryptCATAdminAcquireContext2(out var catAdmin, IntPtr.Zero, "SHA256", IntPtr.Zero, 0))
            return new SignCheck(SignVerdict.Transient, $"catalog context 0x{Marshal.GetLastPInvokeError():X}");

        SafeFileHandle? opened = null;
        try
        {
            // The hash (the whole basis of a catalog verdict) is calculated from the pinned handle when
            // there is one; only without one is the path opened again here.
            var file = pinned is null ? opened = File.OpenHandle(path) : Rewound(pinned);

            uint hashSize = 0;
            CryptCATAdminCalcHashFromFileHandle2(catAdmin, file, ref hashSize, null, 0);
            if (hashSize == 0)
                return new SignCheck(SignVerdict.Transient, $"catalog hash size 0x{Marshal.GetLastPInvokeError():X}");

            var hash = new byte[hashSize];
            if (!CryptCATAdminCalcHashFromFileHandle2(catAdmin, file, ref hashSize, hash, 0))
                return new SignCheck(SignVerdict.Transient, $"catalog hash 0x{Marshal.GetLastPInvokeError():X}");

            var enumerateError = 0;
            var verifyCode = 0;
            var tried = false;

            // A hash can sit in several catalogs (an older, superseded one first), so every one is tried
            // until one verifies. Not in any catalog: the caller falls back to the embedded signature.
            var verified = AnyCatalogVerifies(
                previous =>
                {
                    // The API takes a POINTER to the previous handle; passing the handle itself would make it
                    // read the context's own memory as a handle.
                    var previousCatInfo = previous;
                    var next = CryptCATAdminEnumCatalogFromHash(catAdmin, hash, hashSize, 0, ref previousCatInfo);
                    if (next == IntPtr.Zero)
                        enumerateError = Marshal.GetLastPInvokeError();

                    return next;
                },
                catInfo =>
                {
                    tried = true;
                    if (verifyOverride is not null)
                        return verifyOverride(catInfo);

                    var code = VerifyCatalog(catInfo, catAdmin, hash, hashSize, path, file);
                    if (code != 0 && (verifyCode == 0 || IsDefinitiveVerdict(verifyCode)))
                        verifyCode = code;

                    return code == 0;
                },
                catInfo => CryptCATAdminReleaseCatalogContext(catAdmin, catInfo, 0));

            if (verified)
                return new SignCheck(SignVerdict.Signed, "catalog");

            if (tried)
                return verifyCode != 0 ? FromTrustCode(verifyCode, "catalog verify") : new SignCheck(SignVerdict.NotSigned, "catalog verify refused");

            return enumerateError is 0 or ErrorNotFound or ErrorFileNotFound or ErrorNoMoreItems or CryptENotFound
                ? new SignCheck(SignVerdict.NotSigned, "in no catalog")
                : new SignCheck(SignVerdict.Transient, $"catalog lookup 0x{enumerateError:X}");
        }
        finally
        {
            CryptCATAdminReleaseContext(catAdmin, 0);
            opened?.Dispose();
        }
    }

    /// <summary>
    /// Walks the catalogs that list a file hash: <paramref name="enumerate"/> returns the one after the given
    /// handle (zero first, zero again at the end), <paramref name="verify"/> judges one. Enumerating hands the
    /// previous context back to the system, so only the context that verified is released here.
    /// </summary>
    internal static bool AnyCatalogVerifies(Func<IntPtr, IntPtr> enumerate, Func<IntPtr, bool> verify, Action<IntPtr> release)
    {
        for (var catInfo = enumerate(IntPtr.Zero); catInfo != IntPtr.Zero; catInfo = enumerate(catInfo))
        {
            bool verified;
            try
            {
                verified = verify(catInfo);
            }
            catch
            {
                release(catInfo);
                throw;
            }

            if (verified)
            {
                release(catInfo);
                return true;
            }
        }

        return false;
    }

    /// <summary>The WinVerifyTrust result for one catalog (0 = verified).</summary>
    private static int VerifyCatalog(
        IntPtr catInfoHandle, IntPtr catAdmin, byte[] hash, uint hashSize, string path, SafeFileHandle file)
    {
        var catalog = new CatalogInfo { cbStruct = (uint)Marshal.SizeOf<CatalogInfo>(), wszCatalogFile = string.Empty };
        if (!CryptCATCatalogInfoFromContext(catInfoHandle, ref catalog, 0))
            return Marshal.GetLastPInvokeError() is var error and not 0 ? error : -1;

        var hashHandle = GCHandle.Alloc(hash, GCHandleType.Pinned);
        try
        {
            var catalogInfo = new WinTrustCatalogInfo
            {
                cbStruct = (uint)Marshal.SizeOf<WinTrustCatalogInfo>(),
                pcwszCatalogFilePath = catalog.wszCatalogFile,
                // the member tag is the file hash as an uppercase hex string
                pcwszMemberTag = Convert.ToHexString(hash),
                pcwszMemberFilePath = path,
                hMemberFile = file.DangerousGetHandle(),
                pbCalculatedFileHash = hashHandle.AddrOfPinnedObject(),
                cbCalculatedFileHash = hashSize,
                hCatAdmin = catAdmin,
            };

            return Verify(ChoiceCatalog, catalogInfo);
        }
        finally
        {
            hashHandle.Free();
        }
    }

    private static SignCheck EmbeddedCheck(string path, FileStream? pinned)
    {
        // hFile is what wintrust reads the image from when it is given one, so the embedded signature is
        // checked on the same pinned bytes the catalog attempt just hashed.
        var fileInfo = new WinTrustFileInfo
        {
            cbStruct = (uint)Marshal.SizeOf<WinTrustFileInfo>(),
            pcwszFilePath = path,
            hFile = pinned is null ? IntPtr.Zero : Rewound(pinned).DangerousGetHandle(),
            pgKnownSubject = IntPtr.Zero,
        };

        var code = Verify(ChoiceFile, fileInfo);
        GC.KeepAlive(pinned);
        return FromTrustCode(code, "embedded");
    }

    /// <summary>The pinned handle is shared between the two attempts, and each of them walks the whole
    /// file: so it starts every one of them at the beginning rather than wherever the last left it.</summary>
    private static SafeFileHandle Rewound(FileStream pinned)
    {
        pinned.Seek(0, SeekOrigin.Begin);
        return pinned.SafeFileHandle;
    }

    private static int Verify<T>(uint unionChoice, T unionInfo) where T : struct
    {
        var unionPtr = Marshal.AllocHGlobal(Marshal.SizeOf<T>());
        try
        {
            Marshal.StructureToPtr(unionInfo, unionPtr, fDeleteOld: false);

            var data = new WinTrustData
            {
                cbStruct = (uint)Marshal.SizeOf<WinTrustData>(),
                dwUIChoice = UiNone,
                fdwRevocationChecks = RevokeNone,
                dwUnionChoice = unionChoice,
                pUnionInfo = unionPtr,
                dwStateAction = StateActionVerify,
                dwProvFlags = SaferFlag | CacheOnlyUrlRetrieval,
            };

            var action = GenericVerifyV2;
            var result = WinVerifyTrust(IntPtr.Zero, ref action, ref data);

            // The verify call allocates state that has to be handed back, or the provider leaks it.
            data.dwStateAction = StateActionClose;
            WinVerifyTrust(IntPtr.Zero, ref action, ref data);

            return result;
        }
        finally
        {
            Marshal.DestroyStructure<T>(unionPtr);
            Marshal.FreeHGlobal(unionPtr);
        }
    }
}
