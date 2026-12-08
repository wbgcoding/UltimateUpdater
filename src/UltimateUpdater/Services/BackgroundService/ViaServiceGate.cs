using System.Text.Json;

namespace UltimateUpdater.Services.BackgroundService;

/// <summary>
/// What an elevated worker that the service started (<c>--via-service</c>) may be told to do. No consent prompt stood
/// in front of it, so it accepts only what the account's protected config allows, whatever the pipe sends:
/// <c>install</c> only with <see cref="ServiceAdminScope.Updates"/>; the cleanup kinds only for catalogue rows listed
/// in <see cref="ServiceAdminScope.CleanupRowIds"/> (read-only <c>scan</c> or <c>clean</c>, never a leftovers or
/// registry-finding command); every other kind, every <c>service-*</c> kind and a job of an own task are refused.
/// Own tasks stay refused here until the definition of a task can be hashed again inside the worker.
/// </summary>
internal static class ViaServiceGate
{
    /// <summary>True when the job may run; <paramref name="reason"/> names what was refused otherwise (for the log).</summary>
    internal static bool Allows(string kind, JsonElement payload, ServiceAdminScope scope, out string reason)
    {
        reason = string.Empty;
        switch (kind)
        {
            case "install":
                if (scope.Updates)
                    return true;

                reason = "updates are not allowed to use administrator rights";
                return false;

            case "cleanup" or "cleanup-repair" or "cleanup-diskcleanup" or "cleanup-defrag" or "cleanup-registry":
                return AllowsCleanup(payload, scope, out reason);

            default:
                reason = "this kind of job is not allowed";
                return false;
        }
    }

    private static bool AllowsCleanup(JsonElement payload, ServiceAdminScope scope, out string reason)
    {
        reason = "the cleanup command is not allowed";
        if (payload.ValueKind != JsonValueKind.Object
            || !payload.TryGetProperty("command", out var command) || command.ValueKind != JsonValueKind.String
            || command.GetString() is not ("scan" or "clean"))
        {
            return false;
        }

        if (!payload.TryGetProperty("targetIds", out var ids) || ids.ValueKind != JsonValueKind.Array || ids.GetArrayLength() == 0)
        {
            reason = "the cleanup names no rows";
            return false;
        }

        var allowed = scope.CleanupRowIds.ToHashSet(StringComparer.Ordinal);
        foreach (var id in ids.EnumerateArray())
        {
            if (id.ValueKind != JsonValueKind.String || id.GetString() is not { } text || !allowed.Contains(text))
            {
                reason = "a cleanup row is outside the allowed rows";
                return false;
            }
        }

        reason = string.Empty;
        return true;
    }
}
