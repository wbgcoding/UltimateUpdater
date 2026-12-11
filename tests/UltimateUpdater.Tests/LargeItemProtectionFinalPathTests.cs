using System.Runtime.InteropServices;
using UltimateUpdater.Services.Cleanup.LargeItems;

namespace UltimateUpdater.Tests;

/// <summary>The protection rule judges the place an item really lies at, not only the path it was listed under.</summary>
[Trait("Layer", "Integration")]
public sealed class LargeItemProtectionFinalPathTests : IDisposable
{
    private const uint DefineRemoveDefinition = 0x2;

    private readonly string _folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "uu-protection-" + Guid.NewGuid().ToString("N"));

    public LargeItemProtectionFinalPathTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
            // a few bytes in a scratch folder
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool DefineDosDeviceW(uint flags, string deviceName, string? targetPath);

    [Fact]
    public void An_alias_of_the_profile_settings_is_protected_by_where_it_really_lies()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var planted = Path.Combine(local, "uu-protection-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(planted);
        File.WriteAllBytes(Path.Combine(planted, "big.bin"), new byte[16]);
        var device = FreeDriveLetter() + ":";
        Assert.True(DefineDosDeviceW(0, device, local), "subst could not be made");
        try
        {
            var alias = Path.Combine(device + "\\", Path.GetFileName(planted), "big.bin");
            Assert.True(File.Exists(alias));

            // The name alone passes the lexical rule: that is the gap the final path closes.
            Assert.False(LargeItemProtection.IsProtected(alias, isFolder: false, static path => path));
            Assert.True(LargeItemProtection.IsProtected(alias, isFolder: false));
            Assert.True(LargeItemProtection.IsProtected(Path.GetDirectoryName(alias)!, isFolder: true));
        }
        finally
        {
            DefineDosDeviceW(DefineRemoveDefinition, device, null);
            Directory.Delete(planted, recursive: true);
        }
    }

    [Fact]
    public void The_final_path_is_judged_when_it_differs_from_the_listed_one()
    {
        var listed = Path.Combine(_folder, "big.bin");
        File.WriteAllBytes(listed, new byte[16]);
        var inWindows = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "big.bin");

        Assert.False(LargeItemProtection.IsProtected(listed, isFolder: false, static path => path));
        Assert.True(LargeItemProtection.IsProtected(listed, isFolder: false, _ => inWindows));
        Assert.True(LargeItemProtection.IsProtected(listed, isFolder: false, static _ => null));
    }

    [Fact]
    public void A_plain_item_and_a_missing_one_are_judged_as_listed()
    {
        var present = Path.Combine(_folder, "big.bin");
        File.WriteAllBytes(present, new byte[16]);

        Assert.False(LargeItemProtection.IsProtected(present, isFolder: false));
        Assert.False(LargeItemProtection.IsProtected(Path.Combine(_folder, "gone.bin"), isFolder: false));
    }

    private static char FreeDriveLetter()
    {
        var used = DriveInfo.GetDrives().Select(d => char.ToUpperInvariant(d.Name[0])).ToHashSet();
        for (var letter = 'Y'; letter >= 'M'; letter--)
            if (!used.Contains(letter))
                return letter;

        throw new InvalidOperationException("no free drive letter");
    }
}
