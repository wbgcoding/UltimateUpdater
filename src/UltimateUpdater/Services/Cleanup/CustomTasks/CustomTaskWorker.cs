using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using UltimateUpdater.Models;
using UltimateUpdater.Services.Elevation;
using UltimateUpdater.Services.Install;

namespace UltimateUpdater.Services.Cleanup.CustomTasks;

/// <summary>What the worker made of a custom task payload: the task to run, or the reason it was refused.</summary>
internal sealed record CustomTaskPayloadCheck(CustomCleanupTask? Task, string? ReasonKey, string? LogReason);

/// <summary>
/// The "cleanup-custom-task" job inside the elevated worker: runs one custom cleanup task the user marked
/// <see cref="CustomCleanupTask.RunElevated"/>. The payload is the whole task definition, never an id the worker
/// looks up in settings a standard user can edit. It is size-checked, schema-checked (an unknown field or a value
/// out of range is refused) and its folders go through <see cref="CustomCleanupPathValidator"/> again here, inside
/// the elevated process, before <see cref="CustomCleanupExecutor.RunElevatedAsync"/> locks them.
/// </summary>
internal static class CustomTaskWorker
{
    internal const string JobKind = "cleanup-custom-task";

    /// <summary>Largest payload accepted. A real task is a few hundred bytes.</summary>
    internal const int MaxPayloadBytes = 8 * 1024;

    private const string FailedKey = "CleanupTargetFailed";

    private static readonly JsonSerializerOptions Strict = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    /// <summary>Reads and validates a payload without touching the disk (the probe answers every folder question).</summary>
    internal static CustomTaskPayloadCheck Check(JsonElement payload, ICustomPathProbe probe)
    {
        static CustomTaskPayloadCheck Refuse(string key, string log) => new(null, key, log);

        if (payload.ValueKind != JsonValueKind.Object)
            return Refuse(FailedKey, "the payload is not an object");

        var raw = payload.GetRawText();
        if (Encoding.UTF8.GetByteCount(raw) > MaxPayloadBytes)
            return Refuse(FailedKey, "the payload is too large");

        CustomCleanupTask? task;
        try
        {
            task = JsonSerializer.Deserialize<CustomCleanupTask>(raw, Strict);
        }
        catch (JsonException ex)
        {
            return Refuse(FailedKey, "the payload does not match a task: " + ex.Message);
        }

        if (task is null)
            return Refuse(FailedKey, "the payload is empty");

        // A value Normalize would quietly replace is a refusal here. The old single filter is never sent by this version:
        // converting it here would turn a missing condition into "everything".
        if (task.LegacyFilter is not null || task.LegacySizeBytes is not null)
            return Refuse(FailedKey, "the payload uses the old filter format");
        if (!Enum.IsDefined(task.AgeUnit) || !Enum.IsDefined(task.Action)
            || !Enum.IsDefined(task.Zip) || !Enum.IsDefined(task.CompressionLevel))
            return Refuse(FailedKey, "the payload holds a value out of range");
        if (!task.RunElevated)
            return Refuse(FailedKey, "the task is not marked to run with administrator rights");

        task.Normalize();
        var source = CustomCleanupPathValidator.Validate(
            task.SourceFolder, CustomPathRole.Source, task.IsFiltered, task.Action, probe, runElevated: true);
        if (!source.Allowed)
            return Refuse(source.ReasonKey ?? FailedKey, "the source folder is refused: " + source.ReasonKey);

        if (task.Action == CustomTaskAction.Move)
        {
            var destination = CustomCleanupPathValidator.Validate(
                task.DestinationFolder, CustomPathRole.Destination, task.IsFiltered, task.Action, probe, task.SourceFolder, runElevated: true);
            if (!destination.Allowed)
                return Refuse(destination.ReasonKey ?? FailedKey, "the destination folder is refused: " + destination.ReasonKey);
        }

        return new(task, null, null);
    }

    public static async Task RunJobAsync(
        JsonElement payload, StreamWriter writer, string jobId, LoggingService logging, CancellationToken cancellationToken,
        PauseGate? pause = null)
    {
        var check = Check(payload, new CustomPathProbe());
        if (check.Task is not { } task)
        {
            logging.Warn($"Custom task refused: {check.LogReason}.");
            ElevatedWorker.Send(writer, jobId, new InstallProgressMessage
            {
                Type = "result", SourceId = "custom-task", Success = false, Error = check.ReasonKey ?? FailedKey,
            });
            ElevatedWorker.Send(writer, jobId, new InstallProgressMessage { Type = "done" });
            return;
        }

        var result = await new CustomCleanupExecutor(logging).RunElevatedAsync(task, cancellationToken, pause);
        ElevatedWorker.Send(writer, jobId, new InstallProgressMessage
        {
            Type = "result",
            SourceId = "custom-task",
            Success = result.RefusedReasonKey is null,
            Error = result.RefusedReasonKey,
            TaskFiles = result.Files,
            TaskBytes = result.Bytes,
            TaskSkippedFiles = result.SkippedFiles,
            TaskSkippedBytes = result.SkippedBytes,
        });
        ElevatedWorker.Send(writer, jobId, new InstallProgressMessage { Type = "done" });
    }
}
