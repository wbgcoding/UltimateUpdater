using System.IO;
using System.Text.Json;
using UltimateUpdater.Models;
using UltimateUpdater.Services.Support;

namespace UltimateUpdater.Services.Startup;

/// <summary>The newest startup measurement the app keeps, as written to <c>startup-impact.json</c>.</summary>
internal sealed class CachedStartupImpact
{
    public int Version { get; set; } = StartupImpactStore.CurrentVersion;

    public DateTimeOffset MeasuredUtc { get; set; }

    public long? LastBootMs { get; set; }

    public List<StartupImpactItem> Items { get; set; } = [];
}

/// <summary>
/// The app's copy of the newest startup measurement, <c>AppPaths.LocalDirectory\startup-impact.json</c>. Written by the
/// app process only (the elevated worker writes no file); a file of an unknown version, too large or damaged reads as
/// "no measurement", so the next chance measures again.
/// </summary>
internal sealed class StartupImpactStore(string path, LoggingService logging)
{
    internal const int CurrentVersion = 1;
    private const long MaxFileBytes = 1024 * 1024;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };

    internal static string DefaultPath => Path.Combine(Services.App.AppPaths.LocalDirectory, "startup-impact.json");

    internal CachedStartupImpact? Load()
    {
        try
        {
            var text = AtomicFile.TryReadAllText(path, MaxFileBytes);
            if (text is null)
                return null;

            var cached = JsonSerializer.Deserialize<CachedStartupImpact>(text, Json);
            if (cached is null || cached.Version != CurrentVersion)
                return null;

            cached.Items = cached.Items is null ? [] : Clean(cached.Items);
            return cached;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            logging.Info($"The startup impact cache could not be read: {ex.GetType().Name}.");
            return null;
        }
    }

    internal bool Save(CachedStartupImpact cached)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            AtomicFile.WriteAllText(path, JsonSerializer.Serialize(cached, Json));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logging.Warn($"The startup impact cache could not be written: {ex.GetType().Name}.");
            return false;
        }
    }

    /// <summary>
    /// The items worth keeping: at most <see cref="StartupInfoParser.MaxItems"/>, each with a fully qualified path, a
    /// lower-cased key and no negative figure. A value that arrived over a pipe or from the file is never trusted as is.
    /// </summary>
    internal static List<StartupImpactItem> Clean(IEnumerable<StartupImpactItem?> items) =>
        items.Where(i => i is { Path.Length: > 0 and <= 520 } && Path.IsPathFullyQualified(i.Path))
            .Take(StartupInfoParser.MaxItems)
            .Select(i => new StartupImpactItem
            {
                Path = i!.Path.Replace('/', '\\').ToLowerInvariant(),
                CpuMs = Math.Max(0, i.CpuMs),
                DiskBytes = Math.Max(0, i.DiskBytes),
            })
            .ToList();
}
