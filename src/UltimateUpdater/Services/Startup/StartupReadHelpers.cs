using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using UltimateUpdater.Services.Uninstall;

namespace UltimateUpdater.Services.Startup;

internal static class StartupReadHelpers
{
    internal const int MaxValueLength = 4096;
    internal const int MaxTextBytes = (MaxValueLength + 1) * sizeof(char);

    internal static object? ReadRegistryValue(RegistryKey key, string name, int maxBytes)
    {
        var bytes = new byte[maxBytes];
        var size = bytes.Length;
        var status = RegQueryValueEx(key.Handle, name, IntPtr.Zero, out var type, bytes, ref size);
        const int FileNotFound = 2;
        if (status == FileNotFound)
            return null;
        if (status != 0 || size > bytes.Length || size < 0)
            throw new IOException("Startup registry value could not be read within its size limit.");

        return type switch
        {
            RegistryValueKind.String or RegistryValueKind.ExpandString when size % sizeof(char) == 0 => DecodeText(bytes, size),
            RegistryValueKind.Binary => bytes[..size],
            RegistryValueKind.DWord when size == sizeof(int) => BinaryPrimitives.ReadInt32LittleEndian(bytes),
            _ => throw new IOException("Startup registry value has an invalid type or size."),
        };
    }

    private static readonly UnicodeEncoding RegistryText = new(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true);

    private static string DecodeText(byte[] bytes, int size)
    {
        var text = RegistryText.GetString(bytes, 0, size);
        return text.EndsWith('\0') ? text[..^1] : text;
    }

    internal enum TargetState { Unknown, File, Directory, Missing }

    internal static TargetState Probe(string path)
    {
        // Only ordinary drive paths are probed. UNC, device paths, mapped drives and reparse points
        // stay unknown so a read does not connect to a server or label an unverified target broken.
        if (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] is not ('\\' or '/') ||
            path.IndexOfAny([':', '*', '?', '<', '>', '|', '"'], 2) >= 0)
        {
            return TargetState.Unknown;
        }

        try
        {
            var full = Path.GetFullPath(path);
            var root = Path.GetPathRoot(full)!;
            if (new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Ram or DriveType.CDRom))
                return TargetState.Unknown;

            var current = root;
            var attributes = FileAttributes.Directory;
            foreach (var part in full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, part);
                attributes = File.GetAttributes(current);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    return TargetState.Unknown;
            }

            return (attributes & FileAttributes.Directory) != 0 ? TargetState.Directory : TargetState.File;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return TargetState.Missing;
        }
        catch (Exception ex) when (IsReadError(ex))
        {
            return TargetState.Unknown;
        }
    }

    internal static string? ResolveWindowsPath(string? value, string windowsDirectory)
    {
        var path = CleanText(value)?.Trim('"');
        if (string.IsNullOrEmpty(path) || path.Any(char.IsControl) ||
            path.IndexOfAny(['%', '"', '|', '?', '*', '<', '>']) >= 0)
            return null;

        const string systemRoot = @"\SystemRoot\";
        if (windowsDirectory.Length > 0 && path.StartsWith(systemRoot, StringComparison.OrdinalIgnoreCase))
            return Path.Combine(windowsDirectory, path[systemRoot.Length..]);

        if (Path.IsPathFullyQualified(path))
            return path;

        if (windowsDirectory.Length == 0)
            return null;

        if (path.StartsWith(@"System32\", StringComparison.OrdinalIgnoreCase))
            return Path.Combine(windowsDirectory, path);

        return path.IndexOfAny(['\\', '/', ':']) < 0
            ? Path.Combine(windowsDirectory, "System32", path)
            : null;
    }

    internal static string? LoadLocalResource(string source, string windowsDirectory)
    {
        var separator = source.LastIndexOf(',');
        if (separator <= 1 || !int.TryParse(source.AsSpan(separator + 1), NumberStyles.Integer,
            CultureInfo.InvariantCulture, out var resource) || resource >= 0)
        {
            return null;
        }

        var path = ResolveWindowsPath(Expand(source[1..separator]), windowsDirectory);
        if (path is null || path.IndexOfAny([',', ';']) >= 0 || Probe(path) != TargetState.File)
            return null;

        return IndirectString.Load(string.Create(CultureInfo.InvariantCulture, $"@{path},{resource}"));
    }

    internal static string? Expand(string? value) =>
        value is null ? null : CleanText(Environment.ExpandEnvironmentVariables(value));

    internal static string? CleanText(string? value)
    {
        if (value is null || value.Length > MaxValueLength ||
            value.Any(c => char.IsControl(c) && c is not ('\t' or '\r' or '\n')))
            return null;

        var text = value.Trim();
        return text.Length == 0 ? null : text;
    }

    internal static bool IsReadError(Exception error) =>
        error is IOException or UnauthorizedAccessException or SecurityException or ArgumentException or NotSupportedException;

    [DllImport("advapi32.dll", EntryPoint = "RegQueryValueExW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegQueryValueEx(SafeRegistryHandle key, string name, IntPtr reserved,
        out RegistryValueKind type, [Out] byte[] data, ref int size);
}
