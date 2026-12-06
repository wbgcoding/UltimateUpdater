namespace UltimateUpdater.Services.Cleanup;

/// <summary>
/// A named set of ticked cleanup areas. The two built-in profiles are never stored (they are rules, see
/// <see cref="CleanupProfileRules"/>); only the user's own profiles are persisted in the settings, so the
/// shape stays plain and JSON friendly.
/// </summary>
public sealed class CleanupProfile
{
    /// <summary>A built-in id (<see cref="CleanupProfileIds"/>) or <c>user:&lt;guid&gt;</c>.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>The name shown to the user. For a built-in profile this is the localised word.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Target id to ticked. A target missing here stays off when the profile is applied.</summary>
    public Dictionary<string, bool> Selection { get; set; } = new(StringComparer.Ordinal);

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>The ids of the built-in profiles and the shape of a user profile's id.</summary>
public static class CleanupProfileIds
{
    public const string Standard = "standard";

    public const string Thorough = "thorough";

    /// <summary>Prefix of every id a user profile gets.</summary>
    public const string UserPrefix = "user:";

    public static bool IsBuiltIn(string? id) =>
        string.Equals(id, Standard, StringComparison.Ordinal) || string.Equals(id, Thorough, StringComparison.Ordinal);

    /// <summary>A fresh id for a user profile.</summary>
    public static string NewUserId() => UserPrefix + Guid.NewGuid().ToString("N");
}
