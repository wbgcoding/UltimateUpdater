using System.Diagnostics;
using System.Globalization;
using System.IO;
using Microsoft.Win32;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Uninstall;
using static UltimateUpdater.Services.Startup.StartupReadHelpers;

namespace UltimateUpdater.Services.Startup;

/// <summary>Reads service configuration and running state without asking for elevation.</summary>
internal sealed partial class ServiceReader(LoggingService logging)
{
    private const string ServicesKey = @"SYSTEM\CurrentControlSet\Services";
    private const int UserServiceFlag = 0x40;
    private const int UserServiceInstanceFlag = 0x80;
    private readonly LoggingService _logging = logging;

    public IReadOnlyList<StartupEntry> Read(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var windowsDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Windows,
            Environment.SpecialFolderOption.DoNotVerify);
        var services = ReadConfiguredServices(windowsDirectory, cancellationToken);
        var templates = services.Where(service => (service.Type & UserServiceFlag) != 0)
            .Select(service => service.Entry.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var runningNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var service in ReadRunningServices(cancellationToken))
        {
            runningNames.Add(service.Name);
            if ((service.Type & (UserServiceFlag | UserServiceInstanceFlag)) != 0 &&
                TemplateOf(service.Name, templates) is { } template)
            {
                runningNames.Add(template);
            }
        }

