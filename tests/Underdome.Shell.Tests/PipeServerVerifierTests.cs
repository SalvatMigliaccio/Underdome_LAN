using Underdome.Shell.Pipes;
using Underdome.Shell.Tests.Support;

namespace Underdome.Shell.Tests;

// Req: SC-01 - piano 042, par. 5.4, criterio 4.
public sealed class PipeServerVerifierTests
{
    private const string AgentPath = @"C:\Program Files\Underdome\Agent\Underdome.Agent.exe";

    [Theory]
    [Trait("Req", "SC-01")]
    [InlineData(1, AgentPath, false, "not-service-session")]
    [InlineData(0, @"C:\Users\cliente\AppData\Local\Temp\fake.exe", false, "wrong-image-path")]
    [InlineData(0, AgentPath, true, "ok")]
    [InlineData(0, @"c:\program files\underdome\agent\UNDERDOME.AGENT.EXE", true, "ok")]
    [InlineData(0, null, true, "ok")]
    [InlineData(null, AgentPath, false, "session-unknown")]
    public void Verify_Production(int? session, string? imagePath, bool accepted, string reason)
    {
        var identity = new FakePipeServerIdentity { Session = session, ImagePath = imagePath };
        var result = new PipeServerVerifier(identity, AgentPath, isDevelopment: false).Verify(4242);
        Assert.Equal((accepted, reason), (result.Accepted, result.Reason));
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public void Verify_UnknownProcess_Rejected()
    {
        var identity = new FakePipeServerIdentity { Session = 0, ImagePath = AgentPath };
        Assert.Equal("unknown-process", new PipeServerVerifier(identity, AgentPath, false).Verify(null).Reason);
        Assert.Equal("unknown-process", new PipeServerVerifier(identity, AgentPath, false).Verify(0).Reason);
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public void Verify_Development_SessionNotRequired_PathStillCheckedIfConfigured()
    {
        var identity = new FakePipeServerIdentity { Session = 1, ImagePath = AgentPath };
        Assert.True(new PipeServerVerifier(identity, AgentPath, isDevelopment: true).Verify(4242).Accepted);
        Assert.True(new PipeServerVerifier(identity, string.Empty, isDevelopment: true).Verify(4242).Accepted);

        identity.ImagePath = @"C:\other.exe";
        Assert.Equal("wrong-image-path", new PipeServerVerifier(identity, AgentPath, isDevelopment: true).Verify(4242).Reason);
    }
}
