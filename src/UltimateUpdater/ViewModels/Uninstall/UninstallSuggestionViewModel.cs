using UltimateUpdater.Services.Uninstall;

namespace UltimateUpdater.ViewModels.Uninstall;

/// <summary>One suggestion bound to the rows it concerns.</summary>
public sealed class UninstallSuggestionViewModel
{
    public UninstallSuggestionViewModel(UninstallSuggestion suggestion, IReadOnlyList<UninstallRowViewModel> rows)
    {
        Suggestion = suggestion;
        Rows = rows;
    }

    public UninstallSuggestion Suggestion { get; }

    /// <summary>The rows this line concerns, in the order of the suggestion (a duplicate has one per copy).</summary>
    public IReadOnlyList<UninstallRowViewModel> Rows { get; }

    public string Name => Suggestion.Name;

    /// <summary>A duplicate has two rows to compare, so its action shows them instead of ticking one.</summary>
    public bool IsShowAction => Suggestion.Kind == UninstallSuggestionKind.DuplicateInstall;
}
