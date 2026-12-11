using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;
using Underdome.Server.Agents;
using Underdome.Server.Persistence;
using Underdome.Server.Tests.Support;

namespace Underdome.Server.Tests.Agents;

// Req: WL-01, AG-02, AG-04, NF-06, SC-13 - Hello, MAC normalizzato e cambio MAC, configurazione/tariffe,
// protocollo non supportato, metodi prima di Hello (piano 010, par. 5.5; criteri 6, 6 bis, 7).
public sealed class HelloTests
{
    [Fact]
    [Trait("Req", "WL-01")]
    [Trait("Req", "AG-02")]
    [Trait("Req", "NF-06")]
    public async Task Hello_ValidMessage_UpdatesStationAndReturnsConfigWithCurrentRates()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = AgentTestHost.Create(time);

        var enrolled1 = await FakeAgent.EnrollAsync(factory, 1, "aa:bb:cc:dd:ee:01");
        await factory.WithDbAsync(db => db.Stations
            .Where(s => s.Id == enrolled1.StationId)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.LastAgentSequence, 42L)));

        await using var agent1 = await FakeAgent.ConnectAsync(factory, enrolled1.Token, remoteIp: "::ffff:192.168.1.51");
        var hello1 = await agent1.HelloAsync(mac: "aa:bb:cc:dd:ee:01");

        Assert.Equal(TestData.T0, hello1.ServerTime);
        Assert.Equal(1, hello1.Config.StationNumber);
        Assert.Equal(300, hello1.Config.RateCentsPerHour);
        Assert.Equal(30, hello1.Config.MinimumMinutes);
        Assert.Equal(10, hello1.Config.HeartbeatIntervalSeconds);
        Assert.False(string.IsNullOrWhiteSpace(hello1.Config.DisplayName));
        Assert.False(string.IsNullOrWhiteSpace(hello1.Config.ProfileName));
        Assert.False(string.IsNullOrWhiteSpace(hello1.Config.OverlayCombo));
        Assert.Equal(42L, hello1.ServerLastSequence);
        Assert.Empty(hello1.PendingCommands);

        var station1 = await factory.WithDbAsync(db => db.Stations.AsNoTracking().SingleAsync(s => s.Id == enrolled1.StationId));
        Assert.Equal("AA-BB-CC-DD-EE-01", station1.MacAddress);
        Assert.Equal("192.168.1.51", station1.LastIp);
        Assert.Equal("test-1.0", station1.AgentVersion);
        Assert.Equal(TestData.T0, station1.LastSeenAt);

        var presence = factory.Services.GetRequiredService<StationPresenceTracker>().Get(enrolled1.StationId);
        Assert.Equal(ConnectivityState.Online, presence.Connectivity);
        Assert.Equal(TestData.T0, presence.LastMessageAt);

        // Postazione 11 (simulatore): tariffa 400 cent/h.
        var enrolled11 = await FakeAgent.EnrollAsync(factory, 11, "aa:bb:cc:dd:ee:11");
        await using var agent11 = await FakeAgent.ConnectAsync(factory, enrolled11.Token, remoteIp: "192.168.1.61");
        var hello11 = await agent11.HelloAsync(mac: "aa:bb:cc:dd:ee:11");

        Assert.Equal(11, hello11.Config.StationNumber);
        Assert.Equal(400, hello11.Config.RateCentsPerHour);
        Assert.Equal(30, hello11.Config.MinimumMinutes);
        Assert.Equal(0L, hello11.ServerLastSequence);

        // Nessun cambio MAC: nessuna voce StationMacChanged nel registro.
        var macChanges = await factory.WithDbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.Action == AuditActions.StationMacChanged)
            .ToListAsync());
        Assert.Empty(macChanges);
    }

    [Fact]
    [Trait("Req", "WL-01")]
    [Trait("Req", "NF-06")]
    public async Task Hello_ChangedMac_NormalizesUpdatesAndWritesAuditEntry()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = AgentTestHost.Create(time);
        var enrolled = await FakeAgent.EnrollAsync(factory, 2, "aa:bb:cc:dd:ee:ff");

        await using (var agent1 = await FakeAgent.ConnectAsync(factory, enrolled.Token))
        {
            await agent1.HelloAsync(mac: "aa:bb:cc:dd:ee:ff");
        }

        await using (var agent2 = await FakeAgent.ConnectAsync(factory, enrolled.Token))
        {
            await agent2.HelloAsync(mac: "02:11:22:33:44:55");
        }

        var station = await factory.WithDbAsync(db => db.Stations.AsNoTracking().SingleAsync(s => s.Id == enrolled.StationId));
        Assert.Equal("02-11-22-33-44-55", station.MacAddress);

        var audit = await factory.WithDbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.Action == AuditActions.StationMacChanged)
            .ToListAsync());
        var entry = Assert.Single(audit);
        Assert.Equal(enrolled.StationId.ToString(), entry.TargetId);
        Assert.Contains("AA-BB-CC-DD-EE-FF", entry.DetailsJson, StringComparison.Ordinal);
        Assert.Contains("02-11-22-33-44-55", entry.DetailsJson, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public async Task Hello_SecondCallOnSameConnection_ThrowsMalformed()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = AgentTestHost.Create(time);
        var enrolled = await FakeAgent.EnrollAsync(factory, 2, "aa:bb:cc:dd:ee:02");
        await using var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token);

        await agent.HelloAsync(mac: "aa:bb:cc:dd:ee:02");
        var err = await Assert.ThrowsAsync<HubException>(() => agent.HelloAsync(mac: "aa:bb:cc:dd:ee:02"));
        Assert.Contains(AgentProtocol.Errors.Malformed, err.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public async Task HubMethods_BeforeHello_ThrowHelloRequired()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = AgentTestHost.Create(time);
        var enrolled = await FakeAgent.EnrollAsync(factory, 3);
        await using var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token);

        var hbError = await Assert.ThrowsAsync<HubException>(() => agent.HeartbeatAsync());
        Assert.Contains(AgentProtocol.Errors.HelloRequired, hbError.Message, StringComparison.Ordinal);

        var eventsError = await Assert.ThrowsAsync<HubException>(() => agent.Connection.InvokeAsync<EventAck>(
            AgentProtocol.ServerMethods.ReportEvents, new EventBatch([]), TestContext.Current.CancellationToken));
        Assert.Contains(AgentProtocol.Errors.HelloRequired, eventsError.Message, StringComparison.Ordinal);

        var resultError = await Assert.ThrowsAsync<HubException>(() => agent.Connection.InvokeAsync(
            AgentProtocol.ServerMethods.CommandResult,
            new CommandResultMessage(Guid.NewGuid(), CommandOutcome.Succeeded, null),
            TestContext.Current.CancellationToken));
        Assert.Contains(AgentProtocol.Errors.HelloRequired, resultError.Message, StringComparison.Ordinal);

        var alertError = await Assert.ThrowsAsync<HubException>(() => agent.Connection.InvokeAsync(
            AgentProtocol.ServerMethods.ReportAlert,
            new AgentAlert(Guid.NewGuid(), AgentAlertType.AgentError, TestData.T0, "E1", "errore"),
            TestContext.Current.CancellationToken));
        Assert.Contains(AgentProtocol.Errors.HelloRequired, alertError.Message, StringComparison.Ordinal);

        var installedError = await Assert.ThrowsAsync<HubException>(() => agent.Connection.InvokeAsync(
            AgentProtocol.ServerMethods.ReportInstalled,
            new InstalledItems([]),
            TestContext.Current.CancellationToken));
        Assert.Contains(AgentProtocol.Errors.HelloRequired, installedError.Message, StringComparison.Ordinal);

        // Dopo Hello i metodi dei piani successivi rispondono not-implemented.
        await agent.HelloAsync();
        var notImpl = await Assert.ThrowsAsync<HubException>(() => agent.Connection.InvokeAsync(
            AgentProtocol.ServerMethods.ReportInstalled, new InstalledItems([]), TestContext.Current.CancellationToken));
        Assert.Contains(AgentProtocol.Errors.NotImplemented, notImpl.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public async Task Hello_UnsupportedProtocolVersion_ThrowsUnsupportedProtocolAndClosesConnection()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = AgentTestHost.Create(time);
        var enrolled = await FakeAgent.EnrollAsync(factory, 4);
        await using var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token);

        var error = await Assert.ThrowsAsync<HubException>(() => agent.HelloAsync(protocolVersion: 99));
        Assert.Contains(AgentProtocol.Errors.UnsupportedProtocol, error.Message, StringComparison.Ordinal);
        Assert.True(await agent.WaitClosedAsync(), "la connessione con protocollo non supportato deve chiudersi");
    }

    [Fact]
    [Trait("Req", "AG-02")]
    [Trait("Req", "AG-04")]
    public async Task Heartbeat_AfterHello_UpdatesPresenceAndThrottlesDatabaseWrites()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = AgentTestHost.Create(time);
        var enrolled = await FakeAgent.EnrollAsync(factory, 5);
        await using var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token);
        await agent.HelloAsync();

        var tracker = factory.Services.GetRequiredService<StationPresenceTracker>();

        // Dopo 5 s (< HeartbeatIntervalSeconds = 10): aggiorna la presenza in memoria, ma non riscrive il DB.
        time.Advance(TimeSpan.FromSeconds(5));
        await agent.HeartbeatAsync(StationState.InGame);

        var midPresence = tracker.Get(enrolled.StationId);
        Assert.Equal(TestData.T0.AddSeconds(5), midPresence.LastMessageAt);
        Assert.Equal(StationState.InGame, midPresence.LastStatus?.State);
        var midLastSeen = await factory.WithDbAsync(db => db.Stations.AsNoTracking()
            .Where(s => s.Id == enrolled.StationId)
            .Select(s => s.LastSeenAt)
            .SingleAsync());
        Assert.Equal(TestData.T0, midLastSeen);

        // Dopo altri 6 s (totale 11 s >= 10 s): aggiorna anche LastSeenAt su DB.
        time.Advance(TimeSpan.FromSeconds(6));
        await agent.HeartbeatAsync(StationState.InGame);

        var updatedLastSeen = await factory.WithDbAsync(db => db.Stations.AsNoTracking()
            .Where(s => s.Id == enrolled.StationId)
            .Select(s => s.LastSeenAt)
            .SingleAsync());
        Assert.Equal(TestData.T0.AddSeconds(11), updatedLastSeen);
    }

    [Theory]
    [Trait("Req", "SC-13")]
    [Trait("Req", "NF-06")]
    [InlineData("1.0\r\nforged")]
    [InlineData("\u001b[31m1.0")]
    public async Task Hello_AgentVersionWithControlOrAnsiChars_ThrowsMalformed(string badVersion)
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = AgentTestHost.Create(time);
        var enrolled = await FakeAgent.EnrollAsync(factory, 6);
        await using var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token);

        var err = await Assert.ThrowsAsync<HubException>(() => agent.Connection.InvokeAsync<HelloResponse>(
            AgentProtocol.ServerMethods.Hello,
            new AgentHello(AgentProtocol.Version, badVersion, FakeAgent.DefaultMac, StationState.Ready, null, 0, null, 0, TestData.T0),
            TestContext.Current.CancellationToken));
        Assert.Contains(AgentProtocol.Errors.Malformed, err.Message, StringComparison.Ordinal);
    }
}
