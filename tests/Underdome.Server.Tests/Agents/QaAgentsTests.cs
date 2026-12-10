using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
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

// Test aggiunti da qa-engineer (piano 010): concorrenza sul codice monouso, sostituzione del codice,
// azzeramento sequenza su re-enroll, token oltre lunghezza massima, normalizzazione IPv4-mapped IPv6 e
// rate limiting condiviso, tutti i metodi stub not-implemented dopo Hello, input malformati, disabilitazione
// postazione su contesto separato e validazione AgentOptions.
public sealed class QaAgentsTests
{
    [Fact]
    [Trait("Req", "SC-13")]
    public async Task Enroll_ConcurrentRequestsWithSameCode_OnlyOneSucceeds()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = AgentTestHost.Create(time);
        var code = await FakeAgent.CreateCodeAsync(factory, 1);

        // IP distinti cosi' il rate limit non maschera la concorrenza sul consumo atomico del codice.
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tasks = Enumerable.Range(1, 6).Select(async i =>
        {
            await gate.Task;
            return await FakeAgent.PostEnrollAsync(
                factory,
                new EnrollRequest(code, $"AA-BB-CC-DD-EE-0{i}", "1.0"),
                remoteIp: $"192.168.1.{100 + i}");
        }).ToArray();

        gate.SetResult();
        var results = await Task.WhenAll(tasks);

        var ok = Assert.Single(results, r => r.Status == StatusCodes.Status200OK);
        var rejected = results.Where(r => r.Status == StatusCodes.Status401Unauthorized).ToList();
        Assert.Equal(5, rejected.Count);
        Assert.All(rejected, r => Assert.Empty(r.Body));

        var response = JsonSerializer.Deserialize<EnrollResponse>(ok.Body, JsonDefaults.Options)!;
        var station = await factory.WithDbAsync(db => db.Stations.AsNoTracking().SingleAsync(s => s.Number == 1));
        Assert.Equal(AgentCredentials.HashToken(response.Token), station.AgentTokenHash);
        Assert.Null(station.EnrollmentCodeHash);
        Assert.Null(station.EnrollmentCodeExpiresAt);

