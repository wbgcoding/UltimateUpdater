using CommunityToolkit.Mvvm.ComponentModel;
using UltimateUpdater.Services.Formatting;

namespace UltimateUpdater.ViewModels.Uninstall;

/// <summary>
/// What the confirmation before an uninstall run shows: the rows about to go, how much room they give back, whether a
/// restore point comes first, and the sentence a Risky selection must tick. Pure: the window only binds to it.
/// </summary>
public sealed partial class UninstallConfirmViewModel : ObservableObject
{
    /// <summary>The rows shown before the rest is folded behind "show more".</summary>
    public const int CollapsedRowCount = 6;

    public UninstallConfirmViewModel(IReadOnlyList<UninstallRowViewModel> rows, bool restorePointWanted)
    {
        Rows = rows;
        FirstRows = [.. rows.Take(CollapsedRowCount)];
        MoreRows = [.. rows.Skip(CollapsedRowCount)];
        HasRestorePoint = restorePointWanted;
        AcknowledgeText = rows.Any(row => row.IsRisky) ? Loc["UninstallerAcknowledge"] : null;
    }

    public LocalizationService Loc => LocalizationService.Instance;

    public IReadOnlyList<UninstallRowViewModel> Rows { get; }

    public IReadOnlyList<UninstallRowViewModel> FirstRows { get; }

    /// <summary>The rows behind the "show more" fold; empty when everything fits.</summary>
    public IReadOnlyList<UninstallRowViewModel> MoreRows { get; }

    public bool HasMore => MoreRows.Count > 0;

    public string MoreText => string.Format(Loc["UninstallConfirmMore"], MoreRows.Count);

    public string Headline => Rows.Count == 1
        ? Loc["UninstallConfirmHeadlineOne"]
        : string.Format(Loc["UninstallConfirmManyHeadline"], Rows.Count);

    /// <summary>The sum of the rows whose size is known (a size of zero counts as unknown, like the list's empty size cell).</summary>
    public long KnownBytes => Rows.Where(row => row.SizeBytes is > 0).Sum(row => row.SizeBytes!.Value);

    /// <summary>How many rows have no known size: they are not part of <see cref="KnownBytes"/>.</summary>
    public int UnknownSizeCount => Rows.Count(row => row.SizeBytes is not > 0);

    /// <summary>"Frees about 1.2 GB", then " · 2 without a known size" when some sizes are missing; only the second part when none is known.</summary>
    public string SummaryText
    {
        get
        {
            var parts = new List<string>();
            if (KnownBytes > 0)
                parts.Add(string.Format(Loc["UninstallConfirmFrees"], ByteSize.Format(KnownBytes)));

            if (UnknownSizeCount > 0)
                parts.Add(string.Format(Loc["UninstallConfirmUnknownSize"], UnknownSizeCount));

            return string.Join(" · ", parts);
        }
    }

    public bool HasSummary => SummaryText.Length > 0;

    /// <summary>True when the run will make (or reuse) a restore point first: <see cref="Services.Uninstall.UninstallRestorePointPolicy.Wanted"/> said so.</summary>
    public bool HasRestorePoint { get; }

    public string RestorePointText => Loc["UninstallConfirmRestorePoint"];

    /// <summary>True when a program among the rows opens its own window instead of running silently.</summary>
    public bool HasOwnWindow => Rows.Any(row => row.ShowsMethodTag);

    public string OwnWindowText => Loc["UninstallConfirmOwnWindow"];

    /// <summary>The sentence to tick before the confirm button works, when a Risky row is among the rows; null otherwise.</summary>
    public string? AcknowledgeText { get; }

    public bool HasAcknowledge => AcknowledgeText is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanConfirm))]
    private bool acknowledged;

    public bool CanConfirm => !HasAcknowledge || Acknowledged;

    public string ConfirmText => Loc["UninstallButton"];

    public string CancelText => Loc["DialogCancel"];
}
