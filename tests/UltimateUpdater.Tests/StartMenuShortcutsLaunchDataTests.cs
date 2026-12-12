using System.IO;
using System.Runtime.InteropServices;
using UltimateUpdater.Services.Platform;

namespace UltimateUpdater.Tests;

/// <summary>
/// What a rewritten shortcut keeps of the old link's launch data. Real shell links, real COM; the files live in a
/// temporary folder and nothing is started.
/// </summary>
[Trait("Layer", "Integration")]
public sealed class StartMenuShortcutsLaunchDataTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "uu-link-" + Guid.NewGuid().ToString("N"));
    private readonly string _target;

    public StartMenuShortcutsLaunchDataTests()
    {
        Directory.CreateDirectory(_folder);
        _target = Path.Combine(Environment.SystemDirectory, "notepad.exe");
    }

    public void Dispose()
    {
        try { Directory.Delete(_folder, true); } catch (IOException) { }
    }

    private string NewLink(uint extraFlags, bool expSzBlock)
    {
        var path = Path.Combine(_folder, "item.lnk");
        StartMenuShortcuts.WriteLink(path, _target, "--min", keepExisting: false);

        object? shell = null;
        try
        {
            shell = new StartMenuShortcuts.ShellLink();
            ((StartMenuShortcuts.IPersistFile)shell).Load(path, 0);
            var data = (StartMenuShortcuts.IShellLinkDataList)shell;

            if (expSzBlock)
            {
                // EXP_SZ_LINK: size, signature, 260 ANSI characters, 260 wide characters.
                var block = Marshal.AllocHGlobal(788);
                try
                {
                    for (var i = 0; i < 788; i++)
                        Marshal.WriteByte(block, i, 0);

                    Marshal.WriteInt32(block, 0, 788);
                    Marshal.WriteInt32(block, 4, unchecked((int)StartMenuShortcuts.ExpSzLinkSignature));
                    Marshal.Copy("%windir%\\evil.exe".ToCharArray().Select(c => (byte)c).ToArray(), 0, block + 8, 17);
                    Assert.Equal(0, data.AddDataBlock(block));
                }
                finally
                {
                    Marshal.FreeHGlobal(block);
                }
            }

            if (extraFlags != 0)
            {
                Assert.Equal(0, data.GetFlags(out var flags));
                Assert.Equal(0, data.SetFlags(flags | extraFlags));
            }

            ((StartMenuShortcuts.IPersistFile)shell).Save(path, true);
        }
        finally
        {
            if (shell is not null)
                Marshal.ReleaseComObject(shell);
        }

        return path;
    }

    private static uint FlagsOf(string path)
    {
        object? shell = null;
        try
        {
            shell = new StartMenuShortcuts.ShellLink();
            ((StartMenuShortcuts.IPersistFile)shell).Load(path, 0);
            Assert.Equal(0, ((StartMenuShortcuts.IShellLinkDataList)shell).GetFlags(out var flags));
            return flags;
        }
        finally
        {
            if (shell is not null)
                Marshal.ReleaseComObject(shell);
        }
    }

    [Fact]
    public void A_link_that_runs_as_administrator_loses_the_flag_when_asked_to()
    {
        var path = NewLink(StartMenuShortcuts.FlagRunAsUser, expSzBlock: false);
        Assert.NotEqual(0u, FlagsOf(path) & StartMenuShortcuts.FlagRunAsUser);

        StartMenuShortcuts.WriteLink(path, _target, "--tray", keepExisting: true, dropRunAs: true);

        Assert.Equal(0u, FlagsOf(path) & StartMenuShortcuts.FlagRunAsUser);
        Assert.Equal("--tray", StartMenuShortcuts.ReadCommand(path)?.Arguments);
    }

    /// <summary>A link with the compatibility shim layer a RUNASADMIN request travels in: the flag and its data block.</summary>
    private string NewShimLink()
    {
        var path = NewLink(0, expSzBlock: false);

        object? shell = null;
        try
        {
            shell = new StartMenuShortcuts.ShellLink();
            ((StartMenuShortcuts.IPersistFile)shell).Load(path, 0);
            var data = (StartMenuShortcuts.IShellLinkDataList)shell;

            // the 136-byte layout the shell keeps: size, signature, then the layer name as wide characters
            var block = Marshal.AllocHGlobal(136);
            try
            {
                for (var i = 0; i < 136; i++)
                    Marshal.WriteByte(block, i, 0);

                Marshal.WriteInt32(block, 0, 136);
                Marshal.WriteInt32(block, 4, unchecked((int)StartMenuShortcuts.ShimSignature));
                var name = System.Text.Encoding.Unicode.GetBytes("RUNASADMIN");
                Marshal.Copy(name, 0, block + 8, name.Length);
                Assert.Equal(0, data.AddDataBlock(block));
            }
            finally
            {
                Marshal.FreeHGlobal(block);
            }

            Assert.Equal(0, data.GetFlags(out var flags));
            Assert.Equal(0, data.SetFlags(flags | StartMenuShortcuts.FlagRunWithShimLayer));
            ((StartMenuShortcuts.IPersistFile)shell).Save(path, true);
        }
        finally
        {
            if (shell is not null)
                Marshal.ReleaseComObject(shell);
        }

        return path;
    }

    private static bool HasShimBlock(string path)
    {
        object? shell = null;
        try
        {
            shell = new StartMenuShortcuts.ShellLink();
            ((StartMenuShortcuts.IPersistFile)shell).Load(path, 0);
            var found = ((StartMenuShortcuts.IShellLinkDataList)shell).CopyDataBlock(StartMenuShortcuts.ShimSignature, out _) == 0;

            return found;
        }
        finally
        {
            if (shell is not null)
                Marshal.ReleaseComObject(shell);
        }
    }

    [Fact]
    public void A_link_that_asks_for_administrator_through_a_shim_layer_loses_it_when_asked_to()
    {
        var path = NewShimLink();
        Assert.NotEqual(0u, FlagsOf(path) & StartMenuShortcuts.FlagRunWithShimLayer);
        Assert.True(HasShimBlock(path));

        StartMenuShortcuts.WriteLink(path, _target, "--tray", keepExisting: true, dropRunAs: true);

        Assert.Equal(0u, FlagsOf(path) & (StartMenuShortcuts.FlagRunWithShimLayer | StartMenuShortcuts.FlagRunAsUser));
        Assert.False(HasShimBlock(path));
        Assert.Equal("--tray", StartMenuShortcuts.ReadCommand(path)?.Arguments);
    }

    [Fact]
    public void A_link_of_a_users_own_folder_keeps_its_shim_layer()
    {
        var path = NewShimLink();

        StartMenuShortcuts.WriteLink(path, _target, "--tray", keepExisting: true);

        Assert.NotEqual(0u, FlagsOf(path) & StartMenuShortcuts.FlagRunWithShimLayer);
        Assert.True(HasShimBlock(path));
    }

    [Fact]
    public void A_link_of_a_users_own_folder_keeps_its_run_as_administrator_flag()
    {
        var path = NewLink(StartMenuShortcuts.FlagRunAsUser, expSzBlock: false);

        StartMenuShortcuts.WriteLink(path, _target, "--tray", keepExisting: true);

        Assert.NotEqual(0u, FlagsOf(path) & StartMenuShortcuts.FlagRunAsUser);
    }

    [Fact]
    public void An_environment_variable_target_of_the_old_link_does_not_survive_a_rewrite()
    {
        var path = NewLink(StartMenuShortcuts.FlagHasExpSz, expSzBlock: true);
        Assert.NotEqual(0u, FlagsOf(path) & StartMenuShortcuts.FlagHasExpSz);

        StartMenuShortcuts.WriteLink(path, _target, "--tray", keepExisting: true);

        Assert.Equal(0u, FlagsOf(path) & StartMenuShortcuts.FlagHasExpSz);
    }
}
