namespace UltimateUpdater.Views.Cleanup;

/// <summary>The cleanup window's entry dictionary: it merges the styles and converters (<c>CleanupStyles.xaml</c>) and the item templates inside one card (<see cref="CleanupCandidateTemplates"/>) and holds the per-target card template itself.</summary>
public partial class CleanupTemplates
{
    public CleanupTemplates()
    {
        InitializeComponent();
    }

    /// <summary>The window's log, handed over by <see cref="CleanupWindow"/> right after it loads this dictionary; it is forwarded to the merged item templates, whose context-menu handlers need it.</summary>
    internal LoggingService? Logging
    {
        get => CandidateTemplates.Logging;
        set => CandidateTemplates.Logging = value;
    }

    private CleanupCandidateTemplates CandidateTemplates => MergedDictionaries.OfType<CleanupCandidateTemplates>().Single();
}
