using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Underdome.Contracts.Shell;
using Underdome.Shell.Bridge;
using Underdome.Shell.Configuration;
using Underdome.Shell.Foreground;
using Underdome.Shell.Hosting;
using Underdome.Shell.Tests.Support;

namespace Underdome.Shell.Tests;

// Req: AG-07, SC-01, AG-10, FE-04, FE-11 - piano 042, par. 5.5, criterio 5.
public sealed class WebBridgeTests
{
    private const string AppSource = "https://app.underdome.example/index.html";
    private const string MediaBase = "https://media.underdome.example/";

    private readonly FakeAgentLink _agent = new();
    private readonly FakeFrontendPort _frontend = new();
    private readonly FakeWindowSystem _windows = new();
    private readonly WebBridge _bridge;

    public WebBridgeTests()
    {
        var options = new ShellOptions { AppHost = "app.underdome.example", MediaHost = "media.underdome.example" };
        _bridge = new WebBridge(
            _agent,
            _frontend,
            new NavigationPolicy(options, isDevelopment: false),
            new WindowCloser(_windows, 999, 2),
            MediaBase,
            NullLogger.Instance);
    }

    [Fact]
    [Trait("Req", "AG-07")]
    public async Task OnWebMessage_LaunchItemFromApp_Forwarded()
    {
        var item = Guid.NewGuid();
        var request = Guid.NewGuid();
        var json = $$"""{"type":"launchItem","requestId":"{{request}}","catalogItemId":"{{item}}"}""";

        Assert.True(await _bridge.OnWebMessageAsync(AppSource, json));

        var sent = Assert.IsType<LaunchItem>(Assert.Single(_agent.Sent));
        Assert.Equal((request, item), (sent.RequestId, sent.CatalogItemId));
    }

    [Theory]
    [Trait("Req", "AG-07")]
    [InlineData("getSnapshot")]
    [InlineData("requestAccess")]
    [InlineData("cancelAccessRequest")]
    [InlineData("endSession")]
    [InlineData("callStaff")]
    public async Task OnWebMessage_AllowedTypes_Forwarded(string type)
    {
        Assert.True(await _bridge.OnWebMessageAsync(AppSource, $$"""{"type":"{{type}}","requestId":"{{Guid.NewGuid()}}"}"""));
        Assert.Single(_agent.Sent);
    }

    [Theory]
    [Trait("Req", "AG-07")]
    [InlineData("https://evil.example/")]
    [InlineData("https://app.underdome.example.evil.com/")]
    [InlineData("http://app.underdome.example/")]
    [InlineData(null)]
    public async Task OnWebMessage_FromOtherOrigin_Discarded(string? source)
    {
        var json = $$"""{"type":"launchItem","requestId":"{{Guid.NewGuid()}}","catalogItemId":"{{Guid.NewGuid()}}"}""";
        Assert.False(await _bridge.OnWebMessageAsync(source, json));
        Assert.Empty(_agent.Sent);
        Assert.Empty(_frontend.Posted);
    }

