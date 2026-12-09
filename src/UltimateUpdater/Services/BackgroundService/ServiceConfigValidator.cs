using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.Automation;

namespace UltimateUpdater.Services.BackgroundService;

/// <summary>
/// The one definition of a valid <see cref="ServiceConfig"/>: used before the elevated worker writes a file and again
/// when the service reads one, so a hand-edited or planted file is held to the same rules as a pushed one. Unknown
/// members, wrong types, out-of-range numbers and ids that no <c>--background</c> launch accepts all refuse the whole
/// config; nothing is repaired.
/// </summary>
internal static partial class ServiceConfigValidator
{
    internal const int MaxJobs = 200;
    internal const int MaxListEntries = 200;
    internal const int MaxStartupDelayMinutes = 240;
    internal const int MaxExcludedKeys = 300;
    internal const int MaxExcludedKeyLength = 160;

    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
    };

    [GeneratedRegex(@"^[a-z0-9-]{1,40}\z")]
    private static partial Regex TaskIdPattern();

    [GeneratedRegex(@"^[0-9a-f]{64}\z")]
    private static partial Regex Sha256Pattern();

    /// <summary>Parses at most <see cref="ServiceConfig.MaxBytes"/> of UTF-8 JSON; null when it is too large or malformed.</summary>
    internal static ServiceConfig? Parse(ReadOnlySpan<byte> utf8)
    {
        if (utf8.Length > ServiceConfig.MaxBytes)
            return null;

        try
        {
            return JsonSerializer.Deserialize<ServiceConfig>(utf8, Json);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
        {
            return null;
        }
    }

    internal static byte[] Serialize(ServiceConfig config) => JsonSerializer.SerializeToUtf8Bytes(config, Json);

    /// <summary>A config that schedules nothing and allows nothing: pushing it removes the account's file.</summary>
    internal static bool IsEmpty(ServiceConfig config) =>
        config.Jobs.Count == 0 && !config.AdminScope.Updates && config.AdminScope.ExcludedKeys.Count == 0
        && config.AdminScope.CleanupRowIds.Count == 0 && config.AdminScope.CustomTasks.Count == 0;

    /// <param name="adminRowIds">The cleanup catalogue rows that need administrator rights and may run unattended, read only when the config lists any.</param>
    internal static bool TryValidate(ServiceConfig config, Func<IReadOnlySet<string>> adminRowIds, out string? error)
    {
        error = null;
        if (config.Schema != ServiceConfig.CurrentSchema)
            return Fail("unknown schema", out error);

        if (config.StartupDelayMinutes is < 0 or > MaxStartupDelayMinutes)
            return Fail("startup delay out of range", out error);

        if (config.Jobs is null || config.Jobs.Count > MaxJobs)
            return Fail("too many jobs", out error);

        if (config.AdminScope is null)
            return Fail("no admin scope", out error);

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var job in config.Jobs)
        {
            if (job is null || !IsJobId(job.JobId) || !seen.Add(job.JobId))
                return Fail("unknown or repeated job id", out error);

            if (!IsValidSchedule(job.Schedule) || !Enum.IsDefined(job.Mode))
                return Fail($"invalid schedule or mode for '{job.JobId}'", out error);
        }

        var scope = config.AdminScope;
        if (scope.CleanupRowIds is null || scope.CustomTasks is null
            || scope.CleanupRowIds.Count > MaxListEntries || scope.CustomTasks.Count > MaxListEntries)
        {
            return Fail("admin scope lists are too long", out error);
        }

        if (scope.ExcludedKeys is null || scope.ExcludedKeys.Count > MaxExcludedKeys
            || scope.ExcludedKeys.Any(key => key is null || key.Length is 0 or > MaxExcludedKeyLength))
        {
            return Fail("the ignored package list is malformed or too long", out error);
        }

        if (scope.CleanupRowIds.Count > 0)
        {
            var admin = adminRowIds();
            if (scope.CleanupRowIds.Any(id => id is null || !admin.Contains(id)) || scope.CleanupRowIds.Distinct().Count() != scope.CleanupRowIds.Count)
                return Fail("a cleanup row is not an unattended admin row of the catalogue", out error);
        }

        var tasks = new HashSet<string>(StringComparer.Ordinal);
        foreach (var task in scope.CustomTasks)
        {
            if (task is null || task.TaskId is null || task.Sha256 is null
                || !TaskIdPattern().IsMatch(task.TaskId) || !Sha256Pattern().IsMatch(task.Sha256) || !tasks.Add(task.TaskId))
            {
                return Fail("an own task entry is malformed", out error);
            }
        }

        return true;
    }

    /// <summary>The same rule the <c>--background</c> argument parser applies.</summary>
    internal static bool IsJobId(string? id) =>
        id is not null && BackgroundLaunch.TryParse(["--background", id], out _);

    private static bool IsValidSchedule(AutomationSchedule? schedule)
    {
        if (schedule is null || !Enum.IsDefined(schedule.Kind) || !Enum.IsDefined(schedule.Day))
            return false;

        return schedule.IntervalHours is >= 1 and <= 720
            && schedule.LogonDelayMinutes is >= 0 and <= 240
            && schedule.TimeOfDay is { Length: 5 } time
            && TimeOnly.TryParseExact(time, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
    }

    private static bool Fail(string reason, out string? error)
    {
        error = reason;
        return false;
    }
}
