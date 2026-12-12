using System.Runtime.InteropServices;
using UltimateUpdater.Services.Automation;
using static UltimateUpdater.Services.Platform.ComLateBound;
using static UltimateUpdater.Services.Startup.StartupReadHelpers;

namespace UltimateUpdater.Services.Startup;

internal sealed record ScheduledTaskReadResult(IReadOnlyList<StartupEntry> Entries, int UnreadableCount, bool TimedOut);

internal sealed class ScheduledTaskReader
{
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(20);
    private readonly SemaphoreSlim _readGate = new(1, 1);
    private readonly LoggingService _logging;
    private readonly Func<object?> _createService;
    private readonly TimeSpan _timeout;
    private readonly string? _ownExecutable;

    public ScheduledTaskReader(LoggingService logging)
        : this(logging, () => CreateComObject("Schedule.Service"), ReadTimeout)
    {
    }

    internal ScheduledTaskReader(LoggingService logging, Func<object?> createService, TimeSpan timeout, string? ownExecutable = null)
    {
        _logging = logging;
        _createService = createService;
        _timeout = timeout;
        _ownExecutable = ownExecutable ?? Environment.ProcessPath;
    }

    public async Task<ScheduledTaskReadResult> ReadAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(_timeout);
        var token = budget.Token;
        var progress = new ReadProgress();

