namespace UltimateUpdater.ViewModels.Cleanup;

/// <summary>One row of the top-3 bar list beside the ring, width already scaled against the
/// largest of the three, so the view has nothing left to compute. <paramref name="TargetId"/> names the area a click on the row shows in the list.</summary>
public sealed record CleanupTopAreaViewModel(string Title, string SizeText, double BarWidth, string TargetId)
{
    public override string ToString() => $"{Title}, {SizeText}";
}
