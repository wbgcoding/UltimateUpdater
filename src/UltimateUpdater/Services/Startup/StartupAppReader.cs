using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Uninstall;

namespace UltimateUpdater.Services.Startup;

/// <summary>Reads startup apps in the current user's context. Registry commands and shortcuts are never run.</summary>
internal sealed class StartupAppReader
{
    internal const int MaxValueLength = 4096;
    private const int MaxTextBytes = (MaxValueLength + 1) * sizeof(char);
    internal const string CurrentVersion = @"Software\Microsoft\Windows\CurrentVersion";
    internal const string ApprovedRoot = CurrentVersion + @"\Explorer\StartupApproved";
    internal const string StoreRoot = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData";

    private readonly LoggingService _logging;
    private readonly IStartupAppRegistry _registry;
    private readonly PackagedApps _packages;
    private readonly string _userFolder;
    private readonly string _commonFolder;
    private readonly Func<string, string?> _readCompanyName;
    private readonly ConcurrentDictionary<string, Lazy<string?>> _publishers = new(StringComparer.OrdinalIgnoreCase);

    public StartupAppReader(LoggingService logging)
        : this(logging, new StartupAppRegistry(logging))
    {
    }

    private StartupAppReader(LoggingService logging, StartupAppRegistry registry)
        : this(logging, registry, new PackagedApps(registry),
            Environment.GetFolderPath(Environment.SpecialFolder.Startup, Environment.SpecialFolderOption.DoNotVerify),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup, Environment.SpecialFolderOption.DoNotVerify))
    {
    }

    internal StartupAppReader(LoggingService logging, IStartupAppRegistry registry, PackagedApps packages,
        string userFolder, string commonFolder, Func<string, string?>? readCompanyName = null)
    {
        _logging = logging;
        _registry = registry;
        _packages = packages;
        _userFolder = userFolder;
        _commonFolder = commonFolder;
        _readCompanyName = readCompanyName ?? (path => FileVersionInfo.GetVersionInfo(path).CompanyName);
    }

    public IReadOnlyList<StartupEntry> Read(CancellationToken cancellationToken = default)
    {
        var entries = ReadRegistry(RegistryHive.CurrentUser, cancellationToken);
        entries.AddRange(ReadRegistry(RegistryHive.LocalMachine, cancellationToken));
        entries.AddRange(ReadFolders(cancellationToken));
        return entries;
    }

    internal List<StartupEntry> ReadRegistry(RegistryHive hive, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var entries = new List<StartupEntry>();
        if (hive == RegistryHive.CurrentUser)
        {
            ReadRun(entries, hive, RegistryView.Registry64, "Run", "Run", StartupLocation.RunUser, cancellationToken);
            ReadRun(entries, hive, RegistryView.Registry64, "RunOnce", "Run", StartupLocation.RunOnceUser, cancellationToken);
            ReadStoreApps(entries, cancellationToken);
        }
        else
        {
            ReadRun(entries, hive, RegistryView.Registry64, "Run", "Run", StartupLocation.RunMachine, cancellationToken);
            ReadRun(entries, hive, RegistryView.Registry64, "RunOnce", "Run", StartupLocation.RunOnceMachine, cancellationToken);
            ReadRun(entries, hive, RegistryView.Registry32, "Run", "Run32", StartupLocation.RunMachine32, cancellationToken);
        }

        return entries;
    }

    private void ReadRun(List<StartupEntry> entries, RegistryHive hive, RegistryView view, string key,
        string approvalKey, StartupLocation location, CancellationToken token)
    {
        var path = CurrentVersion + @"\" + key;
        foreach (var name in ReadNames(hive, view, path, subkeys: false))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (name.Length > MaxValueLength || name.Any(char.IsControl) ||
                    _registry.ReadValue(hive, view, path, name, MaxTextBytes) is not string command || !IsCommand(command))
                {
                    LogSkipped(location);
                    continue;
                }

                var expanded = Environment.ExpandEnvironmentVariables(command);
                if (!IsCommand(expanded) || UninstallCommandLine.SplitArguments(expanded) is not { Count: > 0 } arguments ||
                    arguments[0].Length == 0)
                {
                    LogSkipped(location);
                    continue;
                }

                // Reuse the uninstaller's path split for unquoted paths with spaces. The argument
                // splitter also handles commands that only name a program Windows finds at launch.
                var executable = RegistryCleanupSafety.ExtractFilePath(expanded,
                    candidate => Probe(candidate) == TargetState.File) ?? arguments[0];
                var displayName = name.Length == 0 ? Path.GetFileName(executable) : name;
                entries.Add(CreateEntry(hive, location, name, displayName, expanded,
                    Path.IsPathFullyQualified(executable) ? executable : null, approvalKey));
            }
            catch (Exception ex) when (IsReadError(ex))
            {
                LogSkipped(location);
            }
        }
    }

    private void ReadStoreApps(List<StartupEntry> entries, CancellationToken token)
    {
        const RegistryHive hive = RegistryHive.CurrentUser;
        const RegistryView view = RegistryView.Registry64;
        foreach (var family in ReadNames(hive, view, StoreRoot, subkeys: true))
        {
            token.ThrowIfCancellationRequested();
            if (!IsKeySegment(family))
            {
                LogSkipped(StartupLocation.StoreApp);
                continue;
            }

            var packageKey = StoreRoot + @"\" + family;
            string? displayName = null;
            foreach (var task in ReadNames(hive, view, packageKey, subkeys: true))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if (!IsKeySegment(task) || family.Length + 1 + task.Length > MaxValueLength)
                    {
                        LogSkipped(StartupLocation.StoreApp);
                        continue;
                    }

                    var state = _registry.ReadValue(hive, view, packageKey + @"\" + task, "State", sizeof(int));
                    if (state is null)
                        continue;

                    if (state is not int code || code is not (0 or 1 or 2 or 4 or 5))
                    {
                        LogSkipped(StartupLocation.StoreApp);
                        continue;
                    }

                    if (displayName is null)
                    {
                        var packageName = _packages.FindAllByFamily(family).FirstOrDefault()?.Name;
                        displayName = packageName is not null && IsName(packageName) ? packageName : family;
                    }

                    entries.Add(new StartupEntry
                    {
                        Kind = StartupKind.App,
                        Location = StartupLocation.StoreApp,
                        Scope = StartupScope.User,
                        Name = family + @"\" + task,
                        DisplayName = displayName,
                        Enabled = code is 2 or 5,
                        Locked = code is 4 or 5,
                    });
                }
                catch (Exception ex) when (IsReadError(ex))
                {
                    LogSkipped(StartupLocation.StoreApp);
                }
            }
        }
    }

    private List<StartupEntry> ReadFolders(CancellationToken token)
    {
        List<StartupEntry> ReadBoth()
        {
            var entries = new List<StartupEntry>();
            ReadFolder(entries, _userFolder, RegistryHive.CurrentUser, StartupLocation.StartupFolderUser, token);
            ReadFolder(entries, _commonFolder, RegistryHive.LocalMachine, StartupLocation.StartupFolderCommon, token);
            return entries;
        }

        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA ||
            (_userFolder.Length == 0 && _commonFolder.Length == 0))
            return ReadBoth();

        var result = new TaskCompletionSource<List<StartupEntry>>();
        var thread = new Thread(() =>
        {
            try
            {
                result.SetResult(ReadBoth());
            }
            catch (Exception ex)
            {
                result.SetException(ex);
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return result.Task.GetAwaiter().GetResult();
    }

    private void ReadFolder(List<StartupEntry> entries, string folder, RegistryHive hive, StartupLocation location,
        CancellationToken token)
    {
        if (Probe(folder) != TargetState.Directory)
            return;

        try
        {
            var options = new EnumerationOptions
            {
                AttributesToSkip = FileAttributes.ReparsePoint,
                IgnoreInaccessible = false,
            };
            foreach (var file in Directory.EnumerateFiles(folder, "*", options))
            {
                token.ThrowIfCancellationRequested();
                var extension = Path.GetExtension(file).ToLowerInvariant();
                if (extension is not (".lnk" or ".url" or ".exe" or ".bat" or ".cmd"))
                    continue;

                try
                {
                    var name = Path.GetFileName(file);
                    if (!IsName(name) || file.Length > MaxValueLength)
                    {
                        LogSkipped(location);
                        continue;
                    }

                    var executable = extension switch
                    {
                        ".lnk" => ReadShortcutPath(file),
                        ".url" => null,
                        _ => file,
                    };
                    if (executable is not null && !IsCommand(executable))
                    {
                        LogSkipped(location);
                        continue;
                    }

                    entries.Add(CreateEntry(hive, location, name, Path.GetFileNameWithoutExtension(file),
                        file, executable, "StartupFolder"));
                }
                catch (Exception ex) when (IsReadError(ex) || ex is COMException or InvalidCastException)
                {
                    LogSkipped(location);
                }
            }
        }
        catch (Exception ex) when (IsReadError(ex))
        {
            _logging.Warn($"Startup: could not read {location}.");
        }
    }

    private StartupEntry CreateEntry(RegistryHive hive, StartupLocation location, string name, string displayName,
        string command, string? executable, string approvalKey)
    {
        var target = executable is null ? TargetState.Unknown : Probe(executable);
        return new StartupEntry
        {
            Kind = StartupKind.App,
            Location = location,
            Scope = hive == RegistryHive.CurrentUser ? StartupScope.User : StartupScope.Machine,
            Name = name,
            DisplayName = displayName,
            Command = command,
            ExecutablePath = executable,
            TargetMissing = target is TargetState.Missing or TargetState.Directory,
            Publisher = target == TargetState.File ? PublisherOf(executable!) : null,
            Enabled = ReadApproval(hive, approvalKey, name),
        };
    }

    private bool ReadApproval(RegistryHive hive, string key, string name)
    {
        try
        {
            // Run32 names the redirected Run list, but its approval is stored in the native Explorer key.
            var value = _registry.ReadValue(hive, RegistryView.Registry64, ApprovedRoot + @"\" + key, name, 12);
            if (value is null)
                return true;

            if (value is byte[] bytes)
            {
                if (bytes.Length != 12)
                    _logging.Warn("Startup: ignored an invalid approval value length.");
                return StartupApprovedCodec.IsEnabled(bytes);
            }
        }
        catch (Exception ex) when (IsReadError(ex))
        {
            // Missing or malformed approval has the same enabled default as the codec.
        }

        _logging.Warn("Startup: ignored an unreadable or invalid approval value.");
        return true;
    }

    private IReadOnlyList<string> ReadNames(RegistryHive hive, RegistryView view, string key, bool subkeys)
    {
        try
        {
            return _registry.ReadNames(hive, view, key, subkeys);
        }
        catch (Exception ex) when (IsReadError(ex))
        {
            _logging.Warn("Startup: could not list a registry key.");
            return [];
        }
    }

    private string? PublisherOf(string path) => _publishers.GetOrAdd(Path.GetFullPath(path),
        key => new Lazy<string?>(() =>
        {
            try
            {
                var companyName = _readCompanyName(key)?.Trim();
                return companyName is not null && IsName(companyName) ? companyName : null;
            }
            catch (Exception ex) when (IsReadError(ex) || ex is System.ComponentModel.Win32Exception)
            {
                return null;
            }
        })).Value;

    private enum TargetState { Unknown, File, Directory, Missing }

    private static TargetState Probe(string path)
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

    private static string? ReadShortcutPath(string path)
    {
        const uint RawPath = 4;
        var shellLink = new StartMenuShortcuts.ShellLink();
        try
        {
            ((StartMenuShortcuts.IPersistFile)shellLink).Load(path, 0);
            var buffer = new StringBuilder(MaxValueLength + 2);
            ((StartMenuShortcuts.IShellLinkW)shellLink).GetPath(buffer, buffer.Capacity, IntPtr.Zero, RawPath);
            return buffer.Length == 0 ? null : Environment.ExpandEnvironmentVariables(buffer.ToString());
        }
        finally
        {
            Marshal.ReleaseComObject(shellLink);
        }
    }

    private void LogSkipped(StartupLocation location) => _logging.Warn($"Startup: skipped an invalid {location} entry.");

    private static bool IsName(string value) =>
        value.Length is > 0 and <= MaxValueLength && !value.Any(char.IsControl);

    private static bool IsKeySegment(string value) => IsName(value) && !value.Contains('\\');

    private static bool IsCommand(string value) =>
        value.Length <= MaxValueLength && !string.IsNullOrWhiteSpace(value) &&
        !value.Any(c => char.IsControl(c) && c != '\t');

    internal static bool IsReadError(Exception error) =>
        error is IOException or UnauthorizedAccessException or SecurityException or ArgumentException or NotSupportedException;
}

internal interface IStartupAppRegistry
{
    IReadOnlyList<string> ReadNames(RegistryHive hive, RegistryView view, string path, bool subkeys);
    object? ReadValue(RegistryHive hive, RegistryView view, string path, string name, int maxBytes);
}

internal sealed class StartupAppRegistry(LoggingService logging) : IStartupAppRegistry, IRegistryView
{
    public IReadOnlyList<string> ReadNames(RegistryHive hive, RegistryView view, string path, bool subkeys)
    {
        using var root = RegistryKey.OpenBaseKey(hive, view);
        using var key = root.OpenSubKey(path, writable: false);
        return key is null ? [] : subkeys ? key.GetSubKeyNames() : key.GetValueNames();
    }

    public object? ReadValue(RegistryHive hive, RegistryView view, string path, string name, int maxBytes)
    {
        using var root = RegistryKey.OpenBaseKey(hive, view);
        using var key = root.OpenSubKey(path, writable: false);
        if (key is null)
            return null;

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

    // PackagedApps uses a hive prefix. Startup package metadata is only read from HKCU.
    private const string UserPrefix = @"HKCU\";
    private const int MaxTextBytes = (StartupAppReader.MaxValueLength + 1) * sizeof(char);

    public IReadOnlyList<string> SubKeyNames(string keyPath)
    {
        if (!keyPath.StartsWith(UserPrefix, StringComparison.OrdinalIgnoreCase))
            return [];

        try
        {
            return ReadNames(RegistryHive.CurrentUser, RegistryView.Registry64, keyPath[UserPrefix.Length..], subkeys: true);
        }
        catch (Exception ex) when (StartupAppReader.IsReadError(ex))
        {
            logging.Warn("Startup: could not list package metadata.");
            return [];
        }
    }

    public string? Value(string keyPath, string valueName)
    {
        if (!keyPath.StartsWith(UserPrefix, StringComparison.OrdinalIgnoreCase))
            return null;

        try
        {
            var value = ReadValue(RegistryHive.CurrentUser, RegistryView.Registry64, keyPath[UserPrefix.Length..],
                valueName, MaxTextBytes);
            if (value is null || value is string { Length: <= StartupAppReader.MaxValueLength })
                return value as string;
        }
        catch (Exception ex) when (StartupAppReader.IsReadError(ex))
        {
            // Package metadata is optional when no readable display name is available.
        }

        logging.Warn("Startup: ignored an unreadable or invalid package metadata value.");
        return null;
    }

    [DllImport("advapi32.dll", EntryPoint = "RegQueryValueExW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegQueryValueEx(SafeRegistryHandle key, string name, IntPtr reserved,
        out RegistryValueKind type, [Out] byte[] data, ref int size);
}
