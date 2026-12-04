using System.Runtime.InteropServices;
using System.Diagnostics;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;

namespace UltimateUpdater.Tests;

/// <summary>
/// The location rule for an elevated launch: a signed host in a folder a user can write is code execution
/// as admin, so the file, its own directory and every ancestor must only be changeable by administrators,
/// SYSTEM or TrustedInstaller.
/// </summary>
public class ElevatedPathTrustTests
{
    private static readonly SecurityIdentifier Admins = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier SystemSid = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier Installer =
        new("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464");
    private static readonly SecurityIdentifier Users = new(WellKnownSidType.BuiltinUsersSid, null);
    private static readonly SecurityIdentifier Authenticated = new(WellKnownSidType.AuthenticatedUserSid, null);
    private static readonly SecurityIdentifier Everyone = new(WellKnownSidType.WorldSid, null);
    private static readonly SecurityIdentifier Interactive = new(WellKnownSidType.InteractiveSid, null);
    private static readonly SecurityIdentifier CreatorOwner = new(WellKnownSidType.CreatorOwnerSid, null);
    private static readonly SecurityIdentifier CurrentUser = WindowsIdentity.GetCurrent().User!;

    private static DirectorySecurity Dir(SecurityIdentifier owner, params (SecurityIdentifier Sid, FileSystemRights Rights)[] allows)
        => Dir(owner, inheritOnly: false, allows);

    private static DirectorySecurity Dir(
        SecurityIdentifier? owner, bool inheritOnly, params (SecurityIdentifier Sid, FileSystemRights Rights)[] allows)
    {
        var security = new DirectorySecurity();
        if (owner is not null)
            security.SetOwner(owner);

        foreach (var (sid, rights) in allows)
        {
            security.AddAccessRule(inheritOnly
                ? new FileSystemAccessRule(sid, rights, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                    PropagationFlags.InheritOnly, AccessControlType.Allow)
                : new FileSystemAccessRule(sid, rights, InheritanceFlags.None, PropagationFlags.None, AccessControlType.Allow));
        }

        return security;
    }

    private static FileSecurity Fil(SecurityIdentifier? owner, params (SecurityIdentifier Sid, FileSystemRights Rights)[] allows)
    {
        var security = new FileSecurity();
        if (owner is not null)
            security.SetOwner(owner);

        foreach (var (sid, rights) in allows)
            security.AddAccessRule(new FileSystemAccessRule(sid, rights, AccessControlType.Allow));

        return security;
    }

    private static readonly (SecurityIdentifier, FileSystemRights)[] StockTrusted =
    [
        (Installer, FileSystemRights.FullControl),
        (SystemSid, FileSystemRights.FullControl),
        (Admins, FileSystemRights.FullControl),
        (Users, FileSystemRights.ReadAndExecute),
    ];

    public static TheoryData<string> UntrustedPrincipals => new() { "Users", "Authenticated", "Everyone", "Interactive", "CurrentUser" };

    private static SecurityIdentifier Principal(string name) => name switch
    {
        "Users" => Users,
        "Authenticated" => Authenticated,
        "Everyone" => Everyone,
        "Interactive" => Interactive,
        _ => CurrentUser,
    };

    [Fact]
    public void A_stock_admin_owned_directory_is_accepted_in_all_three_roles()
    {
        Assert.True(ElevatedPathTrust.IsSafeOwnDirectory(Dir(Installer, StockTrusted)));
        Assert.True(ElevatedPathTrust.IsSafeAncestor(Dir(Installer, StockTrusted)));
        Assert.True(ElevatedPathTrust.IsSafeFile(Fil(Installer, StockTrusted)));
    }

    [Theory]
    [MemberData(nameof(UntrustedPrincipals))]
    public void Rule_a_refuses_an_untrusted_principal_with_modify_on_the_files_own_directory(string who) =>
        Assert.False(ElevatedPathTrust.IsSafeOwnDirectory(
            Dir(Admins, (Admins, FileSystemRights.FullControl), (Principal(who), FileSystemRights.Modify))));