        return services.Where(service => (service.Type & UserServiceFlag) == 0 ||
                TemplateOf(service.Entry.Name, templates) is null)
            .Select(service => service.Entry with { IsRunning = runningNames.Contains(service.Entry.Name) })
            .ToList();
    }

    private List<(StartupEntry Entry, int Type)> ReadConfiguredServices(string windowsDirectory, CancellationToken token)
    {
        var services = new List<(StartupEntry Entry, int Type)>();
        try
        {
            using var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var root = hive.OpenSubKey(ServicesKey, writable: false);
            if (root is null)
                return services;

            foreach (var name in root.GetSubKeyNames())
            {
                token.ThrowIfCancellationRequested();
                if (name.Length is 0 or > MaxValueLength || name.Any(char.IsControl))
                    continue;

                try
                {
                    using var key = root.OpenSubKey(name, writable: false);
                    if (key is null || ReadDword(key, "Type") is not int type || !IsSupportedServiceType(type))
                        continue;

                    var start = ParseStartType(ReadDword(key, "Start"), ReadDword(key, "DelayedAutostart"));
                    if (start is null)
                        continue;

                    services.Add((ReadEntry(key, name, start.Value, windowsDirectory), type));
                }
                catch (Exception ex) when (IsReadError(ex))
                {
                    _logging.Warn("Startup services: skipped an unreadable service key.");
                }
            }
        }
        catch (Exception ex) when (IsReadError(ex))
        {
            _logging.Warn("Startup services: could not list service keys.");
        }

        return services;
    }

    private StartupEntry ReadEntry(RegistryKey key, string name, StartupServiceStartType start, string windowsDirectory)
    {
        var command = Expand(ReadText(key, "ImagePath"));
        var image = ResolveImagePath(command, windowsDirectory, () => ReadServiceDll(key),
            path => Probe(path) == TargetState.File);
        string? LoadResource(string source) => LoadLocalResource(source, windowsDirectory);

        return new StartupEntry
        {
            Kind = StartupKind.Service,
            Location = StartupLocation.Service,
            Scope = StartupScope.Machine,
            Name = name,
            ServiceName = name,
            DisplayName = ResolveDisplayName(name, ReadText(key, "DisplayName"), LoadResource),
            Description = ResolveText(ReadText(key, "Description"), LoadResource),
            StartType = start,
            Account = ReadText(key, "ObjectName"),
            Enabled = start != StartupServiceStartType.Disabled,
            Command = command,
            ExecutablePath = image,
            Publisher = ReadPublisher(image),
        };
    }

    private string? ReadServiceDll(RegistryKey service)
    {
        try
        {
            using var parameters = service.OpenSubKey("Parameters", writable: false);
            return parameters is null ? null : Expand(ReadText(parameters, "ServiceDll"));
        }
        catch (Exception ex) when (IsReadError(ex))
        {
            _logging.Warn("Startup services: could not read service DLL metadata.");
            return null;
        }
    }

    private string? ReadPublisher(string? image)
    {
        if (image is null || Probe(image) != TargetState.File)
            return null;

        try
        {
            return CleanText(FileVersionInfo.GetVersionInfo(image).CompanyName);
        }
        catch (Exception ex) when (IsReadError(ex) || ex is System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private object? ReadValue(RegistryKey key, string name, int maxBytes)
    {
        try
        {
            return ReadRegistryValue(key, name, maxBytes);
        }
        catch (Exception ex) when (IsReadError(ex))
        {
            _logging.Warn($"Startup services: ignored an unreadable or oversized {name} value.");
            return null;
        }
    }

    private int? ReadDword(RegistryKey key, string name) =>
        ReadValue(key, name, sizeof(int)) is int value ? value : null;

    private string? ReadText(RegistryKey key, string name) => CleanText(ReadValue(key, name, MaxTextBytes) as string);

    internal static bool IsSupportedServiceType(int type) => type is 0x10 or 0x20 or 0x50 or 0x60;

    internal static StartupServiceStartType? ParseStartType(int? start, int? delayed) => start switch
    {
        2 when delayed == 1 => StartupServiceStartType.AutomaticDelayed,
        2 => StartupServiceStartType.Automatic,
        3 => StartupServiceStartType.Manual,
        4 => StartupServiceStartType.Disabled,
        _ => null,
    };

    internal static string? TemplateOf(string name, IReadOnlySet<string> templates)
    {
        var separator = name.LastIndexOf('_');
        if (separator <= 0 || !ulong.TryParse(name.AsSpan(separator + 1), NumberStyles.AllowHexSpecifier,
            CultureInfo.InvariantCulture, out _))
        {
            return null;
        }

        var template = name[..separator];
        return templates.Contains(template) ? template : null;
    }

    internal static string? ResolveImagePath(string? command, string windowsDirectory, Func<string?> readServiceDll,
        Func<string, bool> fileExists)
    {
        if (command is null || UninstallCommandLine.SplitArguments(command) is not { Count: > 0 } tokens)
            return null;

        var unquoted = command[0] != '"';
        var image = unquoted ? RegistryCleanupSafety.ExtractFilePath(command, fileExists) ?? tokens[0] : tokens[0];
        var path = ToServicePath(image, windowsDirectory);
        if (!string.Equals(Path.GetFileName(path), "svchost.exe", StringComparison.OrdinalIgnoreCase))
            return path;

        IEnumerable<string> arguments = unquoted && image != tokens[0]
            ? UninstallCommandLine.SplitArguments(command[image.Length..]) ?? []
            : tokens.Skip(1);
        return arguments.Any(arg => string.Equals(arg, "-k", StringComparison.OrdinalIgnoreCase))
            ? ToServicePath(readServiceDll(), windowsDirectory)
            : path;
    }

    private static string? ToServicePath(string? value, string windowsDirectory)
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

    internal static string ResolveDisplayName(string keyName, string? value, Func<string, string?> loadResource) =>
        ResolveText(value, loadResource) ?? keyName;

    private static string? ResolveText(string? value, Func<string, string?> loadResource)
    {
        var text = CleanText(value);
        return text?.StartsWith('@') == true ? CleanText(loadResource(text)) : text;
    }

    private static string? LoadLocalResource(string source, string windowsDirectory)
    {
        var separator = source.LastIndexOf(',');
        if (separator <= 1 || !int.TryParse(source.AsSpan(separator + 1), NumberStyles.Integer,
            CultureInfo.InvariantCulture, out var resource) || resource >= 0)
        {
            return null;
        }

        var path = ToServicePath(Expand(source[1..separator]), windowsDirectory);
        if (path is null || path.IndexOfAny([',', ';']) >= 0 || Probe(path) != TargetState.File)
            return null;

        return IndirectString.Load(string.Create(CultureInfo.InvariantCulture, $"@{path},{resource}"));
    }

    private static string? Expand(string? value) =>
        value is null ? null : CleanText(Environment.ExpandEnvironmentVariables(value));

    private static string? CleanText(string? value)
    {
        if (value is null || value.Length > MaxValueLength ||
            value.Any(c => char.IsControl(c) && c is not ('\t' or '\r' or '\n')))
            return null;

        var text = value.Trim();
        return text.Length == 0 ? null : text;
    }
}
