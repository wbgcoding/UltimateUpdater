using UltimateUpdater.Services.Uninstall;

namespace UltimateUpdater.Tests;

/// <summary>The game marker rules: launcher keys and commands, launcher game folders, the Store game manifest, and the launchers' own entries that must not count.</summary>
public class GameDetectorTests
{
    private const string UninstallRoot = @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\";

    private static InstalledProgramEntry Program(
        string name = "Some Program", string key = "{D7FBF176-1111-2222-3333-444455556666}", string uninstall = "", string location = "") =>
        new() { Key = UninstallRoot + key, Name = name, UninstallString = uninstall, InstallLocation = location };

    private static InstalledProgramEntry Store(string location) => new()
    {
        Key = "appx:Microsoft.MSPhoenix_1.0.0.0_x64__8wekyb3d8bbwe",
        Kind = UninstallEntryKind.StoreApp,
        Name = "Age of Empires II",
        PackageFamilyName = "Microsoft.MSPhoenix_8wekyb3d8bbwe",
        InstallLocation = location,
    };

    private static bool IsGame(InstalledProgramEntry entry, Func<string, bool>? exists = null) => GameDetector.IsGame(entry, exists ?? (_ => false));

    [Theory]
    [InlineData("Steam App 1172470")]
    [InlineData("steam app 7")]
    public void A_steam_app_key_is_a_game(string key) => Assert.True(IsGame(Program(key: key)));

    [Fact]
    public void The_steam_client_key_is_no_game() => Assert.False(IsGame(Program(name: "Steam", key: "Steam")));