    [Theory]
    [Trait("Req", "AG-07")]
    [Trait("Req", "SC-01")]
    [InlineData("""{"type":"foregroundReport","processId":4242}""")]
    [InlineData("""{"type":"closeWindowsDone","operationId":"44444444-4444-4444-4444-444444444444","windowsSignalled":2}""")]
    [InlineData("""{"type":"shellHello","requestId":"11111111-1111-1111-1111-111111111111","protocolVersion":1,"shellVersion":"1.0.0"}""")]
    [InlineData("""{"type":"sessionTick","tick":null}""")]
    [InlineData("""{"type":"runCommand","command":"cmd.exe"}""")]
    [InlineData("""{"type":"launchItem","requestId":"11111111-1111-1111-1111-111111111111","catalogItemId":"x"}""")]
    [InlineData("not json")]
    [InlineData("")]
    public async Task OnWebMessage_NotAllowedOrInvalid_Discarded(string json)
    {
        Assert.False(await _bridge.OnWebMessageAsync(AppSource, json));
        Assert.Empty(_agent.Sent);
        Assert.Empty(_frontend.Posted);
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public async Task OnWebMessage_Over64KB_Discarded()
    {
        var json = $$"""{"type":"callStaff","requestId":"{{Guid.NewGuid()}}","padding":"{{new string('x', 70 * 1024)}}"}""";
        Assert.False(await _bridge.OnWebMessageAsync(AppSource, json));
        Assert.Empty(_agent.Sent);
    }

    [Fact]
    [Trait("Req", "AG-07")]
    public async Task OnWebMessage_PipeDown_ResultFailedAgentUnavailable()
    {
        _agent.IsConnected = false;
        var request = Guid.NewGuid();

        Assert.False(await _bridge.OnWebMessageAsync(AppSource, $$"""{"type":"getSnapshot","requestId":"{{request}}"}"""));

        using var doc = JsonDocument.Parse(Assert.Single(_frontend.Posted));
        var root = doc.RootElement;
        Assert.Equal("result", root.GetProperty("type").GetString());
        Assert.Equal(request, root.GetProperty("requestId").GetGuid());
        Assert.Equal("Failed", root.GetProperty("outcome").GetString());
        Assert.Equal(ShellProtocol.ErrorCodes.AgentUnavailable, root.GetProperty("errorCode").GetString());
    }

    [Fact]
    [Trait("Req", "AG-07")]
    public async Task OnWebMessage_SendFails_ResultFailedAgentUnavailable()
    {
        _agent.SendSucceeds = false;
        await _bridge.OnWebMessageAsync(AppSource, $$"""{"type":"callStaff","requestId":"{{Guid.NewGuid()}}"}""");
        Assert.Contains(ShellProtocol.ErrorCodes.AgentUnavailable, Assert.Single(_frontend.Posted), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "AG-10")]
    public async Task OnAgentMessage_CloseWindows_NotForwarded_RepliesDone()
    {
        _windows.Windows.Add(new FakeWindow(1, 10, Visible: true));
        _windows.Sessions[10] = 2;
        var operation = Guid.NewGuid();

        Assert.False(await _bridge.OnAgentMessageAsync(new CloseWindows(operation, [10])));

        Assert.Empty(_frontend.Posted);
        var done = Assert.IsType<CloseWindowsDone>(Assert.Single(_agent.Sent));
        Assert.Equal((operation, 1), (done.OperationId, done.WindowsSignalled));
    }

    [Fact]
    [Trait("Req", "TR-07")]
    public async Task OnAgentMessage_SessionTick_Forwarded()
    {
        var tick = new SessionTick(Guid.NewGuid(), true, false, 600, 120, true, DateTimeOffset.UtcNow);
        Assert.True(await _bridge.OnAgentMessageAsync(new SessionTickNotification(tick)));
        using var doc = JsonDocument.Parse(Assert.Single(_frontend.Posted));
        Assert.Equal("sessionTick", doc.RootElement.GetProperty("type").GetString());
    }

    [Fact]
    [Trait("Req", "FE-04")]
    public async Task OnAgentMessage_ForegroundChanged_RaisesEventAndForwards()
    {
        ForegroundChanged? raised = null;
        _bridge.ForegroundChanged += (_, m) => raised = m;
        var message = new ForegroundChanged(false, true, Guid.NewGuid());

        Assert.True(await _bridge.OnAgentMessageAsync(message));

        Assert.Equal(message, raised);
        Assert.Single(_frontend.Posted);
    }

    [Fact]
    [Trait("Req", "SC-01")]
    public async Task OnAgentMessage_ShellOnlyTypes_NotForwarded()
    {
        Assert.False(await _bridge.OnAgentMessageAsync(new ForegroundReport(1)));
        Assert.False(await _bridge.OnAgentMessageAsync(new ShellInfo("https://x.example/", 1)));
        Assert.Empty(_frontend.Posted);
    }

    [Fact]
    [Trait("Req", "FE-11")]
    public void SendShellInfo_MediaBaseAndProtocol()
    {
        _bridge.SendShellInfo();
        using var doc = JsonDocument.Parse(Assert.Single(_frontend.Posted));
        Assert.Equal("shellInfo", doc.RootElement.GetProperty("type").GetString());
        Assert.Equal(MediaBase, doc.RootElement.GetProperty("mediaBaseUrl").GetString());
        Assert.Equal(ShellProtocol.Version, doc.RootElement.GetProperty("protocolVersion").GetInt32());
    }

    [Fact]
    [Trait("Req", "AG-07")]
    public async Task OnAgentConnected_RequestsSnapshot()
    {
        Assert.True(await _bridge.OnAgentConnectedAsync());
        Assert.IsType<GetSnapshot>(Assert.Single(_agent.Sent));
    }
}
