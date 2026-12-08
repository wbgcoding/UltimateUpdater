namespace UltimateUpdater.Services.App;

/// <summary>
/// What the tray icon says about the machine: the menu's grey first line. Kept as the numbers, not the text,
/// so a language switch rebuilds it in the new language.
/// </summary>
/// <param name="Checked">False until a scan result exists (a first run or a start that has not scanned yet).</param>
/// <param name="Count">Updates the table lists.</param>
/// <param name="Critical">How many of them are critical.</param>
public readonly record struct TrayStatus(bool Checked, int Count, int Critical)
{
    /// <summary>Before the first scan.</summary>
    public static TrayStatus NotChecked { get; } = new(false, 0, 0);

    /// <summary>The menu's grey line: how many updates there are, or that nothing was checked yet.</summary>
    public string Summary()
    {
        var strings = LocalizationService.Instance;
        if (!Checked)
            return strings["TrayCountNotChecked"];
        if (Count <= 0)
            return strings["TrayCountNone"];
        if (Critical > 0)
            return string.Format(strings["TrayCountCritical"], Count, Critical);
        return Count == 1 ? strings["TrayCountLineOne"] : string.Format(strings["TrayCountLine"], Count);
    }
}