    [Fact]
    public void A_steam_uninstall_command_is_a_game() =>
        Assert.True(IsGame(Program(uninstall: @"""C:\Program Files (x86)\Steam\steam.exe"" steam://uninstall/1172470")));

    [Fact]
    public void An_epic_uninstall_command_is_a_game() =>
        Assert.True(IsGame(Program(uninstall: "com.epicgames.launcher://apps/Fortnite?action=uninstall")));

    [Theory]
    [InlineData(@"""C:\Program Files (x86)\Battle.net\Battle.net Launcher.exe"" --uid=wow --lang=enUS")]
    [InlineData(@"""C:\Program Files (x86)\Battle.net\Battle.net.exe"" --uid=prometheus")]
    public void A_battle_net_uninstall_command_with_a_game_uid_is_a_game(string command) => Assert.True(IsGame(Program(uninstall: command)));

    [Fact]
    public void The_battle_net_client_without_a_game_uid_is_no_game() =>
        Assert.False(IsGame(Program(name: "Battle.net", uninstall: @"""C:\ProgramData\Battle.net\Agent\Blizzard Uninstaller.exe"" --lang=enUS")));

    [Theory]
    [InlineData(@"D:\Steam\steamapps\common\Apex Legends")]
    [InlineData(@"D:\Epic Games\Fortnite")]
    [InlineData(@"C:\Program Files\Epic Games\Fortnite\")]
    [InlineData(@"C:\Program Files (x86)\GOG Galaxy\Games\Witcher 3")]
    [InlineData(@"C:\XboxGames\Halo")]
    [InlineData(@"D:\EA Games\Apex")]
    [InlineData(@"C:\Riot Games\VALORANT")]
    [InlineData(@"C:\Program Files (x86)\Ubisoft\Ubisoft Game Launcher\games\Far Cry 6")]
    [InlineData(@"d:\steam\STEAMAPPS\Common\Portal")]
    public void A_launchers_game_folder_makes_a_game(string location) => Assert.True(IsGame(Program(location: location)));

    [Fact]
    public void The_uninstallers_own_folder_counts_when_the_install_location_is_empty() =>
        Assert.True(IsGame(Program(uninstall: @"""D:\Epic Games\Fortnite\unins000.exe"" /SILENT")));

    [Fact]
    public void The_uninstallers_folder_is_read_from_an_unquoted_command() =>
        Assert.True(IsGame(Program(uninstall: @"D:\EA Games\Apex\Cleanup\uninstall.exe -silent")));

    [Theory]
    [InlineData(@"C:\Program Files (x86)\Epic Games\Launcher")]
    [InlineData(@"C:\Program Files (x86)\Epic Games\Launcher\Portal\Binaries")]
    [InlineData(@"C:\Program Files (x86)\Epic Games\Epic Online Services")]
    [InlineData(@"C:\Program Files\Epic Games")]
    [InlineData(@"C:\Riot Games\Riot Client")]
    [InlineData(@"C:\Program Files\Riot Vanguard")]
    [InlineData(@"C:\Riot Games\Riot Vanguard\Binaries")]
    [InlineData(@"D:\Steam\steamapps")]
    [InlineData(@"D:\Steam\steamapps\common")]
    [InlineData(@"C:\Program Files (x86)\Steam")]
    [InlineData(@"C:\XboxGames")]
    public void A_launcher_tool_or_a_bare_marker_folder_is_no_game(string location) => Assert.False(IsGame(Program(location: location)));

    [Fact]
    public void A_marker_inside_a_longer_folder_name_is_no_game() => Assert.False(IsGame(Program(location: @"D:\My Epic Games Backup\Fortnite")));

    [Fact]
    public void A_store_app_with_the_game_manifest_is_a_game()
    {
        var asked = new List<string>();
        var game = IsGame(Store(@"C:\Program Files\WindowsApps\Microsoft.MSPhoenix_1.0.0.0_x64__8wekyb3d8bbwe"), path =>
        {
            asked.Add(path);
            return true;
        });

        Assert.True(game);
        Assert.Equal([@"C:\Program Files\WindowsApps\Microsoft.MSPhoenix_1.0.0.0_x64__8wekyb3d8bbwe\MicrosoftGame.config"], asked);
    }

    // Samples measured on a PC with the Ubisoft, Riot and EA launchers.
    private const string UbisoftExe = @"""C:\Program Files (x86)\Ubisoft\Ubisoft Game Launcher\UbisoftConnect.exe""";
    private const string RiotExe = @"""C:\Riot Games\Riot Client\RiotClientServices.exe""";

    [Fact]
    public void A_ubisoft_game_outside_the_default_library_is_a_game() =>
        Assert.True(IsGame(Program(
            name: "Far Cry 5", key: "Uplay Install 5266", uninstall: UbisoftExe + " uplay://uninstall/5266", location: @"D:\Ubisoft\Far Cry 5")));

    [Fact]
    public void A_ubisoft_uninstall_command_alone_is_a_game() =>
        Assert.True(IsGame(Program(uninstall: UbisoftExe + " uplay://uninstall/720")));

    [Fact]
    public void The_ubisoft_connect_launcher_key_is_no_game() =>
        Assert.False(IsGame(Program(
            name: "Ubisoft Connect", key: "Uplay", uninstall: @"""C:\Program Files (x86)\Ubisoft\Ubisoft Game Launcher\Uninstall.exe""",
            location: @"C:\Program Files (x86)\Ubisoft\Ubisoft Game Launcher")));

    [Theory]
    [InlineData("Riot Game league_of_legends.live", "--uninstall-product=league_of_legends --uninstall-patchline=live")]
    [InlineData("Riot Game valorant.live", "--uninstall-product=valorant --uninstall-patchline=live")]
    public void A_riot_game_key_and_command_make_a_game(string key, string arguments)
    {
        Assert.True(IsGame(Program(key: key, uninstall: RiotExe + " " + arguments)));
        Assert.True(IsGame(Program(uninstall: RiotExe + " " + arguments)));
        Assert.True(IsGame(Program(key: key)));
    }

    [Theory]
    [InlineData("Riot Game Riot_Client.KeystoneEx")]
    [InlineData("riot game riot_client.live")]
    public void The_riot_client_is_no_game_even_outside_a_riot_games_folder(string key) =>
        Assert.False(IsGame(Program(
            name: "Riot Client", key: key, uninstall: RiotExe + " --uninstall-product=Riot_Client --uninstall-patchline=KeystoneEx", location: @"E:\Launchers\Riot")));

    [Fact]
    public void An_ea_game_cleanup_command_is_a_game() =>
        Assert.True(IsGame(Program(
            name: "Dragon Age: Origins", uninstall: @"""C:\Program Files (x86)\Common Files\EAInstaller\Dragon Age Origins\Cleanup.exe"" uninstall_game")));

    [Fact]
    public void An_ea_installer_command_without_the_game_argument_is_no_game() =>
        Assert.False(IsGame(Program(uninstall: @"""C:\Program Files (x86)\Common Files\EAInstaller\Dragon Age Origins\Cleanup.exe"" /silent")));

    [Theory]
    [InlineData("goggalaxy://openGameView/1207658930")]
    [InlineData("amazon-games://uninstall/amzn1.adg.product.0001")]
    public void A_gog_or_amazon_uninstall_command_is_a_game(string command) => Assert.True(IsGame(Program(uninstall: command)));

    [Fact]
    public void A_store_app_without_the_manifest_is_no_game() =>
        Assert.False(IsGame(Store(@"C:\Program Files\WindowsApps\Microsoft.WindowsCalculator_1.0.0.0_x64__8wekyb3d8bbwe"), _ => false));

    [Fact]
    public void A_manifest_file_check_that_throws_counts_as_no_game() =>
        Assert.False(IsGame(Store(@"C:\Program Files\WindowsApps\X"), _ => throw new UnauthorizedAccessException()));

    [Fact]
    public void A_classic_program_never_asks_for_the_manifest()
    {
        var asked = false;
        Assert.False(IsGame(Program(location: @"C:\Program Files\Acme"), _ =>
        {
            asked = true;
            return true;
        }));
        Assert.False(asked);
    }

    [Theory]
    [InlineData(UninstallEntryKind.Driver)]
    [InlineData(UninstallEntryKind.WindowsUpdate)]
    [InlineData(UninstallEntryKind.Package)]
    public void Only_programs_and_store_apps_can_be_games(UninstallEntryKind kind) =>
        Assert.False(IsGame(Program(key: "Steam App 1", location: @"D:\Steam\steamapps\common\X") with { Kind = kind }, _ => true));

    [Fact]
    public void An_ordinary_program_is_no_game() =>
        Assert.False(IsGame(Program(name: "7-Zip", location: @"C:\Program Files\7-Zip", uninstall: @"""C:\Program Files\7-Zip\Uninstall.exe""")));

    [Fact]
    public void Mark_sets_the_flag_in_one_pass_and_clears_a_stale_one()
    {
        var game = Program(name: "Apex", key: "Steam App 1");
        var plain = Program(name: "7-Zip");
        var stale = Program(name: "Old", location: @"C:\Program Files\Old") with { IsGame = true };

        var marked = GameDetector.Mark([game, plain, stale, Store(@"C:\x")], path => path.EndsWith("MicrosoftGame.config"));

        Assert.Equal([true, false, false, true], marked.Select(entry => entry.IsGame));
        Assert.Same(plain, marked[1]);
    }
}
