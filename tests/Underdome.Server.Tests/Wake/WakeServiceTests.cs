using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;
using Underdome.Server.Agents;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Tests.Support;
using Underdome.Server.Wake;

namespace Underdome.Server.Tests.Wake;

// Req: WL-01, WL-02, WL-03, NF-06 - accensione singola, tutte, finestra WakingUp -> Online/WakeSucceeded
// oppure scadenza -> Offline + Alert WakeFailed + AuditEntry (piano 014, criteri 3, 4, 5, 9).
public sealed class WakeServiceTests
{
    [Fact]
    [Trait("Req", "WL-01")]
    [Trait("Req", "WL-02")]
    [Trait("Req", "NF-06")]
    public async Task WakeAsync_CoversMissingStationDisabledNoMacOnlineAndOfflineWithMac()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(TestData.T0);
        var sender = new FakeWakePacketSender(time);
        await using var factory = WakeTestHost.Create(time, sender);
        _ = factory.Server;

        var stations = await factory.WithDbAsync(db => db.Stations.OrderBy(s => s.Number).ToListAsync(ct));
        var stNoMac = stations[0];
        var stOnline = stations[1];
        var stOffline = stations[2];
        var stDisabled = stations[3];

        await factory.WithDbAsync(async db =>
        {
            var s2 = await db.Stations.SingleAsync(s => s.Id == stOnline.Id, ct);
            s2.MacAddress = "AA-BB-CC-DD-EE-02";
            s2.LastIp = "192.168.1.22";

            var s3 = await db.Stations.SingleAsync(s => s.Id == stOffline.Id, ct);
            s3.MacAddress = "AA-BB-CC-DD-EE-03";
            s3.LastIp = "192.168.1.23";

            var s4 = await db.Stations.SingleAsync(s => s.Id == stDisabled.Id, ct);
            s4.MacAddress = "AA-BB-CC-DD-EE-04";
            s4.LastIp = "192.168.1.24";
            s4.IsEnabled = false;

            await db.SaveChangesAsync(ct);
            return 0;
        });

        var tracker = factory.Services.GetRequiredService<StationPresenceTracker>();
        tracker.MarkOnline(stOnline.Id, TestData.T0);

        using var scope = factory.Services.CreateScope();
        var wake = scope.ServiceProvider.GetRequiredService<IWakeService>();
        var opActor = Actor.Operator(Guid.CreateVersion7(TestData.T0));

        // Inesistente
        var notFound = await wake.WakeAsync(Guid.CreateVersion7(TestData.T0), opActor, ct);
        Assert.Equal(WakeOutcome.NotFound, notFound.Outcome);

        // Disabilitata
        var disabled = await wake.WakeAsync(stDisabled.Id, opActor, ct);
        Assert.Equal(WakeOutcome.Disabled, disabled.Outcome);

        // Senza MAC
        var noMac = await wake.WakeAsync(stNoMac.Id, opActor, ct);
        Assert.Equal(WakeOutcome.NoMacAddress, noMac.Outcome);

        // Gia' Online -> nessun invio
        var online = await wake.WakeAsync(stOnline.Id, opActor, ct);
        Assert.Equal(WakeOutcome.AlreadyOnline, online.Outcome);
        Assert.Empty(sender.Sent);

        // Offline con MAC -> 3 invii a 192.168.1.255:9, WakingUp, AuditEntry WakeSent
        var sent = await wake.WakeAsync(stOffline.Id, opActor, ct);
        Assert.Equal(WakeOutcome.Sent, sent.Outcome);
        Assert.Equal([IPAddress.Parse("192.168.1.255")], sent.Targets);

        Assert.Equal(3, sender.Sent.Count);
        var expectedPacket = MagicPacket.Build(PhysicalAddress.Parse("AA-BB-CC-DD-EE-03"));
        foreach (var pkt in sender.Sent)
        {
            Assert.Equal(new IPEndPoint(IPAddress.Parse("192.168.1.255"), 9), pkt.Target);
            Assert.Equal(expectedPacket, pkt.Packet);
        }

        var presence = tracker.Get(stOffline.Id);
        Assert.Equal(ConnectivityState.WakingUp, presence.Connectivity);
        Assert.Equal(TestData.T0, presence.WakeStartedAt);
        Assert.Equal(TestData.T0.AddSeconds(180), presence.WakeExpiresAt);

