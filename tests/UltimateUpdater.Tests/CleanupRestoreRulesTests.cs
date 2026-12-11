using System.Text;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>What a registry restore may write: the exact hive prefix and the shape of every value type.</summary>
public sealed class CleanupRestoreRulesTests
{
    private const string Uninstall = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    [Theory]
    [InlineData(@"hklm\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\App")]
    [InlineData(@"Hklm\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\App")]
    [InlineData(@"hkcu\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\App")]
    public void A_hive_prefix_in_another_case_is_refused(string path)
    {
        Assert.NotNull(CleanupRestoreRules.KeyPathRefusal(path));
    }

    [Theory]
    [InlineData(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\App")]
    [InlineData(@"HKLM\Software\Microsoft\Windows\CurrentVersion\Uninstall\App")]
    [InlineData(@"HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\App")]
    public void The_exact_prefix_passes_with_the_rest_compared_case_insensitively(string path)
    {
        Assert.Null(CleanupRestoreRules.KeyPathRefusal(path));
    }

    private static RestoreValueDto Value(uint type, params byte[] data) => new() { Name = "v", Type = type, Data = data };

    [Theory]
    [InlineData(4u, new byte[] { 1, 0, 0 })]
    [InlineData(4u, new byte[] { 1, 0, 0, 0, 0 })]
    [InlineData(4u, new byte[0])]
    [InlineData(11u, new byte[] { 1, 0, 0, 0 })]
    [InlineData(11u, new byte[] { 1, 0, 0, 0, 0, 0, 0, 0, 0 })]
    [InlineData(1u, new byte[0])]
    [InlineData(1u, new byte[] { 0x41, 0x00 })]
    [InlineData(1u, new byte[] { 0x41, 0x00, 0x42 })]
    [InlineData(2u, new byte[] { 0x41, 0x00, 0x42, 0x00 })]
    [InlineData(7u, new byte[] { 0x41, 0x00, 0x00, 0x00, 0x42, 0x00 })]
    [InlineData(7u, new byte[] { 0x41, 0x00, 0x42, 0x00, 0x00, 0x00 })]
    [InlineData(7u, new byte[] { 0x41 })]
    public void A_value_without_the_shape_of_its_type_is_refused(uint type, byte[] data)
    {
        Assert.NotNull(CleanupRestoreRules.ValueRefusal(Value(type, data)));
    }

    [Theory]
    [InlineData(4u, new byte[] { 1, 0, 0, 0 })]
    [InlineData(11u, new byte[] { 1, 0, 0, 0, 0, 0, 0, 0 })]
    [InlineData(1u, new byte[] { 0x00, 0x00 })]
    [InlineData(1u, new byte[] { 0x41, 0x00, 0x00, 0x00 })]
    [InlineData(2u, new byte[] { 0x25, 0x00, 0x41, 0x00, 0x00, 0x00 })]
    [InlineData(7u, new byte[] { 0x00, 0x00 })]
    [InlineData(7u, new byte[] { 0x41, 0x00, 0x00, 0x00, 0x00, 0x00 })]
    [InlineData(7u, new byte[] { 0x41, 0x00, 0x00, 0x00, 0x42, 0x00, 0x00, 0x00, 0x00, 0x00 })]
    [InlineData(3u, new byte[] { 1, 2, 3 })]
    [InlineData(3u, new byte[0])]
    public void A_value_with_the_shape_of_its_type_passes(uint type, byte[] data)
    {
        Assert.Null(CleanupRestoreRules.ValueRefusal(Value(type, data)));
    }

    [Fact]
    public void A_text_value_the_parser_builds_has_the_shape()
    {
        var bytes = Encoding.Unicode.GetBytes("Name\0");
        Assert.Null(CleanupRestoreRules.ValueRefusal(Value(1, bytes)));
        Assert.Null(CleanupRestoreRules.KeyPathRefusal($@"{Uninstall}\App"));
    }

    [Theory]
    [InlineData(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\App", @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\App")]
    [InlineData(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\App\Sub\Deeper", @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\App")]
    [InlineData(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\App\Sub", @"HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\App")]
    [InlineData(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Run\App", null)]
    [InlineData(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", null)]
    public void The_entry_of_a_key_is_the_key_directly_below_the_uninstall_root(string path, string? entry)
    {
        Assert.Equal(entry, CleanupRestoreRules.EntryOf(path));
    }
}
