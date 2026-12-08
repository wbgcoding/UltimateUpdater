namespace UltimateUpdater.Services.Scan;

/// <summary>
/// The "hold back new versions" rule: a version younger than the chosen number of days is shown, but neither
/// preselected nor announced. It needs the release date, so a row whose source does not know it is never held back.
/// </summary>
public static class HoldBack
{
    /// <summary>The choices the settings offer; 0 is off.</summary>
    public static readonly IReadOnlyList<int> AllowedDays = [0, 1, 3, 7, 14];

    /// <summary>Snaps a stored value (a hand edit) to the largest allowed choice at or below it; negative means off.</summary>
    public static int Normalize(int days) => AllowedDays.LastOrDefault(allowed => allowed <= days);

    /// <summary>The moment the hold ends, or null when nothing is held (off, or no release date).</summary>
    public static DateTimeOffset? Until(DateTimeOffset? published, int days) =>
        days > 0 && published is { } date ? date.AddDays(days) : null;

    public static bool IsHeldBack(DateTimeOffset? published, int days, DateTimeOffset now) =>
        Until(published, days) is { } until && now < until;
}
