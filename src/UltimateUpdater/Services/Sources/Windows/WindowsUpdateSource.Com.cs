using System.Runtime.InteropServices;
using UltimateUpdater.Services.Platform;
using static UltimateUpdater.Services.Platform.ComLateBound;

namespace UltimateUpdater.Services.Sources.Windows;

public sealed partial class WindowsUpdateSource
{
    /// <summary>MoreInfoUrls is a COM string collection; own try/catch so a malformed/empty collection
    /// only loses the changelog link, not the whole row (same reasoning as GetCategories below). Passed
    /// through <see cref="UrlSafety.SafeHttpUrl"/>; a WSUS server is a configurable update source, not
    /// something this app controls.</summary>
    private static string? ReadFirstMoreInfoUrl(object update, ComScope com)
    {
        try
        {
            var urls = com.Track(GetProperty(update, "MoreInfoUrls"));
            var count = Convert.ToInt32(GetProperty(urls, "Count") ?? 0);
            var url = count > 0 ? InvokeGetItem(urls, 0) as string : null;

            return UrlSafety.SafeHttpUrl(url);
        }
        catch (COMException)
        {
            return null;
        }
    }

    private static (HashSet<string> Ids, List<string> Names, bool ReadSuccessfully) GetCategories(object update, ComScope com)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new List<string>();
        try
        {
            var categories = com.Track(GetProperty(update, "Categories"));
            var count = Convert.ToInt32(GetProperty(categories, "Count") ?? 0);
            for (var i = 0; i < count; i++)
            {
                var category = com.Track(InvokeGetItem(categories, i));
                if (GetProperty(category, "CategoryID") is string categoryId)
                    ids.Add(categoryId.Trim('{', '}'));
                if (GetProperty(category, "Name") is string categoryName)
                    names.Add(categoryName);
            }

            return (ids, names, true);
        }
        catch (COMException)
        {
            return (ids, names, false);
        }
    }

    /// <summary>MaxDownloadSize is a COM decimal; a missing or unreadable value simply means "unknown".</summary>
    private static long? ReadDownloadSize(object update)
    {
        try
        {
            return GetProperty(update, "MaxDownloadSize") is { } size and not 0 ? Convert.ToInt64(size) : null;
        }
        catch (Exception ex) when (ex is COMException or OverflowException or InvalidCastException or FormatException)
        {
            return null;
        }
    }

    /// <summary>Whether WUA classifies this update as a driver (IWindowsDriverUpdate); an unreadable
    /// Type means "not a driver update" rather than aborting the whole row.</summary>
    private static bool IsDriverUpdate(object update)
    {
        try
        {
            return GetProperty(update, "Type") is { } typeValue && Convert.ToInt32(typeValue) == DriverUpdateType;
        }
        catch (Exception ex) when (ex is COMException or OverflowException or InvalidCastException or FormatException)
        {
            return false;
        }
    }

    /// <summary>DriverManufacturer only exists on a driver update; call only after <see cref="IsDriverUpdate"/>
    /// confirms that, same pattern as the other optional COM reads above.</summary>
    private static string? ReadDriverManufacturer(object update)
    {
        try
        {
            return GetProperty(update, "DriverManufacturer") as string;
        }
        catch (COMException)
        {
            return null;
        }
    }

    /// <summary>When the update was last changed in the catalogue; the closest thing to a publish date.</summary>
    private static DateTimeOffset? ReadDeploymentTime(object update)
    {
        try
        {
            return GetProperty(update, "LastDeploymentChangeTime") is DateTime time
                ? new DateTimeOffset(DateTime.SpecifyKind(time, DateTimeKind.Utc))
                : null;
        }
        catch (COMException)
        {
            return null;
        }
    }

}
