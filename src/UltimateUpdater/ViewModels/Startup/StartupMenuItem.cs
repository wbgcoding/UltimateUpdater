namespace UltimateUpdater.ViewModels.Startup;

/// <summary>
/// One entry of a row's right-click menu. The view model builds the list (so a test can read what a row offers) and the
/// window turns it into menu items; an item with <see cref="Children"/> opens a submenu.
/// </summary>
public sealed class StartupMenuItem
{
    internal StartupMenuItem(string key, string headerKey, Func<Task>? action = null, bool isEnabled = true)
    {
        Key = key;
        HeaderKey = headerKey;
        Action = action;
        IsEnabled = isEnabled && action is not null;
    }

    /// <summary>Stable id of the action (<c>disable</c>, <c>keep-off</c>, <c>task-delete</c>, ...), what a test looks for.</summary>
    public string Key { get; }

    public string HeaderKey { get; }

    public string Header => LocalizationService.Instance[HeaderKey];

    /// <summary>False for a locked row, an action that cannot run now, and an entry that only holds a submenu with nothing to pick.</summary>
    public bool IsEnabled { get; }

    /// <summary>Ticked: the current choice of a submenu (the start type a service has now).</summary>
    public bool IsChecked { get; init; }

    public IReadOnlyList<StartupMenuItem> Children { get; init; } = [];

    public bool HasChildren => Children.Count > 0;

    internal Func<Task>? Action { get; }

    /// <summary>Runs the action; a disabled item does nothing.</summary>
    public Task InvokeAsync() => IsEnabled && Action is { } action ? action() : Task.CompletedTask;

    /// <summary>A submenu header: enabled while at least one child is.</summary>
    internal static StartupMenuItem Submenu(string key, string headerKey, IReadOnlyList<StartupMenuItem> children) =>
        new(key, headerKey, () => Task.CompletedTask, isEnabled: children.Any(child => child.IsEnabled)) { Children = children };
}
