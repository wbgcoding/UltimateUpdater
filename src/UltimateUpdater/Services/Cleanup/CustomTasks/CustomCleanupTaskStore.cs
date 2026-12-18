using System.IO;
using System.Text.Json;
using UltimateUpdater.Services.App;

namespace UltimateUpdater.Services.Cleanup.CustomTasks;

/// <summary>Stores the user's custom tasks in settings.json.</summary>
public sealed class CustomCleanupTaskStore
{
    private readonly SettingsService _settings;
    private readonly LoggingService _logging;
    private readonly ICustomPathProbe _probe;

    public CustomCleanupTaskStore(SettingsService settings, LoggingService logging)
        : this(settings, logging, new CustomPathProbe())
    {
    }

    internal CustomCleanupTaskStore(SettingsService settings, LoggingService logging, ICustomPathProbe probe)
    {
        _settings = settings;
        _logging = logging;
        _probe = probe;
    }

    public event EventHandler? Changed;

    public IReadOnlyList<CustomCleanupTask> All()
    {
        lock (_settings.CustomCleanupTasksLock)
            return _settings.Current.CustomCleanupTasks.Select(task => task.Copy()).ToArray();
    }

    public CustomCleanupTask? Find(Guid id)
    {
        lock (_settings.CustomCleanupTasksLock)
            return _settings.Current.CustomCleanupTasks.Find(task => task.Id == id)?.Copy();
    }

    /// <summary>True while a task with this id (as a timer stores it) exists.</summary>
    public bool Exists(string taskId)
    {
        lock (_settings.CustomCleanupTasksLock)
            return _settings.Current.CustomCleanupTasks.Any(task => string.Equals(task.Id.ToString(), taskId, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Saves a task by id and assigns an id to a new task. Returns a resource key on path refusal, or null
    /// when the change is accepted. A write failure is logged and the change stays available this session.
    /// </summary>
    public string? Save(CustomCleanupTask task)
    {
        ArgumentNullException.ThrowIfNull(task);

        var saved = task.Copy();
        saved.Normalize();
        var source = CustomCleanupPathValidator.Validate(
            saved.SourceFolder, CustomPathRole.Source, saved.IsFiltered, saved.Action, _probe, runElevated: saved.RunElevated);
        if (!source.Allowed)
            return source.ReasonKey ?? "CustomTaskPathBlocked";

        if (saved.Action == CustomTaskAction.Move)
        {
            var destination = CustomCleanupPathValidator.Validate(
                saved.DestinationFolder, CustomPathRole.Destination, saved.IsFiltered, saved.Action, _probe, saved.SourceFolder, saved.RunElevated);
            if (!destination.Allowed)
                return destination.ReasonKey ?? "CustomTaskPathBlocked";
        }

        lock (_settings.CustomCleanupTasksLock)
        {
            var stored = _settings.Current.CustomCleanupTasks;
            if (saved.Id == Guid.Empty)
                saved.Id = Guid.NewGuid();

            var index = stored.FindIndex(existing => existing.Id == saved.Id);
            if (saved.CreatedAt == default)
                saved.CreatedAt = index < 0 ? DateTimeOffset.UtcNow : stored[index].CreatedAt;

            if (index < 0)
            {
                stored.Add(saved);
            }
            else
            {
                // An edited definition is a new task to the user: saved profiles must not re-tick it.
                if (CustomTaskDefinitionHash.Compute(stored[index]) != CustomTaskDefinitionHash.Compute(saved))
                {
                    var selectionId = "custom:" + saved.Id;
                    foreach (var profile in _settings.Current.CleanupProfiles)
                        profile.Selection.Remove(selectionId);
                }

                stored[index] = saved;
            }

            task.Id = saved.Id;
            task.CreatedAt = saved.CreatedAt;
        }

        Persist();
        Changed?.Invoke(this, EventArgs.Empty);
        return null;
    }

    public bool Delete(Guid id)
    {
        lock (_settings.CustomCleanupTasksLock)
        {
            var current = _settings.Current;
            if (current.CustomCleanupTasks.RemoveAll(task => task.Id == id) == 0)
                return false;

            var selectionId = "custom:" + id;
            foreach (var profile in current.CleanupProfiles)
                profile.Selection.Remove(selectionId);
        }

        Persist();
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private void Persist()
    {
        try
        {
            _settings.Save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                                   or ArgumentException or InvalidOperationException)
        {
            _logging.Error("Failed to save settings.json", ex);
        }
    }
}
