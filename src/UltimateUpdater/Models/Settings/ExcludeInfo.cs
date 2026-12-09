namespace UltimateUpdater.Models.Settings;

/// <summary>What the ignore list shows beside a key in <see cref="AppSettings.Excludes"/>: the program's name,
/// its source and the day it was ignored. Kept in <see cref="AppSettings.ExcludeInfo"/>, never the other way round:
/// a key without an entry (an older settings file) is still a valid, listed ignore.</summary>
public sealed record ExcludeInfo(string Name, string? SourceId, DateTimeOffset Since)
{
    /// <summary>For the JSON reader and the settings reset check, which both build an empty instance first.</summary>
    public ExcludeInfo() : this(string.Empty, null, default)
    {
    }
}