    [Theory]
    [InlineData(FileSystemRights.WriteData)]
    [InlineData(FileSystemRights.AppendData)]
    [InlineData(FileSystemRights.DeleteSubdirectoriesAndFiles)]
    [InlineData(FileSystemRights.ChangePermissions)]
    [InlineData(FileSystemRights.TakeOwnership)]
    [InlineData(FileSystemRights.Delete)]
    public void Rule_a_refuses_each_single_dangerous_right_on_the_own_directory(FileSystemRights right) =>
        Assert.False(ElevatedPathTrust.IsSafeOwnDirectory(
            Dir(Admins, (Admins, FileSystemRights.FullControl), (Users, FileSystemRights.ReadAndExecute | right))));

    [Theory]
    [InlineData("GW")]
    [InlineData("GA")]
    public void Rule_a_refuses_a_raw_generic_bit_the_rights_enum_has_no_name_for(string generic)
    {
        // Straight from SDDL, because the rule constructor refuses to build such a mask itself.
        var security = new DirectorySecurity();
        security.SetSecurityDescriptorSddlForm($"O:BAG:SYD:(A;;FA;;;BA)(A;;{generic};;;BU)");

        Assert.False(ElevatedPathTrust.IsSafeOwnDirectory(security));
    }

    [Fact]
    public void Rule_a_counts_an_inherit_only_entry_on_the_own_directory_because_it_is_the_right_on_every_sibling()
    {
        // "Users: Modify (OI)(IO)" is what every existing DLL next to the host effectively grants.
        Assert.False(ElevatedPathTrust.IsSafeOwnDirectory(
            Dir(Installer, inheritOnly: true, (Authenticated, FileSystemRights.Modify))));
    }

    [Theory]
    [InlineData(InheritanceFlags.ObjectInherit)]
    [InlineData(InheritanceFlags.ContainerInherit)]
    public void Rule_a_counts_an_inherit_only_entry_that_reaches_files_or_subfolders(InheritanceFlags inherit)
    {
        var security = Dir(Installer, (Installer, FileSystemRights.FullControl));
        security.AddAccessRule(new FileSystemAccessRule(
            Users, FileSystemRights.Write, inherit, PropagationFlags.InheritOnly, AccessControlType.Allow));

        Assert.False(ElevatedPathTrust.IsSafeOwnDirectory(security));
    }

    [Fact]
    public void Rule_a_accepts_an_inherit_only_entry_that_grants_only_reading()
    {
        Assert.True(ElevatedPathTrust.IsSafeOwnDirectory(
            Dir(Installer, inheritOnly: true, (Users, FileSystemRights.ReadAndExecute))));
    }

    [Fact]
    public void Rule_b_still_skips_an_inherit_only_entry_on_an_ancestor()
    {
        // C:\ carries exactly this for Authenticated Users, and C:\ itself must stay acceptable.
        Assert.True(ElevatedPathTrust.IsSafeAncestor(
            Dir(Installer, inheritOnly: true, (Authenticated, FileSystemRights.Modify))));
    }

    [Theory]
    [InlineData(FileSystemRights.WriteData)]
    [InlineData(FileSystemRights.AppendData)]
    public void Rule_b_accepts_an_ancestor_that_lets_users_create_children(FileSystemRights right) =>
        Assert.True(ElevatedPathTrust.IsSafeAncestor(
            Dir(Installer, (Installer, FileSystemRights.FullControl), (Authenticated, right))));

    [Theory]
    [InlineData(FileSystemRights.DeleteSubdirectoriesAndFiles)]
    [InlineData(FileSystemRights.ChangePermissions)]
    [InlineData(FileSystemRights.TakeOwnership)]
    [InlineData(FileSystemRights.Delete)]
    public void Rule_b_refuses_an_ancestor_where_an_untrusted_principal_can_replace_a_child(FileSystemRights right) =>
        Assert.False(ElevatedPathTrust.IsSafeAncestor(
            Dir(Installer, (Installer, FileSystemRights.FullControl), (Users, FileSystemRights.ReadAndExecute | right))));

