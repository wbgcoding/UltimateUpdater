namespace UltimateUpdater.ViewModels.Main;

/// <summary>What an install runs: <paramref name="Text"/> is a command line when <paramref name="IsCommand"/>, else one plain sentence.</summary>
public readonly record struct InstallDescription(string Text, bool IsCommand);

// The "Runs" block at the bottom of the row's hover text: the command or sentence, who it is for, and whether it needs admin.
public partial class UpdateRowViewModel
{
    private InstallDescription? WhatRuns => _actions?.DescribeInstall(Item);

    public bool HasWhatRuns => WhatRuns is not null;

    public bool HasWhatRunsCommand => WhatRunsCommand is not null;

    public bool HasWhatRunsSentence => WhatRunsSentence is not null;

    public string WhatRunsTitle => LocalizationService.Instance["WhatRunsTitle"];

    /// <summary>The command line, shown in a monospace face; null when the row's source hands off with a sentence or says nothing.</summary>
    public string? WhatRunsCommand => WhatRuns is { IsCommand: true } description ? description.Text : null;

    /// <summary>The one-sentence description of a hand-off (Windows Update, the Store, a launcher); null for a command.</summary>
    public string? WhatRunsSentence => WhatRuns is { IsCommand: false } description ? description.Text : null;

    /// <summary>"For this user only" or "For all users of this PC", the latter followed by the admin line.</summary>
    public string WhatRunsScope => NeedsAdmin
        ? LocalizationService.Instance["WhatRunsScopeMachine"] + Environment.NewLine + LocalizationService.Instance["InstallQueueNeedsAdminTooltip"]
        : LocalizationService.Instance["WhatRunsScopeUser"];

    /// <summary>The whole block as plain text (command or sentence, then scope and admin lines); empty when the source says nothing.</summary>
    public string WhatRunsText => WhatRuns is { } description
        ? string.Join(Environment.NewLine, description.Text, WhatRunsScope)
        : string.Empty;

    private void RefreshWhatRunsText()
    {
        OnPropertyChanged(nameof(WhatRunsTitle));
        OnPropertyChanged(nameof(WhatRunsCommand));
        OnPropertyChanged(nameof(WhatRunsSentence));
        OnPropertyChanged(nameof(WhatRunsScope));
        OnPropertyChanged(nameof(WhatRunsText));
    }
}
