using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>The restore parser reads a registry backup line by line; a value that was cut off must never be restored as if it were whole.</summary>
public class RegistryRestoreParserTests
{
    private const string Header = "Windows Registry Editor Version 5.00";

    private const string Key = @"[HKEY_CURRENT_USER\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Mine]";

    [Fact]
    public void A_complete_value_with_a_hex_continuation_keeps_its_key()
    {
        var result = RegistryRestoreParser.Parse([Header, "", Key, "\"Blob\"=hex:61,00,\\", "  62,00", ""]);

        Assert.NotNull(result);
        Assert.Equal(0, result.Dropped);
        var key = Assert.Single(result.Keys);
        Assert.Equal(@"HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Mine", key.KeyPath);
    }

    [Fact]
    public void A_hex_continuation_still_open_at_the_end_of_the_file_drops_its_key()
    {
        // The last line asks for another line that never comes: the file was cut off inside the value.
        var result = RegistryRestoreParser.Parse([Header, "", Key, "\"Name\"=\"x\"", "\"Blob\"=hex:61,00,\\", "  62,00,\\"]);

        Assert.NotNull(result);
        Assert.Empty(result.Keys);
        Assert.Equal(1, result.Dropped);
    }

    [Fact]
    public void A_cut_off_value_costs_only_its_own_key()
    {
        var other = @"[HKEY_CURRENT_USER\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Other]";
        var result = RegistryRestoreParser.Parse([Header, "", other, "\"DisplayName\"=\"Other\"", "", Key, "\"Blob\"=hex:61,00,\\"]);

        Assert.NotNull(result);
        var good = Assert.Single(result.Keys);
        Assert.EndsWith(@"\Other", good.KeyPath);
        Assert.Equal(1, result.Dropped);
    }
}
