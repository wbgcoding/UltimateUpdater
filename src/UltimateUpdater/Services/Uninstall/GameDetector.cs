using System.IO;

namespace UltimateUpdater.Services.Uninstall;

/// <summary>
/// Tells a game from other software by what the launchers leave behind, never by the name: a Steam uninstall key or
/// command, an Epic, Battle.net, Ubisoft, Riot, EA, GOG or Amazon launcher key or uninstall command, a launcher's game
/// folder, or the manifest of a Microsoft Store game. The launchers themselves stay programs. Reading only: nothing here removes or runs anything. The Windows game-config store is not used, it lists
/// ordinary tools that once ran fullscreen.
/// </summary>
public static class GameDetector
{
    private const string SteamKeyPrefix = "Steam App ";
    private const string SteamUninstallUri = "steam://uninstall/";
    private const string EpicUninstallUri = "com.epicgames.launcher://";
    private const string StoreGameManifest = "MicrosoftGame.config";
    private const string UbisoftKeyPrefix = "Uplay Install ";
    private const string UbisoftUninstallUri = "uplay://uninstall/";
    private const string RiotKeyPrefix = "Riot Game ";
    private const string RiotClientProduct = "Riot_Client";
    private const string RiotServices = "RiotClientServices.exe";
    private const string RiotProductArgument = "--uninstall-product=";
    private const string EaInstallerFolder = @"\EAInstaller\";
    private const string EaUninstallArgument = " uninstall_game";
    private const string GogUri = "goggalaxy://";
    private const string AmazonUninstallUri = "amazon-games://uninstall";

    private static readonly string[] BattleNetCommands = ["Battle.net Launcher.exe\" --uid=", "Battle.net.exe\" --uid="];

    /// <summary>Folder sequences a launcher installs its games below; the game's own folder is the segment after them.</summary>
    private static readonly string[][] GameFolderMarkers =
    [
        ["steamapps", "common"],
        ["Epic Games"],
        ["GOG Galaxy", "Games"],
        ["XboxGames"],
        ["EA Games"],
        ["Riot Games"],
        ["Ubisoft Game Launcher", "games"],
    ];

    /// <summary>Folders that sit next to the games but are the launcher's own tools, not a game.</summary>
    private static readonly string[] NotAGameFolder = ["Launcher", "Epic Online Services", "Riot Client"];

    private const string RiotVanguardFolder = "Riot Vanguard";

    /// <summary>
    /// True when the entry is a game. <paramref name="fileExists"/> answers whether a file is there (the Store manifest
    /// check); one that throws counts as not there.
    /// </summary>
    public static bool IsGame(InstalledProgramEntry entry, Func<string, bool> fileExists)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(fileExists);

        if (entry.Kind is not (UninstallEntryKind.Program or UninstallEntryKind.StoreApp))
            return false;