        var audit = await factory.WithDbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.Action == AuditActions.WakeSent && a.TargetId == stOffline.Id.ToString())
            .ToListAsync(ct));
        var entry = Assert.Single(audit);
        Assert.Equal(ActorType.Operator, entry.ActorType);
        Assert.Equal(opActor.Id, entry.ActorId);
        Assert.Contains("192.168.1.255", entry.DetailsJson, StringComparison.Ordinal);
        Assert.Contains("AA-BB-CC-DD-EE-03", entry.DetailsJson, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "WL-01")]
    [Trait("Req", "NF-06")]
    public async Task WakeAsync_WhenSocketFails_ReturnsSendFailedLogsWarningAndRecordsAudit()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(TestData.T0);
        var sender = new FakeWakePacketSender(time) { FailWith = SocketError.NetworkUnreachable };
        await using var factory = WakeTestHost.Create(time, sender);
        _ = factory.Server;

        var stationId = await factory.WithDbAsync(async db =>
        {
            var s = await db.Stations.SingleAsync(x => x.Number == 1, ct);
            s.MacAddress = "AA-BB-CC-DD-EE-01";
            s.LastIp = "192.168.1.21";
            await db.SaveChangesAsync(ct);
            return s.Id;
        });

        using var scope = factory.Services.CreateScope();
        var wake = scope.ServiceProvider.GetRequiredService<IWakeService>();

        var result = await wake.WakeAsync(stationId, Actor.System, ct);

        Assert.Equal(WakeOutcome.SendFailed, result.Outcome);
        Assert.NotNull(result.Error);
        Assert.Equal(ConnectivityState.Offline, factory.Services.GetRequiredService<StationPresenceTracker>().Get(stationId).Connectivity);
        Assert.Contains(factory.Logs.GetSnapshot(), r => r.Level == LogLevel.Warning && r.Id.Id == 1302);

        var failedAudits = await factory.WithDbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.Action == AuditActions.WakeFailed && a.TargetId == stationId.ToString())
            .ToListAsync(ct));
        var entry = Assert.Single(failedAudits);
        Assert.Contains("send_failed", entry.DetailsJson, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "WL-01")]
    [Trait("Req", "NF-09")]
    public async Task WakeAsync_RespectsRepeatDelayUsingTimeProvider()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(TestData.T0);
        var sender = new FakeWakePacketSender(time);
        await using var factory = WakeTestHost.Create(
            time,
            sender,
            settings: new Dictionary<string, string?>
            {
                ["Wake:Repeat"] = "3",
                ["Wake:RepeatDelayMilliseconds"] = "100",
                ["Wake:Port"] = "40000",
            });
        _ = factory.Server;

        var stationId = await factory.WithDbAsync(async db =>
        {
            var s = await db.Stations.SingleAsync(x => x.Number == 1, ct);
            s.MacAddress = "AA-BB-CC-DD-EE-01";
            s.LastIp = "192.168.1.21";
            await db.SaveChangesAsync(ct);
            return s.Id;
        });

        using var scope = factory.Services.CreateScope();
        var wake = scope.ServiceProvider.GetRequiredService<IWakeService>();

        var wakeTask = wake.WakeAsync(stationId, Actor.System, ct);
        await TimerTimeProvider.WaitUntilAsync(() => sender.Sent.Count == 1, "primo pacchetto inviato");
        Assert.False(wakeTask.IsCompleted);

        time.Advance(TimeSpan.FromMilliseconds(100));
        await TimerTimeProvider.WaitUntilAsync(() => sender.Sent.Count == 2, "secondo pacchetto inviato");
        Assert.False(wakeTask.IsCompleted);

        time.Advance(TimeSpan.FromMilliseconds(100));
        var result = await wakeTask;

        Assert.Equal(WakeOutcome.Sent, result.Outcome);
        Assert.Equal(3, sender.Sent.Count);
        Assert.All(sender.Sent, p => Assert.Equal(40000, p.Target.Port));
        Assert.Equal(TestData.T0, sender.Sent[0].SentAt);
        Assert.Equal(TestData.T0.AddMilliseconds(100), sender.Sent[1].SentAt);
        Assert.Equal(TestData.T0.AddMilliseconds(200), sender.Sent[2].SentAt);
    }

    [Fact]
    [Trait("Req", "WL-02")]
    public async Task WakeAllAsync_ElevenStationsTwoOnline_SendsNineStationsThreeTimesInOrderOfNumber()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(TestData.T0);
        var sender = new FakeWakePacketSender(time);
        await using var factory = WakeTestHost.Create(time, sender);
        _ = factory.Server;

        var stations = await factory.WithDbAsync(async db =>
        {
            var all = await db.Stations.OrderBy(s => s.Number).ToListAsync(ct);
            Assert.Equal(11, all.Count);
            foreach (var st in all)
            {
                st.MacAddress = $"AA-BB-CC-DD-EE-{st.Number:X2}";
                st.LastIp = $"192.168.1.{10 + st.Number}";
                st.IsEnabled = true;
            }

            await db.SaveChangesAsync(ct);
            return all;
        });

        var tracker = factory.Services.GetRequiredService<StationPresenceTracker>();
        tracker.MarkOnline(stations[1].Id, TestData.T0); // postazione 2 Online
        tracker.MarkOnline(stations[6].Id, TestData.T0); // postazione 7 Online

        using var scope = factory.Services.CreateScope();
        var wake = scope.ServiceProvider.GetRequiredService<IWakeService>();

        var results = await wake.WakeAllAsync(Actor.System, ct);

        int[] expectedNumbers = [1, 3, 4, 5, 6, 8, 9, 10, 11];
        Assert.Equal(expectedNumbers, results.Select(r => r.StationNumber).ToArray());
        Assert.All(results, r => Assert.Equal(WakeOutcome.Sent, r.Result.Outcome));

        // 9 postazioni x 3 invii = 27 pacchetti, nell'ordine esatto dei numeri.
        Assert.Equal(27, sender.Sent.Count);
        for (var idx = 0; idx < expectedNumbers.Length; idx++)
        {
            var expectedMacByte = (byte)expectedNumbers[idx];
            for (var rep = 0; rep < 3; rep++)
            {
                var pkt = sender.Sent[(idx * 3) + rep].Packet;
                Assert.Equal(expectedMacByte, pkt[11]); // ultimo byte del primo MAC nel magic packet
            }
        }
    }

    [Fact]
    [Trait("Req", "WL-03")]
    [Trait("Req", "NF-06")]
    public async Task WakeWindow_HelloAt60sSucceedsWithAudit_NoHelloAt181sExpiresWithWakeFailedAlertAndAudit()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(TestData.T0);
        var sender = new FakeWakePacketSender(time);
        await using var factory = WakeTestHost.Create(time, sender);

        // Arruola due agenti (salva MAC e LastIp) e lascia entrambe le postazioni Offline.
        var enrolled1 = await FakeAgent.EnrollAsync(factory, 1, "AA-BB-CC-DD-EE-01", "192.168.1.21");
        var enrolled2 = await FakeAgent.EnrollAsync(factory, 2, "AA-BB-CC-DD-EE-02", "192.168.1.22");
        var tracker = factory.Services.GetRequiredService<StationPresenceTracker>();
        Assert.Equal(ConnectivityState.Offline, tracker.Get(enrolled1.StationId).Connectivity);
        Assert.Equal(ConnectivityState.Offline, tracker.Get(enrolled2.StationId).Connectivity);

        // Invia Wake-on-LAN a entrambe a T0.
        using (var scope = factory.Services.CreateScope())
        {
            var wake = scope.ServiceProvider.GetRequiredService<IWakeService>();
            Assert.Equal(WakeOutcome.Sent, (await wake.WakeAsync(enrolled1.StationId, Actor.System, ct)).Outcome);
            Assert.Equal(WakeOutcome.Sent, (await wake.WakeAsync(enrolled2.StationId, Actor.System, ct)).Outcome);
        }

        Assert.Equal(ConnectivityState.WakingUp, tracker.Get(enrolled1.StationId).Connectivity);
        Assert.Equal(ConnectivityState.WakingUp, tracker.Get(enrolled2.StationId).Connectivity);

        // +60 s: l'agente 1 si collega e invia Hello -> Online + AuditEntry WakeSucceeded (60 s).
        time.Advance(TimeSpan.FromSeconds(60));
        await using var agent1 = await FakeAgent.ConnectAsync(factory, enrolled1.Token, "192.168.1.21");
        await agent1.HelloAsync("AA-BB-CC-DD-EE-01");

        Assert.Equal(ConnectivityState.Online, tracker.Get(enrolled1.StationId).Connectivity);
        Assert.Equal(ConnectivityState.WakingUp, tracker.Get(enrolled2.StationId).Connectivity);

        var succeeded = await factory.WithDbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.Action == AuditActions.WakeSucceeded && a.TargetId == enrolled1.StationId.ToString())
            .ToListAsync(ct));
        var succeededEntry = Assert.Single(succeeded);
        Assert.Contains("60000", succeededEntry.DetailsJson, StringComparison.Ordinal);

        // Avanza fino a +181 s (altri 121 s): WakeTimeoutMonitor scatta e porta la postazione 2 a Offline + Alert WakeFailed.
        time.Advance(TimeSpan.FromSeconds(121));
        await TimerTimeProvider.WaitUntilAsync(
            () => tracker.Get(enrolled2.StationId).Connectivity == ConnectivityState.Offline,
            "postazione 2 scaduta a Offline");

        // Aspetta che il monitor completi la transazione su DB (Alert + AuditEntry).
        await TimerTimeProvider.WaitUntilAsync(
            () => factory.WithDbAsync(db => db.Alerts.AsNoTracking()
                .AnyAsync(a => a.StationId == enrolled2.StationId && a.Type == AlertType.WakeFailed, ct))
                .GetAwaiter().GetResult(),
            "avviso WakeFailed scritto su DB");

        var alerts = await factory.WithDbAsync(db => db.Alerts.AsNoTracking()
            .Where(a => a.Type == AlertType.WakeFailed)
            .ToListAsync(ct));
        var alert = Assert.Single(alerts);
        Assert.Equal(enrolled2.StationId, alert.StationId);

        var failedAudits = await factory.WithDbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.Action == AuditActions.WakeFailed && a.TargetId == enrolled2.StationId.ToString())
            .ToListAsync(ct));
        Assert.Single(failedAudits);

        // Verifica criterio 9 (NF-06): WakeSent, WakeSucceeded e WakeFailed presenti nel registro.
        var actions = await factory.WithDbAsync(db => db.AuditEntries.AsNoTracking().Select(a => a.Action).ToListAsync(ct));
        Assert.Contains(AuditActions.WakeSent, actions);
        Assert.Contains(AuditActions.WakeSucceeded, actions);
        Assert.Contains(AuditActions.WakeFailed, actions);
    }
}