    [Theory]
    [InlineData(FileSystemRights.WriteData)]
    [InlineData(FileSystemRights.AppendData)]
    [InlineData(FileSystemRights.Delete)]
    [InlineData(FileSystemRights.ChangePermissions)]
    [InlineData(FileSystemRights.TakeOwnership)]
    public void Rule_c_refuses_each_single_dangerous_right_on_the_file_itself(FileSystemRights right) =>
        Assert.False(ElevatedPathTrust.IsSafeFile(
            Fil(Installer, (Installer, FileSystemRights.FullControl), (Users, FileSystemRights.ReadAndExecute | right))));

    [Fact]
    public void A_creator_owner_entry_counts_as_the_owner_and_is_trusted_only_for_a_trusted_owner()
    {
        Assert.True(ElevatedPathTrust.IsSafeOwnDirectory(
            Dir(Admins, (Admins, FileSystemRights.FullControl), (CreatorOwner, FileSystemRights.FullControl))));

        // the same entry with an owner that is the current user: refused (through the owner rule AND through
        // the entry itself resolving to that untrusted owner)
        Assert.False(ElevatedPathTrust.IsSafeOwnDirectory(
            Dir(CurrentUser, (Admins, FileSystemRights.FullControl), (CreatorOwner, FileSystemRights.FullControl))));
    }

    [Fact]
    public void An_owner_outside_the_three_trusted_principals_is_refused_even_with_a_clean_acl()
    {
        // an owner always holds WRITE_DAC, so the entries alone prove nothing
        Assert.False(ElevatedPathTrust.IsSafeOwnDirectory(Dir(CurrentUser, (Admins, FileSystemRights.FullControl))));
        Assert.False(ElevatedPathTrust.IsSafeAncestor(Dir(CurrentUser, (Admins, FileSystemRights.FullControl))));
        Assert.False(ElevatedPathTrust.IsSafeFile(Fil(CurrentUser, (Admins, FileSystemRights.FullControl))));
    }

    [Fact]
    public void A_missing_owner_is_refused()
    {
        Assert.False(ElevatedPathTrust.IsSafeOwnDirectory(Dir(null, inheritOnly: false, (Admins, FileSystemRights.FullControl))));
        Assert.False(ElevatedPathTrust.IsSafeFile(Fil(null, (Admins, FileSystemRights.FullControl))));
    }

    [Fact]
    public void A_deny_entry_does_not_rescue_an_untrusted_allow_entry()
    {
        var security = Dir(Admins, (Admins, FileSystemRights.FullControl), (Users, FileSystemRights.Modify));
        security.AddAccessRule(new FileSystemAccessRule(
            Users, FileSystemRights.WriteData, InheritanceFlags.None, PropagationFlags.None, AccessControlType.Deny));

        Assert.False(ElevatedPathTrust.IsSafeOwnDirectory(security));
    }

