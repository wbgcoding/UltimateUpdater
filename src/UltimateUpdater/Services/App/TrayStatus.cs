namespace UltimateUpdater.Services.App;

/// <summary>
/// What the tray icon says about the machine: the menu's grey first line and the tooltip. Kept as the numbers,
/// not the text, so a language switch rebuilds both in the new language.
/// </summary>
/// <param name="Checked">False until a scan result exists (a first run or a start that has not scanned yet).</param>
/// <param name="Count">Updates the table lists.</param>
/// <param name="Critical">How many of them are critical.</param>
/// <param name="InstallDone">Rows of the running batch that are finished.</param>
/// <param name="InstallTotal">Rows in the running batch; zero while nothing installs.</param>
public readonly record struct TrayStatus(bool Checked, int Count, int Critical, int InstallDone = 0, int InstallTotal = 0)
{
    /// <summary>The tooltip is cut here: <c>NotifyIcon.Text</c> throws past 127 characters.</summary>
    internal const int MaxTooltipLength = 127;

    /// <summary>Before the first scan.</summary>
    public static TrayStatus NotChecked { get; } = new(false, 0, 0, 0, 0);

    public bool IsInstalling => InstallTotal > 0;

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

    /// <summary>The app's name, then the count; while a run installs, its progress instead of the count.</summary>
    public string Tooltip(string title)
    {
        var line = IsInstalling
            ? string.Format(LocalizationService.Instance["TrayTooltipInstalling"], Math.Min(InstallDone + 1, InstallTotal), InstallTotal)
            : Summary();
        return Fit(title + "\n" + line);
    }

    /// <summary>Cuts to the tooltip limit at a word boundary; never leaves half a surrogate pair or a trailing space.</summary>
    internal static string Fit(string text)
    {
        if (text.Length <= MaxTooltipLength)
            return text;

        var cut = MaxTooltipLength;
        var firstLine = text.IndexOf('\n');
        var space = text.LastIndexOf(' ', cut - 1, cut - Math.Max(firstLine, 0));
        if (space > firstLine && space > 0)
            cut = space;
        else if (char.IsHighSurrogate(text[cut - 1]))
            cut--;

        return text[..cut].TrimEnd();
    }
}