        var enrolledAudit = await factory.WithDbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.Action == AuditActions.AgentEnrolled)
            .ToListAsync());
        Assert.Single(enrolledAudit);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public async Task CreateEnrollmentCode_NewCodeReplacesPreviousCode()
    {
        await using var factory = new UnderdomeServerFactory();
        var firstCode = await FakeAgent.CreateCodeAsync(factory, 2);
        var secondCode = await FakeAgent.CreateCodeAsync(factory, 2);
        Assert.NotEqual(firstCode, secondCode);

        var firstAttempt = await FakeAgent.PostEnrollAsync(factory, new EnrollRequest(firstCode, "AA-BB-CC-DD-EE-02", "1.0"), "192.168.1.20");
        Assert.Equal(StatusCodes.Status401Unauthorized, firstAttempt.Status);
        Assert.Empty(firstAttempt.Body);

        var secondAttempt = await FakeAgent.PostEnrollAsync(factory, new EnrollRequest(secondCode, "AA-BB-CC-DD-EE-02", "1.0"), "192.168.1.20");
        Assert.Equal(StatusCodes.Status200OK, secondAttempt.Status);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    [Trait("Req", "AG-02")]
    public async Task Reenroll_ResetsLastAgentSequenceToZero()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = AgentTestHost.Create(time);
        var first = await FakeAgent.EnrollAsync(factory, 3);
        await factory.WithDbAsync(db => db.Stations
            .Where(s => s.Id == first.StationId)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.LastAgentSequence, 99L)));

        var second = await FakeAgent.EnrollAsync(factory, 3);

        var dbSeq = await factory.WithDbAsync(db => db.Stations.AsNoTracking()
            .Where(s => s.Id == second.StationId)
            .Select(s => s.LastAgentSequence)
            .SingleAsync());
        Assert.Equal(0L, dbSeq);

        await using var agent = await FakeAgent.ConnectAsync(factory, second.Token);
        var hello = await agent.HelloAsync();
        Assert.Equal(0L, hello.ServerLastSequence);
    }

    [Theory]
    [Trait("Req", "SC-13")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("oversized")]
    public async Task Connect_EmptyOrOversizedBearerToken_Is401(string kind)
    {
        await using var factory = new UnderdomeServerFactory();
        var token = kind == "oversized" ? new string('a', AgentCredentials.MaxTokenLength + 1) : kind;

        await using var agent = FakeAgent.Create(factory, token);
        var error = await Assert.ThrowsAnyAsync<Exception>(() => agent.Connection.StartAsync(TestContext.Current.CancellationToken));
        Assert.Contains("401", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [Trait("Req", "WL-01")]
    [Trait("Req", "SC-13")]
    [InlineData(null, null)]
    [InlineData("192.168.1.50", "192.168.1.50")]
    [InlineData("::ffff:192.168.1.50", "192.168.1.50")]
    [InlineData("::1", "::1")]
    [InlineData("fe80::1", "fe80::1")]
    public void NormalizeIp_MapsIpv4MappedIpv6AndPreservesOthers(string? input, string? expected)
    {
        var address = input is null ? null : IPAddress.Parse(input);
        Assert.Equal(expected, NetworkFormats.NormalizeIp(address));
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public async Task EnrollRateLimit_TreatsIpv4AndIpv4MappedIpv6AsSameClient()
    {
        await using var factory = new UnderdomeServerFactory();
        var request = new EnrollRequest("ZZZZ-ZZZZ", "AA-BB-CC-DD-EE-02", "1.0");

        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(StatusCodes.Status401Unauthorized, (await FakeAgent.PostEnrollAsync(factory, request, "192.168.1.77")).Status);
        }

        for (var i = 0; i < 2; i++)
        {
            Assert.Equal(StatusCodes.Status401Unauthorized, (await FakeAgent.PostEnrollAsync(factory, request, "::ffff:192.168.1.77")).Status);
        }

        // Il sesto tentativo sullo stesso IP (mappato IPv6) supera il limite di 5/minuto -> 429.
        Assert.Equal(StatusCodes.Status429TooManyRequests, (await FakeAgent.PostEnrollAsync(factory, request, "::ffff:192.168.1.77")).Status);
    }

    [Fact]
    [Trait("Req", "AG-03")]
    [Trait("Req", "AG-04")]
    public async Task HubMethods_AfterHello_AllStubbedMethodsThrowNotImplemented()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = AgentTestHost.Create(time);
        var enrolled = await FakeAgent.EnrollAsync(factory, 4);
        await using var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token);
        await agent.HelloAsync();

        var ct = TestContext.Current.CancellationToken;
        var reportEvents = await Assert.ThrowsAsync<HubException>(() => agent.Connection.InvokeAsync<EventAck>(
            AgentProtocol.ServerMethods.ReportEvents, new EventBatch([]), ct));
        Assert.Contains(AgentProtocol.Errors.NotImplemented, reportEvents.Message, StringComparison.Ordinal);

        var commandResult = await Assert.ThrowsAsync<HubException>(() => agent.Connection.InvokeAsync(
            AgentProtocol.ServerMethods.CommandResult, new CommandResultMessage(Guid.NewGuid(), CommandOutcome.Succeeded, null), ct));
        Assert.Contains(AgentProtocol.Errors.NotImplemented, commandResult.Message, StringComparison.Ordinal);

        var reportAlert = await Assert.ThrowsAsync<HubException>(() => agent.Connection.InvokeAsync(
            AgentProtocol.ServerMethods.ReportAlert, new AgentAlert(Guid.NewGuid(), AgentAlertType.StaffCall, TestData.T0, null, "aiuto"), ct));
        Assert.Contains(AgentProtocol.Errors.NotImplemented, reportAlert.Message, StringComparison.Ordinal);

        var reportInstalled = await Assert.ThrowsAsync<HubException>(() => agent.Connection.InvokeAsync(
            AgentProtocol.ServerMethods.ReportInstalled, new InstalledItems([]), ct));
        Assert.Contains(AgentProtocol.Errors.NotImplemented, reportInstalled.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    [Trait("Req", "WL-01")]
    public async Task Hello_MalformedInputs_ThrowMalformedAndStationStaysOffline()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = AgentTestHost.Create(time);
        var enrolled = await FakeAgent.EnrollAsync(factory, 5);
        await using var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token);
        var ct = TestContext.Current.CancellationToken;

        // MAC multicast
        var multicast = await Assert.ThrowsAsync<HubException>(() => agent.HelloAsync(mac: "01-00-5E-00-00-01"));
        Assert.Contains(AgentProtocol.Errors.Malformed, multicast.Message, StringComparison.Ordinal);

        // AgentVersion oltre 32 caratteri
        var longVersion = await Assert.ThrowsAsync<HubException>(() => agent.Connection.InvokeAsync<HelloResponse>(
            AgentProtocol.ServerMethods.Hello,
            new AgentHello(AgentProtocol.Version, new string('v', 33), FakeAgent.DefaultMac, StationState.Ready, null, 0, null, 0, TestData.T0),
            ct));
        Assert.Contains(AgentProtocol.Errors.Malformed, longVersion.Message, StringComparison.Ordinal);

        // StationState fuori enum
        var badState = await Assert.ThrowsAsync<HubException>(() => agent.HelloAsync(localState: (StationState)999));
        Assert.Contains(AgentProtocol.Errors.Malformed, badState.Message, StringComparison.Ordinal);

        var tracker = factory.Services.GetRequiredService<StationPresenceTracker>();
        Assert.Equal(ConnectivityState.Offline, tracker.Get(enrolled.StationId).Connectivity);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public async Task Heartbeat_UndefinedState_ThrowsMalformed()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = AgentTestHost.Create(time);
        var enrolled = await FakeAgent.EnrollAsync(factory, 6);
        await using var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token);
        await agent.HelloAsync();

        var err = await Assert.ThrowsAsync<HubException>(() => agent.HeartbeatAsync(state: (StationState)999));
        Assert.Contains(AgentProtocol.Errors.Malformed, err.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "SC-13")]
    public async Task Revalidator_DisabledStationOnSeparateContext_ClosesActiveConnection()
    {
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = AgentTestHost.Create(time);
        var enrolled = await FakeAgent.EnrollAsync(factory, 7);
        await using var agent = await FakeAgent.ConnectAsync(factory, enrolled.Token);
        await agent.HelloAsync();

        // Disabilitazione della postazione fuori dal flusso dell'hub.
        var connectionString = factory.Services.GetRequiredService<DatabaseLocation>().ConnectionString;
        var dbOptions = new DbContextOptionsBuilder<UnderdomeDbContext>().UseSqlite(connectionString).Options;
        await using (var externalDb = new UnderdomeDbContext(dbOptions))
        {
            await externalDb.Stations.Where(s => s.Id == enrolled.StationId)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.IsEnabled, false), TestContext.Current.CancellationToken);
        }

        Assert.False(agent.Closed.IsCompleted);
        time.Advance(TimeSpan.FromSeconds(30));
        Assert.True(await agent.WaitClosedAsync(), "la connessione di una postazione disabilitata deve chiudersi alla rivalidazione");
    }

    [Theory]
    [Trait("Req", "NF-09")]
    [Trait("Req", "SC-13")]
    [InlineData("Agents:HubClientTimeoutSeconds", "5")]
    [InlineData("Agents:OfflineAfterSeconds", "5")]
    [InlineData("Agents:EnrollRateLimit:PermitLimit", "0")]
    [InlineData("Agents:EnrollmentCodeLifetimeMinutes", "0")]
    public async Task Startup_InvalidAgentOptions_IsRefusedWithExitCode3(string key, string value)
    {
        await using var factory = new UnderdomeServerFactory().WithSettings(new Dictionary<string, string?>
        {
            [key] = value,
        });

        var ex = Assert.Throws<HostStartupFailedException>(() => factory.Services);

        var record = Assert.Single(ex.Records);
        Assert.Equal(1002, record.Id.Id);
    }
}
