using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Uninstall;

namespace UltimateUpdater.Tests;

/// <summary>Rule 3a: a game is Safe with its own reason, except where the entry is a launcher or anti-cheat service; the Microsoft rule still holds for a non-game.</summary>
public class UninstallRiskGameTests
{
    private const string WindowsDir = @"C:\Windows";

    private static UninstallRiskInput AgeOfEmpires(bool isGame) => new()
    {
        Kind = UninstallEntryKind.StoreApp,
        DisplayName = "Age of Empires II: Definitive Edition",
        PackageFamilyName = "Microsoft.MSPhoenix_8wekyb3d8bbwe",
        Publisher = "CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US",
        Scope = UninstallScope.User,
        Method = UninstallMethod.StoreApp,
        WindowsDirectory = WindowsDir,
        IsGame = isGame,
    };

    private static UninstallRiskInput Program(string name, string publisher, bool isGame) => new()
    {
        Kind = UninstallEntryKind.Program,
        DisplayName = name,
        Publisher = publisher,
        Scope = UninstallScope.Machine,
        Method = UninstallMethod.QuietString,
        WindowsDirectory = WindowsDir,
        IsGame = isGame,
    };

    [Fact]
    public void A_microsoft_store_game_is_safe_with_the_game_reason()
    {
        var risk = UninstallRiskClassifier.Classify(AgeOfEmpires(isGame: true));

        Assert.Equal(CleanupRiskLevel.Safe, risk.Level);
        Assert.Equal(UninstallRiskReason.Game, risk.Reason);
        Assert.True(risk.Selectable);
        Assert.Equal("UninstallRiskGame", risk.ReasonKey);
    }

    [Fact]
    public void The_same_store_app_without_the_game_flag_stays_risky_as_microsoft()
    {
        var risk = UninstallRiskClassifier.Classify(AgeOfEmpires(isGame: false));

        Assert.Equal(CleanupRiskLevel.Risky, risk.Level);
        Assert.Equal(UninstallRiskReason.Microsoft, risk.Reason);
    }

    [Fact]
    public void A_classic_game_is_safe()
    {
        var risk = UninstallRiskClassifier.Classify(Program("Apex Legends", "Electronic Arts", isGame: true));

        Assert.Equal(CleanupRiskLevel.Safe, risk.Level);
        Assert.Equal(UninstallRiskReason.Game, risk.Reason);
    }

    [Theory]
    [InlineData("Epic Online Services", "Epic Games, Inc.")]
    [InlineData("Epic Games Launcher", "Epic Games, Inc.")]
    [InlineData("Riot Vanguard", "Riot Games, Inc.")]
    [InlineData("Easy Anti-Cheat", "Epic Games, Inc.")]
    [InlineData("BattlEye Service", "BattlEye Innovations")]
    public void A_launcher_or_anti_cheat_keeps_its_game_platform_rule_even_when_flagged(string name, string publisher)
    {
        var risk = UninstallRiskClassifier.Classify(Program(name, publisher, isGame: true));

        Assert.Equal(CleanupRiskLevel.Considered, risk.Level);
        Assert.Equal(UninstallRiskReason.GamePlatform, risk.Reason);
    }

    [Fact]
    public void A_refused_game_is_still_safe_but_cannot_be_ticked()
    {
        var risk = UninstallRiskClassifier.Classify(Program("Apex Legends", "Electronic Arts", isGame: true) with { Method = UninstallMethod.Refused });

        Assert.Equal(UninstallRiskReason.Game, risk.Reason);
        Assert.False(risk.Selectable);
    }

    [Fact]
    public void A_driver_or_update_is_never_lowered_by_the_flag()
    {
        var driver = UninstallRiskClassifier.Classify(new UninstallRiskInput { Kind = UninstallEntryKind.Driver, DisplayName = "Foo", IsGame = true });
        var update = UninstallRiskClassifier.Classify(new UninstallRiskInput { Kind = UninstallEntryKind.WindowsUpdate, DisplayName = "KB1", IsGame = true });

        Assert.Equal(UninstallRiskReason.Driver, driver.Reason);
        Assert.Equal(UninstallRiskReason.Update, update.Reason);
    }

    [Fact]
    public void The_entry_flag_reaches_the_rating_through_the_backend()
    {
        var listing = Assert.Single(UninstallerBackend.Rate(
            [new InstalledProgramEntry
            {
                Key = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Steam App 1",
                Name = "Apex Legends",
                Publisher = "Respawn",
                UninstallString = @"""C:\Program Files (x86)\Steam\steam.exe"" steam://uninstall/1",
                IsGame = true,
            }],
            new NoFilesProbe(),
            WindowsDir));

        Assert.Equal(UninstallRiskReason.Game, listing.Risk.Reason);
    }

    private sealed class NoFilesProbe : IUninstallFileProbe
    {
        public bool FileExists(string path) => false;

        public byte[]? ReadHead(string path, int count) => null;

        public bool IsTrustedForElevation(string path) => false;
    }
}