        var worker = Task.Run(async () =>
        {
            await _readGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                new Scan(_logging, progress, token, _ownExecutable).Read(_createService);
            }
            finally
            {
                _readGate.Release();
            }
        });

        try
        {
            await worker.WaitAsync(token).ConfigureAwait(false);
            return progress.Snapshot(timedOut: false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // A synchronous COM call may still be unwinding. It keeps its own scope and the scan gate.
            _ = worker.ContinueWith(faulted => { _ = faulted.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            cancellationToken.ThrowIfCancellationRequested();
            return progress.Snapshot(timedOut: true);
        }
    }

    private sealed class ReadProgress
    {
        private readonly object _gate = new();
        private readonly List<StartupEntry> _entries = [];
        private int _unreadableCount;

        public void Add(StartupEntry entry)
        {
            lock (_gate)
                _entries.Add(entry);
        }

        public void MarkDenied()
        {
            lock (_gate)
                _unreadableCount++;
        }

        public ScheduledTaskReadResult Snapshot(bool timedOut)
        {
            lock (_gate)
                return new ScheduledTaskReadResult(_entries.ToArray(), _unreadableCount, timedOut);
        }
    }

    private sealed class Scan(LoggingService logging, ReadProgress progress, CancellationToken token, string? ownExecutable)
    {
        private const string RootPath = @"\";
        private const int IncludeHiddenTasks = 1;
        private const int ExecActionType = 0;
        // Task Scheduler reports "never" as 1899-12-30 or 1999-11-30 depending on the field and version.
        private static readonly DateTime NoRunDate = new(2000, 1, 1);

        public void Read(Func<object?> createService)
        {
            using var session = new ComScope();
            try
            {
                token.ThrowIfCancellationRequested();
                if (session.Track(createService()) is not { } service)
                {
                    logging.Warn("Startup tasks: Task Scheduler is unavailable.");
                    return;
                }

                Call(service, "Connect", null, null, null, null);
                var pending = new Queue<string>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { RootPath };
                pending.Enqueue(RootPath);
                while (pending.TryDequeue(out var path))
                    ReadFolder(service, path, pending, seen);
            }
            catch (Exception ex) when (IsSchedulerError(ex))
            {
                RecordFailure(ex, "connect to Task Scheduler");
            }
        }

        private void ReadFolder(object service, string path, Queue<string> pending, HashSet<string> seen)
        {
            using var objects = new ComScope();
            object? folder;
            try
            {
                folder = objects.Track(Call(service, "GetFolder", path));
            }
            catch (Exception ex) when (IsSchedulerError(ex))
            {
                RecordFailure(ex, "open a task folder");
                return;
            }

            if (folder is null)
                return;

            var tasksDenied = ReadFolderItems(folder, "GetTasks", [IncludeHiddenTasks], ReadTask);
            if (tasksDenied)
                progress.MarkDenied();

            var foldersDenied = ReadFolderItems(folder, "GetFolders", [0], child =>
            {
                if (TaskPathOf(Property(child, "Path")) is { } childPath && seen.Add(childPath))
                    pending.Enqueue(childPath);
            });

            if (foldersDenied && !tasksDenied)
                progress.MarkDenied();
        }

        private bool ReadFolderItems(object folder, string method, object?[] arguments, Action<object> processItem)
        {
            using var collectionScope = new ComScope();
            object? collection;
            int count;
            try
            {
                collection = collectionScope.Track(Call(folder, method, arguments));
                if (collection is null)
                    return false;

                count = CollectionCount(collection);
            }
            catch (Exception ex) when (IsSchedulerError(ex))
            {
                if (IsAccessDenied(ex))
                    return true;

                RecordFailure(ex, "list a task folder");
                return false;
            }

            for (var index = 0; index < count; index++)
            {
                using var itemScope = new ComScope();
                try
                {
                    if (itemScope.Track(Item(collection, index + 1)) is { } item)
                        processItem(item);
                }
                catch (Exception ex) when (IsSchedulerError(ex))
                {
                    RecordFailure(ex, "read a task or folder entry");
                }
            }

            return false;
        }

        private void ReadTask(object task)
        {
            if (TaskPathOf(Property(task, "Path")) is not { } path ||
                Property(task, "Name") is not string { Length: > 0 and <= MaxValueLength } name ||
                name.Any(char.IsControl) ||
                Property(task, "Enabled") is not bool enabled)
            {
                logging.Warn("Startup tasks: skipped a task with invalid identity or state.");
                return;
            }

            var state = Property(task, "State") switch
            {
                1 => StartupTaskState.Disabled,
                2 => StartupTaskState.Queued,
                3 => StartupTaskState.Ready,
                4 => StartupTaskState.Running,
                _ => StartupTaskState.Unknown,
            };
            var lastRun = RunTime(Property(task, "LastRunTime"));
            var nextRun = RunTime(Property(task, "NextRunTime"));
            using var objects = new ComScope();
            if (objects.Track(Property(task, "Definition")) is not { } definition)
                return;

            var registration = objects.Track(Property(definition, "RegistrationInfo"));
            var actions = objects.Track(Property(definition, "Actions"));
            var triggers = objects.Track(Property(definition, "Triggers"));
            var principal = objects.Track(Property(definition, "Principal"));
            var runLevel = Property(principal, "RunLevel") switch
            {
                0 => StartupTaskRunLevel.LeastPrivilege,
                1 => StartupTaskRunLevel.Highest,
                _ => (StartupTaskRunLevel?)null,
            };
            var (executable, command) = ReadAction(actions);
            var isOwn = OwnTaskName.Is(path, executable, ownExecutable);
            var entry = new StartupEntry
            {
                Kind = StartupKind.Task,
                Location = StartupLocation.Task,
                Scope = StartupScope.Machine,
                Name = path,
                DisplayName = name,
                TaskPath = path,
                Enabled = enabled,
                TaskState = state,
                IsRunning = state == StartupTaskState.Running,
                LastRun = lastRun,
                NextRun = nextRun,
                Author = ReadRegistrationText(Property(registration, "Author")),
                Description = ReadRegistrationText(Property(registration, "Description")),
                ExecutablePath = executable,
                Command = command,
                Triggers = ReadTriggers(triggers),
                RunLevel = runLevel,
                Account = CleanText(Property(principal, "UserId") as string),
                IsOwn = isOwn,
                Locked = isOwn,
            };

            token.ThrowIfCancellationRequested();
            progress.Add(entry);
        }

        private (string? Executable, string? Command) ReadAction(object? actions)
        {
            var count = CollectionCount(actions);
            var hasNonExec = false;
            for (var index = 0; index < count; index++)
            {
                using var objects = new ComScope();
                if (objects.Track(Item(actions!, index + 1)) is not { } action)
                    continue;

                if (Property(action, "Type") is not int type)
                    continue;

                if (type != ExecActionType)
                {
                    hasNonExec = true;
                    continue;
                }

                var path = Expand(Property(action, "Path") as string)?.Trim('"');
                if (string.IsNullOrEmpty(path) || path.Any(char.IsControl) || path.Contains('"'))
                    return (null, null);

                var args = CleanText(Property(action, "Arguments") as string);
                var program = path.Any(char.IsWhiteSpace) ? $"\"{path}\"" : path;
                return (path, args is null ? program : $"{program} {args}");
            }

            return (null, hasNonExec ? LocalizationService.Instance["StartupTaskComHandler"] : null);
        }

        private StartupTaskTriggers ReadTriggers(object? triggers)
        {
            var count = CollectionCount(triggers);
            var result = StartupTaskTriggers.None;
            for (var index = 0; index < count; index++)
            {
                using var objects = new ComScope();
                var trigger = objects.Track(Item(triggers!, index + 1));
                result |= Property(trigger, "Type") switch
                {
                    9 => StartupTaskTriggers.Logon,
                    8 => StartupTaskTriggers.Boot,
                    1 or 2 or 3 => StartupTaskTriggers.Time,
                    int => StartupTaskTriggers.Other,
                    _ => StartupTaskTriggers.None,
                };
            }

            return result;
        }

        private string? ReadRegistrationText(object? value)
        {
            token.ThrowIfCancellationRequested();
            var text = CleanText(value as string);
            if (text?.StartsWith("$(@", StringComparison.Ordinal) == true && text.EndsWith(')'))
            {
                var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows,
                    Environment.SpecialFolderOption.DoNotVerify);
                return CleanText(LoadLocalResource(text[2..^1], windows));
            }

            return text;
        }

        private static DateTime? RunTime(object? value) =>
            value is DateTime time && time >= NoRunDate ? time : null;

        private static string? TaskPathOf(object? value) =>
            value is string { Length: > 0 and <= MaxValueLength } path &&
            path.StartsWith('\\') && !path.Any(char.IsControl) ? path : null;

        private int CollectionCount(object? collection) =>
            Property(collection, "Count") is int count && count > 0 ? count : 0;

        private object? Call(object target, string method, params object?[] args)
        {
            token.ThrowIfCancellationRequested();
            return Invoke(target, method, args);
        }

        private object? Property(object? target, string property)
        {
            token.ThrowIfCancellationRequested();
            return GetProperty(target, property);
        }

        private object? Item(object collection, int index)
        {
            token.ThrowIfCancellationRequested();
            return InvokeGetItem(collection, index);
        }

        private void RecordFailure(Exception error, string operation)
        {
            if (IsAccessDenied(error))
                progress.MarkDenied();
            else
                logging.Warn($"Startup tasks: could not {operation} (0x{error.HResult:X8}).");
        }

        private static bool IsAccessDenied(Exception error) =>
            error is UnauthorizedAccessException || error.HResult == unchecked((int)0x80070005);

        private static bool IsSchedulerError(Exception error) =>
            IsReadError(error) || error is COMException or InvalidComObjectException or MissingMemberException or InvalidCastException;
    }
}
