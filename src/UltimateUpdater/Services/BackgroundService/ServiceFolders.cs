using System.IO;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Security;

namespace UltimateUpdater.Services.BackgroundService;

/// <summary>
/// The service's folders under <c>%ProgramData%\UltimateUpdater\service</c>. Every level is made by
/// <see cref="AdminOnlyDirectory"/> before anything is written below it, in order, parent first, because users can
/// create folders in ProgramData and could otherwise pre-create a level (or swap it for a junction) to steer what
/// SYSTEM writes. The ProgramData path comes from the known-folder API, never from an environment variable.
/// </summary>
internal sealed class ServiceFolders(string programDataRoot)
{
    internal const int MaxStateBytes = 64 * 1024;

    /// <summary>The real ProgramData, or the test root the staging tests already redirect.</summary>
    internal static ServiceFolders Default() =>
        new(DriverBackupStaging.ProgramDataRootOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));

    internal string AppRoot { get; } = Path.Combine(programDataRoot, "UltimateUpdater");
    internal string Root => Path.Combine(AppRoot, "service");
    internal string Logs => Path.Combine(Root, "logs");
    internal string Users => Path.Combine(Root, "users");
    internal string StatePath => Path.Combine(Root, "state.json");

    /// <summary>The levels down to <c>service</c>, parent first.</summary>
    internal IEnumerable<string> RootLevels => [AppRoot, Root];

    internal IEnumerable<string> LogLevels => [AppRoot, Root, Logs];

    internal IEnumerable<string> UserLevels => [AppRoot, Root, Users];

    internal bool EnsureRoot() => AdminOnlyDirectory.EnsureAll(RootLevels, usersCanRead: true);

    internal bool EnsureLogs() => AdminOnlyDirectory.EnsureAll(LogLevels, usersCanRead: true);

    internal bool EnsureUsers() => AdminOnlyDirectory.EnsureAll(UserLevels, usersCanRead: true);
}
