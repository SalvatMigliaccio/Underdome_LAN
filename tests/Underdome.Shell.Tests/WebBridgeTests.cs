using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Underdome.Contracts.Shell;
using Underdome.Contracts.Stations;
using Underdome.Shell.Bridge;
using Underdome.Shell.Configuration;
using Underdome.Shell.Foreground;
using Underdome.Shell.Hosting;
using Underdome.Shell.Tests.Support;

namespace Underdome.Shell.Tests;

// Req: AG-07, SC-01, AG-10, FE-04, FE-11, NF-04 - piano 042, par. 5.5, criterio 5; piano 066, criteri 2, 4, 5, 7.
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

    [Theory]
    [Trait("Req", "NF-04")]
    [Trait("Req", "FE-11")]
    [InlineData(true)]
    [InlineData(false)]
    public void OnPageReady_ShellInfoThenCurrentLinkState(bool connected)
    {
        _bridge.OnAgentLinkChanged(connected);
        _frontend.Posted.Clear();

        _bridge.OnPageReady();

        Assert.Equal(2, _frontend.Posted.Count);
        using (var info = JsonDocument.Parse(_frontend.Posted[0]))
        {
            Assert.Equal("shellInfo", info.RootElement.GetProperty("type").GetString());
            Assert.Equal(MediaBase, info.RootElement.GetProperty("mediaBaseUrl").GetString());
            Assert.Equal(ShellProtocol.Version, info.RootElement.GetProperty("protocolVersion").GetInt32());
        }

        AssertLink(_frontend.Posted[1], connected);
        Assert.Empty(_agent.Sent);
    }

    // Rilavoro dopo la revisione M5: lo stato di OnPageReady viene dall'ultimo ConnectionChanged, non da IsConnected.
    // Sequenza della corsa: IsConnected già vero ma evento non ancora gestito -> pagina pronta (false) -> evento (true);
    // poi IsConnected già falso ma evento non ancora gestito -> pagina pronta (true, ultimo registrato) -> evento (false).
    [Fact]
    [Trait("Req", "NF-04")]
    public void OnPageReady_UsesLastRegisteredState_EventAfterwardsIsLast()
    {
        WireLikeMainWindow();

        _agent.IsConnected = true;
        _bridge.OnPageReady();
        _agent.RaiseConnection(true);

        _agent.IsConnected = false;
        _bridge.OnPageReady();
        _agent.RaiseConnection(false);

        var links = _frontend.Posted.Where(static p => p.Contains("agentLinkChanged", StringComparison.Ordinal)).ToList();
        Assert.Equal(4, links.Count);
        AssertLink(links[0], connected: false);
        AssertLink(links[1], connected: true);
        AssertLink(links[2], connected: true);
        AssertLink(links[3], connected: false);
    }

    // Rilavoro dopo la revisione M5: pagina pronta sul thread della finestra in parallelo ai cambi della pipe; l'ultimo
    // agentLinkChanged mandato è sempre l'ultimo stato registrato.
    [Fact]
    [Trait("Req", "NF-04")]
    public async Task OnPageReady_ConcurrentWithLinkChanges_LastNoticeIsLastState()
    {
        var frontend = new ConcurrentFrontendPort();
        var agent = new FakeAgentLink();
        var options = new ShellOptions { AppHost = "app.underdome.example", MediaHost = "media.underdome.example" };
        var bridge = new WebBridge(agent, frontend, new NavigationPolicy(options, false), new WindowCloser(_windows, 999, 2), MediaBase, NullLogger.Instance);
        agent.ConnectionChanged += (_, connected) => bridge.OnAgentLinkChanged(connected);

        for (var round = 0; round < 50; round++)
        {
            var finalState = round % 2 == 0;
            using var start = new Barrier(2);
            var pipe = Task.Run(() =>
            {
                start.SignalAndWait();
                for (var i = 0; i < 200; i++)
                {
                    agent.RaiseConnection(i % 2 == 0);
                }

                agent.RaiseConnection(finalState);
            }, TestContext.Current.CancellationToken);
            var ui = Task.Run(() =>
            {
                start.SignalAndWait();
                for (var i = 0; i < 200; i++)
                {
                    bridge.OnPageReady();
                }
            }, TestContext.Current.CancellationToken);
            await Task.WhenAll(pipe, ui);

            Assert.Equal(new AgentLinkChanged(finalState), frontend.LastLink());
        }
    }

    [Theory]
    [Trait("Req", "NF-04")]
    [InlineData(true)]
    [InlineData(false)]
    public void OnAgentLinkChanged_PostsAgentLinkChanged(bool connected)
    {
        _bridge.OnAgentLinkChanged(connected);
        AssertLink(Assert.Single(_frontend.Posted), connected);
    }

    // Piano 066, criterio 4: gestore collegato come in MainWindow; ordine caduta -> riconnessione -> messaggio.
    [Fact]
    [Trait("Req", "NF-04")]
    public void LinkDownThenUpThenAgentMessage_FrontendReceivesInOrder()
    {
        WireLikeMainWindow();

        _agent.IsConnected = false;
        _agent.RaiseConnection(false);
        _agent.IsConnected = true;
        _agent.RaiseConnection(true);
        _agent.Raise(new StateChanged(StationState.Ready, null));

        Assert.Equal(3, _frontend.Posted.Count);
        AssertLink(_frontend.Posted[0], connected: false);
        AssertLink(_frontend.Posted[1], connected: true);
        using var doc = JsonDocument.Parse(_frontend.Posted[2]);
        Assert.Equal("stateChanged", doc.RootElement.GetProperty("type").GetString());
    }

    // Piano 066, criterio 7 (Q107 = A): al collegamento la shell non chiede piu' la fotografia per conto del frontend.
    [Fact]
    [Trait("Req", "NF-03")]
    public void OnConnected_NoSnapshotRequested_OnlyLinkNotice()
    {
        WireLikeMainWindow();

        _agent.RaiseConnection(true);

        Assert.Empty(_agent.Sent);
        AssertLink(Assert.Single(_frontend.Posted), connected: true);
    }

    // Piano 066, criterio 2: agentLinkChanged non arriva dal frontend e non si inoltra se arriva dall'agente.
    [Fact]
    [Trait("Req", "SC-01")]
    public async Task AgentLinkChanged_FromFrontendOrAgent_Discarded()
    {
        Assert.False(await _bridge.OnWebMessageAsync(AppSource, """{"type":"agentLinkChanged","connected":true}"""));
        Assert.Empty(_agent.Sent);
        Assert.Empty(_frontend.Posted);

        Assert.False(await _bridge.OnAgentMessageAsync(new AgentLinkChanged(true)));
        Assert.Empty(_frontend.Posted);
    }

    private void WireLikeMainWindow()
    {
        _agent.ConnectionChanged += (_, connected) => _bridge.OnAgentLinkChanged(connected);
        _agent.MessageReceived += (_, message) => _ = _bridge.OnAgentMessageAsync(message);
    }

    private static void AssertLink(string json, bool connected)
    {
        using var doc = JsonDocument.Parse(json);
        Assert.Equal("agentLinkChanged", doc.RootElement.GetProperty("type").GetString());
        Assert.Equal(connected, doc.RootElement.GetProperty("connected").GetBoolean());
    }
}
