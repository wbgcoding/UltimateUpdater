using System.IO;
using UltimateUpdater.Models;

namespace UltimateUpdater.ViewModels.Main;

// What an install of a row runs, asked of the row's source for its hover text.
public partial class MainViewModel
{
    InstallDescription? IRowActions.DescribeInstall(UpdateItem item)
    {
        var source = _sources.FirstOrDefault(s => s.Id == item.SourceId);
        if (source is null)
            return null;

        try
        {
            return source.DescribeInstall(item) is { Length: > 0 } text ? new InstallDescription(text, source.DescribesCommand) : null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or KeyNotFoundException or IOException)
        {
            // The hover text is a courtesy: a source that cannot name its command just shows none.
            _logging.Info($"No install description for {item.SourceId}:{item.Id}: {ex.Message}");
            return null;
        }
    }
}
