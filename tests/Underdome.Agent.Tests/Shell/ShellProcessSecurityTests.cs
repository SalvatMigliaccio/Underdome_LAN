using System.Security.AccessControl;
using System.Security.Principal;
using Underdome.Agent.Shell;

namespace Underdome.Agent.Tests.Shell;

// Req: SC-01, AG-06 - piano 069, par. 5.2, criterio 2: DACL protetta del processo e del thread iniziale della shell.
public sealed class ShellProcessSecurityTests
{
    private const string ClientSid = "S-1-5-21-1111111111-2222222222-3333333333-1001";

    [Fact]
    [Trait("Req", "SC-01")]
    public void ProcessDescriptor_SddlIsExactlyTheTable()
    {
        var security = ShellProcessSecurity.Create(ClientSid, restrictDefaultDacl: true);
        var descriptor = new RawSecurityDescriptor(security.ProcessDescriptor, 0);

        Assert.Equal($"D:P(A;;0x1fffff;;;SY)(A;;0x101000;;;{ClientSid})(A;;0x101000;;;OW)", descriptor.GetSddlForm(AccessControlSections.All));
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public void ThreadDescriptor_SddlIsExactlyTheTable()
    {
        var security = ShellProcessSecurity.Create(ClientSid, restrictDefaultDacl: true);
        var descriptor = new RawSecurityDescriptor(security.ThreadDescriptor, 0);

        Assert.Equal($"D:P(A;;0x1fffff;;;SY)(A;;0x100800;;;{ClientSid})(A;;0x100800;;;OW)", descriptor.GetSddlForm(AccessControlSections.All));
    }

    [Theory]
    [Trait("Req", "SC-01")]
    [InlineData(true, 0x0010_1000)]
    [InlineData(false, 0x0010_0800)]
    public void Descriptors_ProtectedDacl_ThreeAllowAces_NoOwnerNoGroup_BinaryRoundTrip(bool process, int clientMask)
    {
        var security = ShellProcessSecurity.Create(ClientSid, restrictDefaultDacl: true);
        var binary = process ? security.ProcessDescriptor : security.ThreadDescriptor;

        var descriptor = new RawSecurityDescriptor(binary, 0);
        var copy = new byte[descriptor.BinaryLength];
        descriptor.GetBinaryForm(copy, 0);
        Assert.Equal(binary, copy);

        Assert.True(descriptor.ControlFlags.HasFlag(ControlFlags.DiscretionaryAclProtected));
        Assert.True(descriptor.ControlFlags.HasFlag(ControlFlags.DiscretionaryAclPresent));
        Assert.True(descriptor.ControlFlags.HasFlag(ControlFlags.SelfRelative));
        Assert.Null(descriptor.Owner);
        Assert.Null(descriptor.Group);
        Assert.Null(descriptor.SystemAcl);

        var aces = descriptor.DiscretionaryAcl!.Cast<CommonAce>().ToList();
        Assert.Equal(3, aces.Count);
        Assert.All(aces, ace =>
        {
            Assert.Equal(AceQualifier.AccessAllowed, ace.AceQualifier);
            Assert.Equal(AceFlags.None, ace.AceFlags);
        });
        Assert.Equal((new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), 0x001F_FFFF), (aces[0].SecurityIdentifier, aces[0].AccessMask));
        Assert.Equal((new SecurityIdentifier(ClientSid), clientMask), (aces[1].SecurityIdentifier, aces[1].AccessMask));
        Assert.Equal((new SecurityIdentifier("S-1-3-4"), clientMask), (aces[2].SecurityIdentifier, aces[2].AccessMask));
    }

    [Theory]
    [Trait("Req", "SC-01")]
    [Trait("Req", "AG-11")]
    [InlineData(0x0001)] // terminazione
    [InlineData(0x0002)] // creazione di thread
    [InlineData(0x0008)] // operazioni sulla memoria
    [InlineData(0x0010)] // lettura della memoria
    [InlineData(0x0020)] // scrittura della memoria
    [InlineData(0x0040)] // duplicazione di handle
    [InlineData(0x0400)] // informazioni complete
    [InlineData(0x0800)] // sospensione e ripresa
    [InlineData(0x0004_0000)] // WRITE_DAC
    [InlineData(0x0008_0000)] // WRITE_OWNER
    public void ClientAndOwnerRights_NeverGrantDangerousProcessRights(int right)
    {
        Assert.Equal(0, ShellProcessSecurity.ClientProcessRights & right);
    }

    // Req: SC-01, AG-11 - piano 077, par. 5.1, criterio 1: DACL predefinita del token della shell.
    [Fact]
    [Trait("Req", "SC-01")]
    [Trait("Req", "AG-11")]
    public void DefaultDacl_IsExactlyTheTable_BinaryRoundTrip()
    {
        var security = ShellProcessSecurity.Create(ClientSid, restrictDefaultDacl: true);
        var binary = Assert.IsType<byte[]>(security.DefaultDacl);

        var acl = new RawAcl(binary, 0);
        var copy = new byte[acl.BinaryLength];
        acl.GetBinaryForm(copy, 0);
        Assert.Equal(binary, copy);

        var descriptor = new RawSecurityDescriptor(ControlFlags.DiscretionaryAclPresent, null, null, null, acl);
        Assert.Equal($"D:(A;;GA;;;SY)(A;;0x100000;;;{ClientSid})(A;;0x100000;;;OW)", descriptor.GetSddlForm(AccessControlSections.Access));

        var aces = acl.Cast<CommonAce>().ToList();
        Assert.Equal(3, aces.Count);
        Assert.All(aces, ace => Assert.Equal(AceFlags.None, ace.AceFlags));
        Assert.Equal(0x1000_0000, aces[0].AccessMask);
        Assert.Equal(0x0010_0000, aces[1].AccessMask);
        Assert.Equal(0x0010_0000, aces[2].AccessMask);
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public void DefaultDacl_ProcessAndThreadDescriptorsUnchanged_AndAbsentWhenNotRequested()
    {
        var restricted = ShellProcessSecurity.Create(ClientSid, restrictDefaultDacl: true);
        var plain = ShellProcessSecurity.Create(ClientSid, restrictDefaultDacl: false);

        Assert.Null(plain.DefaultDacl);
        Assert.Equal(plain.ProcessDescriptor, restricted.ProcessDescriptor);
        Assert.Equal(plain.ThreadDescriptor, restricted.ThreadDescriptor);
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public void Create_InvalidSid_Throws()
    {
        Assert.ThrowsAny<ArgumentException>(() => ShellProcessSecurity.Create("non-un-sid", restrictDefaultDacl: true));
        Assert.ThrowsAny<ArgumentException>(() => ShellProcessSecurity.Create(" ", restrictDefaultDacl: true));
    }
}
