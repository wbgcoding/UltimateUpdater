using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using UltimateUpdater.Services.Security;

namespace UltimateUpdater.Tests;

/// <summary>
/// A folder the service trusts must not only be owned by an administrator: no other account may write to it,
/// delete in it or change its permissions, or that account could replace what the service reads.
/// </summary>
[Trait("Layer", "Integration")]
public sealed class AdminOnlyDirectoryAclTests : IDisposable
{
    private static readonly SecurityIdentifier Administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier LocalSystem = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier Users = new(WellKnownSidType.BuiltinUsersSid, null);
    private static readonly SecurityIdentifier Everyone = new(WellKnownSidType.WorldSid, null);

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "uu-aclcheck-" + Guid.NewGuid().ToString("N"));

    public AdminOnlyDirectoryAclTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        try
        {
            // The tests strip the owner's own entry; give it back so the folder can go.
            var security = new DirectoryInfo(_folder).GetAccessControl();
            security.SetAccessRule(new FileSystemAccessRule(
                WindowsIdentity.GetCurrent().User!, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            new DirectoryInfo(_folder).SetAccessControl(security);
            Directory.Delete(_folder, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private DirectorySecurity Protected(params (SecurityIdentifier Who, FileSystemRights Rights)[] entries)
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(true, false);
        foreach (var (who, rights) in entries)
        {
            security.AddAccessRule(new FileSystemAccessRule(
                who, rights, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        }

        new DirectoryInfo(_folder).SetAccessControl(security);
        return new DirectoryInfo(_folder).GetAccessControl(AccessControlSections.Access);
    }

    [Fact]
    public void Administrators_and_system_with_read_only_users_pass()
    {
        var security = Protected((Administrators, FileSystemRights.FullControl), (LocalSystem, FileSystemRights.FullControl), (Users, FileSystemRights.ReadAndExecute));

        Assert.True(AdminOnlyDirectory.OnlyTrustedCanChange(security, null));
    }

    [Theory]
    [InlineData(FileSystemRights.WriteData)]
    [InlineData(FileSystemRights.AppendData)]
    [InlineData(FileSystemRights.Delete)]
    [InlineData(FileSystemRights.DeleteSubdirectoriesAndFiles)]
    [InlineData(FileSystemRights.ChangePermissions)]
    [InlineData(FileSystemRights.TakeOwnership)]
    [InlineData(FileSystemRights.Modify)]
    [InlineData(FileSystemRights.FullControl)]
    public void Another_account_that_may_change_the_folder_is_refused(FileSystemRights rights)
    {
        var security = Protected((Administrators, FileSystemRights.FullControl), (Users, rights));

        Assert.False(AdminOnlyDirectory.OnlyTrustedCanChange(security, null));
    }

    [Fact]
    public void A_write_right_for_everyone_is_refused()
    {
        var security = Protected((Administrators, FileSystemRights.FullControl), (Everyone, FileSystemRights.Write));

        Assert.False(AdminOnlyDirectory.OnlyTrustedCanChange(security, null));
    }

    [Fact]
    public void A_raw_generic_write_bit_counts_as_write()
    {
        // In memory only, from a raw descriptor: the rule API refuses a generic bit, a stored entry can still carry one.
        var dacl = new RawAcl(GenericAcl.AclRevision, 1);
        dacl.InsertAce(0, new CommonAce(AceFlags.None, AceQualifier.AccessAllowed, 0x40000000, Users, false, null));
        var raw = new RawSecurityDescriptor(ControlFlags.DiscretionaryAclPresent, null, null, null, dacl);
        var bytes = new byte[raw.BinaryLength];
        raw.GetBinaryForm(bytes, 0);
        var security = new DirectorySecurity();
        security.SetSecurityDescriptorBinaryForm(bytes);

        Assert.False(AdminOnlyDirectory.OnlyTrustedCanChange(security, null));
    }

    [Fact]
    public void The_extra_account_a_test_run_trusts_may_change_the_folder()
    {
        var security = Protected((Administrators, FileSystemRights.FullControl), (Users, FileSystemRights.Modify));

        Assert.True(AdminOnlyDirectory.OnlyTrustedCanChange(security, Users));
    }

    [Fact]
    public void A_folder_owned_by_the_test_account_but_open_to_users_is_not_trusted_on_disk()
    {
        // The test account owns the temp folder and is the one extra owner a test root accepts; the ACL still fails it.
        Protected((Administrators, FileSystemRights.FullControl), (Users, FileSystemRights.Modify));

        Assert.False(AdminOnlyDirectory.IsTrustedExisting(_folder));
    }
}
