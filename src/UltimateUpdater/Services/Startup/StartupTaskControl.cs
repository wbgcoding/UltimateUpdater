using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using static UltimateUpdater.Services.Platform.ComLateBound;

namespace UltimateUpdater.Services.Startup;

/// <summary>The few Task Scheduler actions the startup changer and the elevated startup worker use.</summary>
internal interface IStartupTaskControl
{
    /// <summary>True when a task with this full path exists.</summary>
    bool Exists(string taskPath);

    void SetEnabled(string taskPath, bool enabled);

    /// <summary>Asks the Task Scheduler service to start the task; the service runs it under the task's own principal.</summary>
    void Run(string taskPath);

    void Delete(string taskPath);
}

/// <summary>
/// Task Scheduler through its late-bound COM object. A failure is the COM error itself: access denied
/// (<see cref="AccessDenied"/>) is how an unelevated call learns that a task needs the admin helper.
/// </summary>
internal sealed class StartupTaskControl : IStartupTaskControl
{
    internal const int AccessDenied = unchecked((int)0x80070005);
    internal const int NotFound = unchecked((int)0x80070002);
    internal const int PathNotFound = unchecked((int)0x80070003);

    /// <summary>A task path is a backslash-rooted path of plain segments: no drive, no dots, no control characters.</summary>
    internal static bool IsValidTaskPath([NotNullWhen(true)] string? path)
    {
        if (string.IsNullOrEmpty(path) || path.Length > 260 || path[0] != '\\' || path.Length == 1 || path[^1] == '\\')
            return false;

        foreach (var segment in path[1..].Split('\\'))
        {
            if (segment.Length == 0 || segment is "." or ".." || segment.Any(c => char.IsControl(c) || c is ':' or '/'
                    or '*' or '?' or '"' or '<' or '>' or '|'))
            {
                return false;
            }
        }

        return true;
    }

    public bool Exists(string taskPath)
    {
        using var scope = new ComScope();
        try
        {
            return Open(scope, taskPath) is not null;
        }
        catch (COMException ex) when (ex.HResult is NotFound or PathNotFound)
        {
            return false;
        }
    }

    public void SetEnabled(string taskPath, bool enabled)
    {
        using var scope = new ComScope();
        var task = Open(scope, taskPath) ?? throw new COMException("The task does not exist.", NotFound);
        SetProperty(task, "Enabled", enabled);
    }

    public void Run(string taskPath)
    {
        using var scope = new ComScope();
        var task = Open(scope, taskPath) ?? throw new COMException("The task does not exist.", NotFound);
        scope.Track(Invoke(task, "Run", (object?)null));
    }

    public void Delete(string taskPath)
    {
        if (!IsValidTaskPath(taskPath))
            throw new ArgumentException("Not a task path.", nameof(taskPath));

        using var scope = new ComScope();
        var service = Connect(scope);
        var split = taskPath.LastIndexOf('\\');
        var folderPath = split == 0 ? "\\" : taskPath[..split];
        var folder = scope.Track(Invoke(service, "GetFolder", folderPath))
            ?? throw new COMException("The task folder does not exist.", PathNotFound);
        Invoke(folder, "DeleteTask", taskPath[(split + 1)..], 0);
    }

    private static object? Open(ComScope scope, string taskPath)
    {
        if (!IsValidTaskPath(taskPath))
            throw new ArgumentException("Not a task path.", nameof(taskPath));

        var service = Connect(scope);
        var root = scope.Track(Invoke(service, "GetFolder", "\\"));
        return root is null ? null : scope.Track(Invoke(root, "GetTask", taskPath));
    }

    private static object Connect(ComScope scope)
    {
        var service = scope.Track(CreateComObject("Schedule.Service"))
            ?? throw new COMException("Task Scheduler is unavailable.", unchecked((int)0x80040154));
        Invoke(service, "Connect");
        return service;
    }
}
