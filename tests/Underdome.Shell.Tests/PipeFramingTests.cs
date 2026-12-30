using System.Buffers.Binary;
using System.Text.Json;
using Underdome.Contracts.Shell;
using Underdome.Shell.Pipes;
using Underdome.Shell.Tests.Support;

namespace Underdome.Shell.Tests;

// Req: SC-01, AG-07 - piano 042, par. 5.4, criterio 4: stesso formato dell'agente (fixture d'oro del 034).
public sealed class PipeFramingTests
{
    private static readonly string[] ShellToAgent =
        ["shellHello", "getSnapshot", "requestAccess", "cancelAccessRequest", "launchItem", "closeItem", "endSession", "callStaff", "foregroundReport", "closeWindowsDone"];

    private static readonly string[] AgentToShell =
        ["result", "snapshot", "stateChanged", "sessionTick", "catalogChanged", "launchProgress", "foregroundChanged", "showMessage", "accessRequestChanged", "connectivityChanged", "closeWindows"];

    public static TheoryData<string> AllFixtures() => new(ShellToAgent.Concat(AgentToShell).Append("shellInfo").Append("agentLinkChanged"));

    [Theory]
    [Trait("Req", "SC-01")]
    [MemberData(nameof(AllFixtures))]
    public async Task Fixture_WrittenAndReadBack_Identical(string name)
    {
        var bytes = await File.ReadAllBytesAsync(Path.Combine(RepoPaths.ShellFixtures, name + ".json"), TestContext.Current.CancellationToken);
        using var stream = new MemoryStream();

        await PipeFraming.WriteFrameAsync(stream, bytes, TestContext.Current.CancellationToken);
        Assert.Equal(bytes.Length, BinaryPrimitives.ReadInt32LittleEndian(stream.ToArray()));
        stream.Position = 0;
        var read = await PipeFraming.ReadFrameAsync(stream, TestContext.Current.CancellationToken);

        Assert.Equal(bytes, read);
    }

    [Theory]
    [Trait("Req", "SC-01")]
    [InlineData("shellHello")]
    [InlineData("foregroundReport")]
    [InlineData("closeWindowsDone")]
    [InlineData("launchItem")]
    [InlineData("getSnapshot")]
    public void ShellToAgentFixture_EncodedIdentically(string name)
    {
        var text = File.ReadAllText(Path.Combine(RepoPaths.ShellFixtures, name + ".json")).Trim();
        var message = ShellMessageCodec.TryDecode(System.Text.Encoding.UTF8.GetBytes(text));
        Assert.NotNull(message);
        Assert.Equal(Normalize(text), Normalize(ShellMessageCodec.EncodeToString(message)));
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public void AgentFixtures_AcceptedFromAgent_ShellToAgentRejected()
    {
        foreach (var name in AgentToShell)
        {
            Assert.NotNull(ShellMessageCodec.TryDecodeFromAgent(File.ReadAllBytes(Path.Combine(RepoPaths.ShellFixtures, name + ".json"))));
        }

        foreach (var name in ShellToAgent.Append("shellInfo").Append("agentLinkChanged"))
        {
            Assert.Null(ShellMessageCodec.TryDecodeFromAgent(File.ReadAllBytes(Path.Combine(RepoPaths.ShellFixtures, name + ".json"))));
        }
    }

    [Theory]
    [Trait("Req", "SC-01")]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(ShellProtocol.MaxMessageBytes + 1)]
    public async Task ReadFrame_LengthOutOfRange_Throws(int length)
    {
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, length);
        using var stream = new MemoryStream(header);
        await Assert.ThrowsAsync<PipeProtocolException>(() => PipeFraming.ReadFrameAsync(stream, TestContext.Current.CancellationToken));
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public async Task ReadFrame_Truncated_Throws_EmptyStream_Null()
    {
        var frame = new byte[] { 10, 0, 0, 0, (byte)'{' };
        using var truncated = new MemoryStream(frame);
        await Assert.ThrowsAsync<PipeProtocolException>(() => PipeFraming.ReadFrameAsync(truncated, TestContext.Current.CancellationToken));

        using var empty = new MemoryStream();
        Assert.Null(await PipeFraming.ReadFrameAsync(empty, TestContext.Current.CancellationToken));
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public async Task WriteFrame_TooLarge_Throws()
    {
        using var stream = new MemoryStream();
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            PipeFraming.WriteFrameAsync(stream, new byte[ShellProtocol.MaxMessageBytes + 1], TestContext.Current.CancellationToken));
    }

    private static string Normalize(string json)
    {
        using var document = JsonDocument.Parse(json);
        return JsonSerializer.Serialize(document.RootElement);
    }
}