    [Fact]
    public void The_real_acls_of_system32_cmd_and_program_files_are_accepted()
    {
        var cmd = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
        using (var pin = new FileStream(cmd, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.True(ElevatedPathTrust.IsTrustedLocation(cmd, pin));

        Assert.True(ElevatedPathTrust.IsTrustedDirectory(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)));
    }

    /// <summary>Rule (d): a DLL beside the tool may carry its own explicit entry that the directory's ACL does not
    /// show, so every sibling is judged on its own.</summary>
    [Fact]
    public void Rule_d_refuses_a_folder_when_one_sibling_dll_has_its_own_user_writable_acl()
    {
        var folder = Directory.CreateTempSubdirectory("wu-sibling-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "good.dll"), "x");
            File.WriteAllText(Path.Combine(folder, "planted.dll"), "x");
            File.WriteAllText(Path.Combine(folder, "notes.txt"), "x");

            FileSystemSecurity? Read(string path) => Path.GetFileName(path) switch
            {
                "good.dll" => Fil(Admins, StockTrusted),
                "planted.dll" => Fil(Admins, [.. StockTrusted, (Users, FileSystemRights.Modify)]),
                _ => Fil(Admins, [.. StockTrusted, (Users, FileSystemRights.Modify)]), // a non-dll is never read
            };

            Assert.False(ElevatedPathTrust.AreSiblingLibrariesSafe(folder, Read));

            File.Delete(Path.Combine(folder, "planted.dll"));
            Assert.True(ElevatedPathTrust.AreSiblingLibrariesSafe(folder, Read));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData("a.ocx")]
    [InlineData("a.cpl")]
    [InlineData("a.exe.manifest")]
    [InlineData("tool.exe.config")]
    [InlineData("A.DLL")]
    public void Rule_d_judges_controls_applets_manifests_and_exe_configs_too(string name)
    {
        var folder = Directory.CreateTempSubdirectory("wu-sibling-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, name), "x");

            FileSystemSecurity? Read(string path) => Fil(Admins, [.. StockTrusted, (Users, FileSystemRights.Modify)]);

            Assert.False(ElevatedPathTrust.AreSiblingLibrariesSafe(folder, Read));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Rule_d_keeps_a_safe_verdict_of_a_trusted_folder_and_enumerates_it_only_once()
    {
        var folder = Directory.CreateTempSubdirectory("wu-sibling-").FullName;
        try
        {
            var files = new List<string> { Path.Combine(folder, "good.dll") };
            var enumerations = 0;
            IEnumerable<string> Enumerate(string dir)
            {
                enumerations++;
                return files;
            }

            FileSystemSecurity? Read(string path) => Fil(Admins, StockTrusted);

            Assert.True(ElevatedPathTrust.AreSiblingLibrariesSafe(folder, Read, Enumerate, _ => true));
            Assert.True(ElevatedPathTrust.AreSiblingLibrariesSafe(folder + Path.DirectorySeparatorChar, Read, Enumerate, _ => true));
            Assert.Equal(1, enumerations);

            // the folder stopped being administrator-only: the verdict is dropped and the files are judged again
            Assert.True(ElevatedPathTrust.AreSiblingLibrariesSafe(folder, Read, Enumerate, _ => false));
            Assert.Equal(2, enumerations);
            Assert.True(ElevatedPathTrust.AreSiblingLibrariesSafe(folder, Read, Enumerate, _ => true));
            Assert.Equal(3, enumerations);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Rule_d_never_keeps_an_unsafe_verdict_nor_one_of_an_untrusted_folder()
    {
        var folder = Directory.CreateTempSubdirectory("wu-sibling-").FullName;
        try
        {
            var enumerations = 0;
            IEnumerable<string> Enumerate(string dir)
            {
                enumerations++;
                return [Path.Combine(dir, "x.dll")];
            }

            var planted = true;
            FileSystemSecurity? Read(string path) =>
                Fil(Admins, planted ? [.. StockTrusted, (Users, FileSystemRights.Modify)] : StockTrusted);

            Assert.False(ElevatedPathTrust.AreSiblingLibrariesSafe(folder, Read, Enumerate, _ => true));
            planted = false;
            Assert.True(ElevatedPathTrust.AreSiblingLibrariesSafe(folder, Read, Enumerate, _ => false));
            Assert.True(ElevatedPathTrust.AreSiblingLibrariesSafe(folder, Read, Enumerate, _ => false));
            Assert.Equal(3, enumerations);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData("owner")]
    [InlineData("unreadable")]
    public void Rule_d_refuses_a_sibling_dll_with_an_untrusted_owner_or_an_unreadable_acl(string defect)
    {
        var folder = Directory.CreateTempSubdirectory("wu-sibling-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "a.dll"), "x");

            FileSystemSecurity? Read(string path) =>
                defect == "owner" ? Fil(CurrentUser, StockTrusted) : null;

            Assert.False(ElevatedPathTrust.AreSiblingLibrariesSafe(folder, Read));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>The real reader: a user-owned DLL fails on its owner, and System32 (thousands of DLLs, all
    /// administrator-owned) passes, which also keeps the per-launch cost in view.</summary>
    [Fact]
    public void Rule_d_with_the_real_acl_reader_refuses_a_user_dll_and_accepts_system32()
    {
        var folder = Directory.CreateTempSubdirectory("wu-sibling-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "mine.dll"), "x");
            Assert.False(ElevatedPathTrust.AreSiblingLibrariesSafe(folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }

        var watch = Stopwatch.StartNew();
        Assert.True(ElevatedPathTrust.AreSiblingLibrariesSafe(Environment.SystemDirectory));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), $"took {watch.Elapsed}");
    }

    [Fact]
    public void A_temp_folder_granting_users_modify_is_refused_and_so_is_its_signed_content()
    {
        var folder = Directory.CreateTempSubdirectory("wu-acl-").FullName;
        try
        {
            var security = new DirectoryInfo(folder).GetAccessControl();
            security.AddAccessRule(new FileSystemAccessRule(
                Users, FileSystemRights.Modify, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None, AccessControlType.Allow));
            new DirectoryInfo(folder).SetAccessControl(security);

            Assert.False(ElevatedPathTrust.IsTrustedDirectory(folder));

            var copy = Path.Combine(folder, "tool.exe");
            File.Copy(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "notepad.exe"), copy);

            Assert.Throws<UntrustedToolException>(() => ProcessRunner.ResolveForPrivilege(copy, elevated: true));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>The finding itself: a signed host in a folder outside C:\Users that this user can write.
    /// The test output directory is such a folder.</summary>
    [Fact]
    public void A_signed_binary_in_a_user_writable_folder_outside_the_profile_is_refused()
    {
        var copy = Path.Combine(AppContext.BaseDirectory, $"wu-loc-{Guid.NewGuid():N}.exe");
        File.Copy(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "notepad.exe"), copy);

        try
        {
            Assert.Throws<UntrustedToolException>(() => ProcessRunner.ResolveForPrivilege(copy, elevated: true));
        }
        finally
        {
            File.Delete(copy);
        }
    }

    /// <summary>A junction in the path could be re-pointed between the check and the launch, so a path that is
    /// not its own final path is refused even when the target directory is perfectly trustworthy.</summary>
    [Fact]
    public void A_junction_in_the_path_fails_closed_even_when_it_points_at_a_trusted_folder()
    {
        var parent = Directory.CreateTempSubdirectory("wu-junction-").FullName;
        var link = Path.Combine(parent, "sys");
        TestLinks.CreateJunction(link, Environment.GetFolderPath(Environment.SpecialFolder.System));

        try
        {
            var viaLink = Path.Combine(link, "cmd.exe");
            using var pin = new FileStream(viaLink, FileMode.Open, FileAccess.Read, FileShare.Read);

            Assert.False(ElevatedPathTrust.IsTrustedLocation(viaLink, pin));
            Assert.Throws<UntrustedToolException>(() => ProcessRunner.ResolveForPrivilege(viaLink, elevated: true));
        }
        finally
        {
            Directory.Delete(link);
            Directory.Delete(parent, recursive: true);
        }
    }

    [Fact]
    public void System32_is_a_trusted_directory_and_the_user_temp_folder_is_not()
    {
        Assert.True(ElevatedPathTrust.IsTrustedDirectory(Environment.GetFolderPath(Environment.SpecialFolder.System)));
        Assert.False(ElevatedPathTrust.IsTrustedDirectory(Path.GetTempPath()));
    }

    /// <summary>A PATH entry written with 8.3 names must not be dropped only because the check compares the
    /// handle's final path with the spelling it was given.</summary>
    [Fact]
    public void A_short_name_spelling_of_a_trusted_directory_is_still_trusted()
    {
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var buffer = new char[1024];
        var length = GetShortPathNameW(programFiles, buffer, (uint)buffer.Length);
        var shortForm = length > 0 ? new string(buffer, 0, (int)length) : programFiles;

        Assert.True(ElevatedPathTrust.IsTrustedDirectory(shortForm));
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern uint GetShortPathNameW(string longPath, char[] shortPath, uint length);

    /// <summary>The ACL read of a link follows it to the target, so a link the user made to System32 would pass
    /// on its target's ACL; it is refused whether it is the directory itself or somewhere above it.</summary>
    [Fact]
    public void A_junction_as_the_directory_or_above_it_is_refused_even_when_it_points_at_system32()
    {
        var parent = Directory.CreateTempSubdirectory("wu-junction-dir-").FullName;
        var link = Path.Combine(parent, "sys");
        TestLinks.CreateJunction(link, Environment.GetFolderPath(Environment.SpecialFolder.System));

        try
        {
            Assert.False(ElevatedPathTrust.IsTrustedDirectory(link));
            Assert.False(ElevatedPathTrust.IsTrustedDirectory(Path.Combine(link, "drivers")));
        }
        finally
        {
            Directory.Delete(link);
            Directory.Delete(parent, recursive: true);
        }
    }

    private static readonly string NotepadPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "notepad.exe");

    private static bool AnyLocation(string path, FileStream pin) => true;

    /// <summary>A chocolatey-shaped tree outside the profile (the test output folder): bin\choco.exe and
    /// the real choco.exe in the root.</summary>
    private static string MakeChocoTree(bool withTarget, bool targetSigned = true)
    {
        var root = Path.Combine(AppContext.BaseDirectory, $"wu-shim-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(root, "bin"));
        File.Copy(NotepadPath, Path.Combine(root, "bin", "choco.exe"));

        if (withTarget && targetSigned)
            File.Copy(NotepadPath, Path.Combine(root, "choco.exe"));
        else if (withTarget)
            File.WriteAllBytes(Path.Combine(root, "choco.exe"), [0x4D, 0x5A, 0x90, 0x00]);

        return root;
    }

    [Fact]
    public void The_chocolatey_shim_target_is_the_choco_exe_in_the_root()
    {
        Assert.Equal(@"C:\choco\choco.exe", ProcessRunner.KnownShimTarget(@"C:\choco\bin\choco.exe"));
        Assert.Null(ProcessRunner.KnownShimTarget(@"C:\choco\choco.exe"));
        Assert.Null(ProcessRunner.KnownShimTarget(@"C:\tools\bin\other.exe"));
    }

    [Fact]
    public void A_shim_whose_target_is_trusted_and_signed_is_accepted_and_both_files_stay_pinned()
    {
        var root = MakeChocoTree(withTarget: true);
        try
        {
            using (var accepted = ProcessRunner.ResolveForPrivilege(Path.Combine(root, "bin", "choco.exe"), elevated: true, AnyLocation))
            {
                Assert.NotNull(accepted.ShimTargetPin);
                Assert.Null(TryOpenExclusive(Path.Combine(root, "choco.exe")));
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void A_shim_is_refused_when_the_image_it_starts_sits_in_an_untrusted_directory()
    {
        var root = MakeChocoTree(withTarget: true);
        try
        {
            var shim = Path.Combine(root, "bin", "choco.exe");
            var target = Path.Combine(root, "choco.exe");

            // the shim's own directory passes, the real image's directory does not
            var refused = Assert.Throws<UntrustedToolException>(() =>
                ProcessRunner.ResolveForPrivilege(shim, elevated: true, (path, pin) => !string.Equals(path, target, StringComparison.OrdinalIgnoreCase)));

            Assert.Equal(target, refused.Path);
            using (var released = TryOpenExclusive(shim))
                Assert.NotNull(released);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void A_shim_is_refused_when_its_target_is_missing_or_unsigned(bool withTarget, bool signed)
    {
        var root = MakeChocoTree(withTarget, signed);
        try
        {
            Assert.Throws<UntrustedToolException>(() =>
                ProcessRunner.ResolveForPrivilege(Path.Combine(root, "bin", "choco.exe"), elevated: true, AnyLocation));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static FileStream? TryOpenExclusive(string path)
    {
        try
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
