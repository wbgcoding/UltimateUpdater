namespace UltimateUpdater.ViewModels.Cleanup;

/// <summary>The tooltip that explains why a size shown for an entry is not the length of its files: what it
/// takes up on the drive against the content it holds.</summary>
internal static class SizeExplanation
{
    /// <summary>Share of difference below which both figures read the same to a person.</summary>
    internal const double NoticeableShare = 0.05;

    /// <summary>The explanation, or null when the content length was not measured or the two figures differ
    /// by 5 % or less.</summary>
    internal static string? Text(long allocatedBytes, long logicalBytes)
    {
        if (logicalBytes <= 0 && allocatedBytes <= 0)
            return null;

        var larger = Math.Max(allocatedBytes, logicalBytes);
        if (logicalBytes <= 0 || Math.Abs(allocatedBytes - logicalBytes) <= larger * NoticeableShare)
            return null;

        return string.Format(
            LocalizationService.Instance["CleanupSizeTooltip"],
            ByteSize.Format(allocatedBytes), ByteSize.Format(logicalBytes));
    }
}
