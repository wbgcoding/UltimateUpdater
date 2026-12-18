using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace UltimateUpdater.Services.Cleanup.CustomTasks;

/// <summary>
/// The SHA-256 (lowercase hex) of an own task's definition: every field that decides what the task touches and how, in one
/// fixed order with the lengths of the text fields in front, so no two different definitions share the same bytes. The name
/// and the creation time are left out, they change nothing the task does. An edit that changes what the task would do
/// changes the hash, which is how an approval given for the old definition stops applying to the new one.
/// </summary>
internal static class CustomTaskDefinitionHash
{
    internal static string Compute(CustomCleanupTask task)
    {
        var canonical = new StringBuilder("uu-custom-task-v2");
        Add(canonical, task.Id.ToString("D"));
        Add(canonical, task.SourceFolder);
        Add(canonical, task.IncludeSubfolders);
        Add(canonical, task.AgeValue?.ToString(CultureInfo.InvariantCulture) ?? string.Empty);
        Add(canonical, (int)task.AgeUnit);
        Add(canonical, task.NamePatterns);
        Add(canonical, task.LargerThanBytes?.ToString(CultureInfo.InvariantCulture) ?? string.Empty);
        Add(canonical, task.SmallerThanBytes?.ToString(CultureInfo.InvariantCulture) ?? string.Empty);
        Add(canonical, (int)task.Action);
        Add(canonical, task.DestinationFolder ?? string.Empty);
        Add(canonical, (int)task.Zip);
        Add(canonical, (int)task.CompressionLevel);
        Add(canonical, task.NamePattern);
        Add(canonical, task.RemoveEmptySubfolders);
        Add(canonical, task.RunElevated);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical.ToString())));
    }

    private static void Add(StringBuilder canonical, string value) =>
        canonical.Append('|').Append(value.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(value);

    private static void Add(StringBuilder canonical, bool value) => Add(canonical, value ? "1" : "0");

    private static void Add(StringBuilder canonical, long value) => Add(canonical, value.ToString(CultureInfo.InvariantCulture));
}