        return HasLauncherKey(entry) || HasLauncherCommand(entry) || InGameFolder(entry) || HasStoreGameManifest(entry, fileExists);
    }

    /// <summary>The entries with <see cref="InstalledProgramEntry.IsGame"/> set where it applies (one pass over the merged list);
    /// the others come back as they are.</summary>
    public static IReadOnlyList<InstalledProgramEntry> Mark(IReadOnlyList<InstalledProgramEntry> entries, Func<string, bool> fileExists)
    {
        ArgumentNullException.ThrowIfNull(entries);

        var result = new List<InstalledProgramEntry>(entries.Count);
        foreach (var entry in entries)
        {
            var game = IsGame(entry, fileExists);
            result.Add(game == entry.IsGame ? entry : entry with { IsGame = game });
        }

        return result;
    }

    private static bool HasLauncherKey(InstalledProgramEntry entry)
    {
        if (entry.Kind != UninstallEntryKind.Program)
            return false;

        var leaf = UninstallEntryOrigin.KeyLeaf(entry.Key);
        if (leaf.StartsWith(SteamKeyPrefix, StringComparison.OrdinalIgnoreCase)
            || leaf.StartsWith(UbisoftKeyPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // "Riot Game <product>.<patchline>": the Riot client itself is one of these keys, but no game.
        return leaf.StartsWith(RiotKeyPrefix, StringComparison.OrdinalIgnoreCase)
               && !IsRiotClient(leaf[RiotKeyPrefix.Length..].Split('.')[0]);
    }

    private static bool IsRiotClient(string product) =>
        string.Equals(product.Trim(), RiotClientProduct, StringComparison.OrdinalIgnoreCase);

    /// <summary>True for the Riot uninstall command of a game: "--uninstall-product=" of anything but the Riot client.</summary>
    private static bool IsRiotGameCommand(string command)
    {
        if (!command.Contains(RiotServices, StringComparison.OrdinalIgnoreCase))
            return false;

        var at = command.IndexOf(RiotProductArgument, StringComparison.OrdinalIgnoreCase);
        if (at < 0)
            return false;

        var rest = command[(at + RiotProductArgument.Length)..];
        var end = rest.IndexOfAny([' ', '"', '\t']);
        var product = end < 0 ? rest : rest[..end];
        return product.Length > 0 && !IsRiotClient(product);
    }

    private static bool HasLauncherCommand(InstalledProgramEntry entry)
    {
        var command = entry.UninstallString;
        if (string.IsNullOrEmpty(command))
            return false;

        return command.Contains(SteamUninstallUri, StringComparison.OrdinalIgnoreCase)
               || command.Contains(EpicUninstallUri, StringComparison.OrdinalIgnoreCase)
               || command.Contains(UbisoftUninstallUri, StringComparison.OrdinalIgnoreCase)
               || command.Contains(GogUri, StringComparison.OrdinalIgnoreCase)
               || command.Contains(AmazonUninstallUri, StringComparison.OrdinalIgnoreCase)
               || (command.Contains(EaInstallerFolder, StringComparison.OrdinalIgnoreCase)
                   && command.Contains(EaUninstallArgument, StringComparison.OrdinalIgnoreCase))
               || IsRiotGameCommand(command)
               || BattleNetCommands.Any(marker => command.Contains(marker, StringComparison.OrdinalIgnoreCase));
    }

    private static bool InGameFolder(InstalledProgramEntry entry) =>
        IsGameFolder(entry.InstallLocation) || IsGameFolder(UninstallerFolder(entry.UninstallString));

    private static bool HasStoreGameManifest(InstalledProgramEntry entry, Func<string, bool> fileExists)
    {
        if (entry.Kind != UninstallEntryKind.StoreApp || string.IsNullOrWhiteSpace(entry.InstallLocation))
            return false;

        try
        {
            return fileExists(Path.Combine(entry.InstallLocation, StoreGameManifest));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>True when the path has a launcher's games folder as parts of its own and a further folder behind it
    /// (the game itself), and that folder is not one of the launcher's tools.</summary>
    private static bool IsGameFolder(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        var parts = path.Trim().Trim('"').Replace('/', '\\').Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Any(part => part.Contains(RiotVanguardFolder, StringComparison.OrdinalIgnoreCase)))
            return false;

        foreach (var marker in GameFolderMarkers)
        {
            for (var start = 0; start + marker.Length < parts.Length; start++)
            {
                if (!Matches(parts, start, marker))
                    continue;

                var game = parts[start + marker.Length];
                if (!NotAGameFolder.Contains(game, StringComparer.OrdinalIgnoreCase))
                    return true;
            }
        }

        return false;
    }

    private static bool Matches(string[] parts, int start, string[] marker)
    {
        for (var i = 0; i < marker.Length; i++)
        {
            if (!string.Equals(parts[start + i], marker[i], StringComparison.OrdinalIgnoreCase))
                return false;
        }

        return true;
    }

    /// <summary>The folder of the program the uninstall string starts: the quoted path, else the text up to the first ".exe".</summary>
    private static string? UninstallerFolder(string uninstallString)
    {
        var text = uninstallString?.Trim();
        if (string.IsNullOrEmpty(text))
            return null;

        string program;
        if (text[0] == '"')
        {
            var close = text.IndexOf('"', 1);
            if (close < 0)
                return null;

            program = text[1..close];
        }
        else
        {
            var exe = text.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (exe < 0)
                return null;

            program = text[..(exe + 4)];
        }

        var cut = program.LastIndexOfAny(['\\', '/']);
        return cut > 0 ? program[..cut] : null;
    }
}
