using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using Underdome.Contracts.Agents;
using Underdome.Contracts.Stations;
using Underdome.Domain.Stations;
using Underdome.Server.Admin;
using Underdome.Server.Agents;
using Underdome.Server.Persistence;
using Underdome.Server.Persistence.Entities;
using Underdome.Server.Tests.Support;
using Underdome.Server.Wake;

namespace Underdome.Server.Tests.Wake;

// Test indipendenti di verifica qualita' e regressione sul piano 014 (criteri 1-9).
// Req: WL-01, WL-02, WL-03, D-21, RT-04, SC-13, NF-06, NF-09
public sealed class QaWakeTests
{
    [Fact]
    [Trait("Req", "WL-01")]
    public void MagicPacket_Build_NullMac_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => MagicPacket.Build(null!));
    }

    [Fact]
    [Trait("Req", "WL-01")]
    public void MagicPacket_Build_SevenByteMac_ThrowsArgumentException()
    {
        var longMac = new PhysicalAddress([0x02, 0x00, 0x00, 0x00, 0x00, 0x01, 0x02]);

        Assert.Throws<ArgumentException>(() => MagicPacket.Build(longMac));
    }

    [Fact]
    [Trait("Req", "WL-01")]
    public void MagicPacket_Build_LocallyAdministeredUnicastMac_SucceedsWith102Bytes()
    {
        var localUnicast = PhysicalAddress.Parse("02-00-00-00-00-01");

        var packet = MagicPacket.Build(localUnicast);

        Assert.Equal(102, packet.Length);
        Assert.All(packet[..6], b => Assert.Equal(0xFF, b));
        byte[] expectedMac = [0x02, 0x00, 0x00, 0x00, 0x00, 0x01];
        for (var rep = 0; rep < 16; rep++)
        {
            Assert.True(packet.AsSpan(6 + (rep * 6), 6).SequenceEqual(expectedMac));
        }

        Assert.Equal("02-00-00-00-00-01", MagicPacket.Format(localUnicast));
    }

    [Fact]
    [Trait("Req", "WL-01")]
    public void MagicPacket_Format_InvalidLength_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentNullException>(() => MagicPacket.Format(null!));
        Assert.Throws<ArgumentException>(() => MagicPacket.Format(new PhysicalAddress([0xAA, 0xBB, 0xCC, 0xDD, 0xEE])));
    }

    [Fact]
    [Trait("Req", "WL-01")]
    [Trait("Req", "RT-04")]
    public void BroadcastAddressResolver_OverlappingSubnets_PicksMostSpecificMask()
    {
        var interfaces = new FakeNetworkInterfaceProvider(
            new NetworkInterfaceSubnet(IPAddress.Parse("192.168.0.1"), IPAddress.Parse("255.255.0.0")),
            new NetworkInterfaceSubnet(IPAddress.Parse("192.168.1.5"), IPAddress.Parse("255.255.255.0")));
        var resolver = CreateResolver(interfaces, configured: []);

        var targets = resolver.Resolve("192.168.1.42");

        var target = Assert.Single(targets);
        Assert.Equal(IPAddress.Parse("192.168.1.255"), target);
    }

    [Fact]
    [Trait("Req", "WL-01")]
    [Trait("Req", "RT-04")]
    public void BroadcastAddressResolver_IgnoresHostOnlyZeroAndIpv6Subnets_AndDeduplicatesFallback()
    {
        var interfaces = new FakeNetworkInterfaceProvider(
            new NetworkInterfaceSubnet(IPAddress.Parse("192.168.1.23"), IPAddress.Parse("255.255.255.255")),
            new NetworkInterfaceSubnet(IPAddress.Parse("192.168.1.1"), IPAddress.Parse("0.0.0.0")),
            new NetworkInterfaceSubnet(IPAddress.IPv6Loopback, IPAddress.Parse("255.255.255.0")));
        var resolver = CreateResolver(interfaces, configured: ["192.168.1.255", "10.0.0.255", "192.168.1.255"]);

        var targets = resolver.Resolve("192.168.1.23");

        Assert.Equal(
            [IPAddress.Parse("192.168.1.255"), IPAddress.Parse("10.0.0.255")],
            targets);
    }

    [Theory]
    [Trait("Req", "WL-01")]
    [Trait("Req", "RT-04")]
    [InlineData("not-an-ip")]
    [InlineData("fe80::1")]
    public void BroadcastAddressResolver_InvalidOrIpv6LastIp_FallsBackToConfiguredOrBroadcast(string lastIp)
    {
        var interfaces = new FakeNetworkInterfaceProvider(
            new NetworkInterfaceSubnet(IPAddress.Parse("192.168.1.5"), IPAddress.Parse("255.255.255.0")));
        var withFallback = CreateResolver(interfaces, configured: ["192.168.1.255"]);
        var emptyFallback = CreateResolver(interfaces, configured: []);

        Assert.Equal([IPAddress.Parse("192.168.1.255")], withFallback.Resolve(lastIp));
        Assert.Equal([IPAddress.Broadcast], emptyFallback.Resolve(lastIp));
    }

    [Fact]
    [Trait("Req", "WL-01")]
    [Trait("Req", "RT-04")]
    public void SystemNetworkInterfaceProvider_NeverReturnsLoopbackOrInvalidMasks()
    {
        var provider = new SystemNetworkInterfaceProvider();

        var subnets = provider.GetActiveIpv4Subnets();

        foreach (var subnet in subnets)
        {
            Assert.Equal(AddressFamily.InterNetwork, subnet.Address.AddressFamily);
            Assert.Equal(AddressFamily.InterNetwork, subnet.Mask.AddressFamily);
            Assert.False(IPAddress.IsLoopback(subnet.Address));
            Assert.NotEqual(IPAddress.Any, subnet.Mask);
        }
    }

    [Theory]
    [Trait("Req", "NF-09")]
    [InlineData("Wake:Repeat", "51")]
    [InlineData("Wake:RepeatDelayMilliseconds", "60001")]
    [InlineData("Wake:ScheduleCheckSeconds", "3601")]
    [InlineData("Wake:ScheduleGraceMinutes", "1441")]
    [InlineData("Wake:MonitorIntervalSeconds", "3601")]
    [InlineData("Wake:BroadcastAddresses:0", "10.1")]
    [InlineData("Wake:BroadcastAddresses:0", "")]
    public async Task InvalidWakeOptions_UpperBoundsAndAbbreviatedIp_FailsOnStartWithEventId1002(string key, string value)
    {
        await using var factory = new UnderdomeServerFactory()
            .WithSettings(new Dictionary<string, string?> { [key] = value });

        var ex = Assert.Throws<HostStartupFailedException>(() => _ = factory.Server);
        Assert.Contains(ex.Records, r => r.Id.Id == 1002);
    }

    [Fact]
    [Trait("Req", "WL-01")]
    [Trait("Req", "RT-04")]
    [Trait("Req", "NF-06")]
    public async Task WakeAsync_MultipleConfiguredBroadcasts_SendsRepeatPacketsToEachTarget()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(TestData.T0);
        var sender = new FakeWakePacketSender(time);
        var noInterfaces = new FakeNetworkInterfaceProvider();
        await using var factory = WakeTestHost.Create(
            time,
            sender,
            noInterfaces,
            settings: new Dictionary<string, string?>
            {
                ["Wake:Repeat"] = "3",
                ["Wake:BroadcastAddresses:0"] = "192.168.1.255",
                ["Wake:BroadcastAddresses:1"] = "10.0.0.255",
            });
        _ = factory.Server;

        var stationId = await ConfigureStationAsync(factory, 1, "AA-BB-CC-DD-EE-01", "172.16.0.10", StationState.Off, isEnabled: true, ct);

        using var scope = factory.Services.CreateScope();
        var wake = scope.ServiceProvider.GetRequiredService<IWakeService>();

        var result = await wake.WakeAsync(stationId, Actor.System, ct);

        Assert.Equal(WakeOutcome.Sent, result.Outcome);
        Assert.Equal([IPAddress.Parse("192.168.1.255"), IPAddress.Parse("10.0.0.255")], result.Targets);
        Assert.Equal(6, sender.Sent.Count);
        Assert.Equal(3, sender.Sent.Count(p => p.Target.Equals(new IPEndPoint(IPAddress.Parse("192.168.1.255"), 9))));
        Assert.Equal(3, sender.Sent.Count(p => p.Target.Equals(new IPEndPoint(IPAddress.Parse("10.0.0.255"), 9))));
    }

    [Fact]
    [Trait("Req", "WL-01")]
    [Trait("Req", "WL-03")]
    [Trait("Req", "NF-06")]
    public async Task WakeAsync_PartialSocketFailure_ReturnsSendFailedLogsWarningAndDoesNotMarkWakingUp()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(TestData.T0);
        var partialSender = new FailOnAttemptWakePacketSender(failOnAttempt: 2, SocketError.HostUnreachable);
        await using var factory = AgentTestHost.Create(
                time,
                new Dictionary<string, string?> { ["Wake:RepeatDelayMilliseconds"] = "0" })
            .WithServices(services =>
            {
                services.AddSingleton<IWakePacketSender>(partialSender);
                services.AddSingleton<INetworkInterfaceProvider>(new FakeNetworkInterfaceProvider(
                    new NetworkInterfaceSubnet(IPAddress.Parse("192.168.1.5"), IPAddress.Parse("255.255.255.0"))));
            });
        _ = factory.Server;

        var stationId = await ConfigureStationAsync(factory, 1, "AA-BB-CC-DD-EE-01", "192.168.1.21", StationState.Off, isEnabled: true, ct);

        using var scope = factory.Services.CreateScope();
        var wake = scope.ServiceProvider.GetRequiredService<IWakeService>();

        var result = await wake.WakeAsync(stationId, Actor.System, ct);

        Assert.Equal(WakeOutcome.SendFailed, result.Outcome);
        Assert.Equal(1, partialSender.SucceededCount);
        Assert.Equal(ConnectivityState.Offline, factory.Services.GetRequiredService<StationPresenceTracker>().Get(stationId).Connectivity);
        Assert.Contains(factory.Logs.GetSnapshot(), r => r.Level == LogLevel.Warning && r.Id.Id == 1302);

        var failedAudit = await factory.WithDbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.Action == AuditActions.WakeFailed && a.TargetId == stationId.ToString())
            .ToListAsync(ct));
        Assert.Single(failedAudit);

        var sentAudit = await factory.WithDbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.Action == AuditActions.WakeSent && a.TargetId == stationId.ToString())
            .ToListAsync(ct));
        Assert.Empty(sentAudit);
    }

    [Fact]
    [Trait("Req", "WL-02")]
    public async Task WakeAllAsync_SkipsDisabledAndOnline_ContinuesPastNoMac_InAscendingOrderWithDelay()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(TestData.T0);
        var sender = new FakeWakePacketSender(time);
        await using var factory = WakeTestHost.Create(
            time,
            sender,
            settings: new Dictionary<string, string?>
            {
                ["Wake:Repeat"] = "1",
                ["Wake:RepeatDelayMilliseconds"] = "100",
            });
        _ = factory.Server;

        // Postazione 1: Offline con MAC -> Sent
        // Postazione 2: Disabilitata -> saltata
        // Postazione 3: Online con MAC -> saltata
        // Postazione 4: Offline senza MAC -> NoMacAddress (non deve interrompere)
        // Postazione 5: Offline con MAC -> Sent
        // Postazioni 6..11: Disabilitate
        var stations = await factory.WithDbAsync(async db =>
        {
            var all = await db.Stations.OrderBy(s => s.Number).ToListAsync(ct);
            foreach (var st in all)
            {
                st.IsEnabled = st.Number is 1 or 3 or 4 or 5;
                st.MacAddress = st.Number is 1 or 3 or 5 ? $"AA-BB-CC-DD-EE-{st.Number:X2}" : null;
                st.LastIp = $"192.168.1.{10 + st.Number}";
            }

            await db.SaveChangesAsync(ct);
            return all;
        });

        factory.Services.GetRequiredService<StationPresenceTracker>().MarkOnline(stations[2].Id, TestData.T0);

        using var scope = factory.Services.CreateScope();
        var wake = scope.ServiceProvider.GetRequiredService<IWakeService>();

        var wakeAllTask = wake.WakeAllAsync(Actor.System, ct);
        await TimerTimeProvider.WaitUntilAsync(() => sender.Sent.Count == 1, "postazione 1 inviata");
        Assert.False(wakeAllTask.IsCompleted);

        // Avanza di 100 ms per la pausa verso postazione 4 (NoMacAddress), poi altri 100 ms per postazione 5.
        time.Advance(TimeSpan.FromMilliseconds(100));
        await Task.Yield();
        time.Advance(TimeSpan.FromMilliseconds(100));

        var results = await wakeAllTask;

        Assert.Equal([1, 4, 5], results.Select(r => r.StationNumber).ToArray());
        Assert.Equal(WakeOutcome.Sent, results[0].Result.Outcome);
        Assert.Equal(WakeOutcome.NoMacAddress, results[1].Result.Outcome);
        Assert.Equal(WakeOutcome.Sent, results[2].Result.Outcome);

        Assert.Equal(2, sender.Sent.Count);
        Assert.Equal(0x01, sender.Sent[0].Packet[11]);
        Assert.Equal(0x05, sender.Sent[1].Packet[11]);
        Assert.True(sender.Sent[1].SentAt > sender.Sent[0].SentAt);
    }

    [Fact]
    [Trait("Req", "WL-03")]
    [Trait("Req", "NF-06")]
    public async Task WakeTimeoutMonitor_NoDuplicateAlertOnSubsequentTicks_AndNoAlertForRecoveredStation()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(TestData.T0);
        var sender = new FakeWakePacketSender(time);
        await using var factory = WakeTestHost.Create(
            time,
            sender,
            settings: new Dictionary<string, string?>
            {
                ["Wake:MonitorIntervalSeconds"] = "3600",
                ["Agents:OfflineAfterSeconds"] = "300",
            });

        var enrolled1 = await FakeAgent.EnrollAsync(factory, 1, "AA-BB-CC-DD-EE-01", "192.168.1.21");
        var enrolled2 = await FakeAgent.EnrollAsync(factory, 2, "AA-BB-CC-DD-EE-02", "192.168.1.22");
        var tracker = factory.Services.GetRequiredService<StationPresenceTracker>();
        var monitor = factory.Services.GetRequiredService<WakeTimeoutMonitor>();

        using (var scope = factory.Services.CreateScope())
        {
            var wake = scope.ServiceProvider.GetRequiredService<IWakeService>();
            Assert.Equal(WakeOutcome.Sent, (await wake.WakeAsync(enrolled1.StationId, Actor.System, ct)).Outcome);
            Assert.Equal(WakeOutcome.Sent, (await wake.WakeAsync(enrolled2.StationId, Actor.System, ct)).Outcome);
        }

        // Agente 1 fa Hello a +30 s -> Online + WakeSucceeded.
        time.Advance(TimeSpan.FromSeconds(30));
        await using var agent1 = await FakeAgent.ConnectAsync(factory, enrolled1.Token, "192.168.1.21");
        await agent1.HelloAsync("AA-BB-CC-DD-EE-01");

        // A +179 s (149 s dopo): nessuno scaduto.
        time.Advance(TimeSpan.FromSeconds(149));
        Assert.Equal(0, await monitor.CheckOnceAsync(ct));
        Assert.Equal(ConnectivityState.WakingUp, tracker.Get(enrolled2.StationId).Connectivity);

        // A +180 s (1 s dopo): scade esattamente postazione 2; postazione 1 non genera alcun WakeFailed.
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(1, await monitor.CheckOnceAsync(ct));
        Assert.Equal(ConnectivityState.Offline, tracker.Get(enrolled2.StationId).Connectivity);
        Assert.Equal(ConnectivityState.Online, tracker.Get(enrolled1.StationId).Connectivity);

        // Tick successivi (+185 s, +190 s): 0 scadenze, nessun doppio alert o doppio audit.
        time.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(0, await monitor.CheckOnceAsync(ct));
        time.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(0, await monitor.CheckOnceAsync(ct));

        var alerts = await factory.WithDbAsync(db => db.Alerts.AsNoTracking()
            .Where(a => a.Type == AlertType.WakeFailed)
            .ToListAsync(ct));
        var alert = Assert.Single(alerts);
        Assert.Equal(enrolled2.StationId, alert.StationId);

        var failedAudits = await factory.WithDbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.Action == AuditActions.WakeFailed)
            .ToListAsync(ct));
        var failedAudit = Assert.Single(failedAudits);
        Assert.Equal(enrolled2.StationId.ToString(), failedAudit.TargetId);
    }

    [Theory]
    [Trait("Req", "WL-02")]
    [InlineData("")]
    [InlineData("[]")]
    public async Task WakeSchedule_EmptyStationIdsJson_WakesAllEnabledOfflineStations(string emptyStationIdsJson)
    {
        var ct = TestContext.Current.CancellationToken;
        var monday140010 = new DateTimeOffset(2026, 12, 7, 13, 0, 10, TimeSpan.Zero);
        var time = new TimerTimeProvider(monday140010);
        var sender = new FakeWakePacketSender(time);
        await using var factory = WakeTestHost.Create(
            time,
            sender,
            settings: new Dictionary<string, string?>
            {
                ["Wake:ScheduleCheckSeconds"] = "3600",
                ["Wake:Repeat"] = "1",
            });
        _ = factory.Server;

        await factory.WithDbAsync(async db =>
        {
            var all = await db.Stations.OrderBy(s => s.Number).ToListAsync(ct);
            foreach (var st in all)
            {
                st.MacAddress = $"AA-BB-CC-DD-EE-{st.Number:X2}";
                st.LastIp = $"192.168.1.{10 + st.Number}";
                st.IsEnabled = st.Number <= 3;
            }

            await db.SaveChangesAsync(ct);
            return 0;
        });

        await InsertScheduleAsync(
            factory,
            new TimeOnly(14, 0),
            WakeDaysOfWeek.MondayToSaturday,
            isEnabled: true,
            thenMaintenance: false,
            stationIdsJson: emptyStationIdsJson,
            ct);

        var scheduler = factory.Services.GetRequiredService<WakeScheduleService>();

        Assert.Equal(1, await scheduler.CheckOnceAsync(ct));
        Assert.Equal(3, sender.Sent.Count);
        Assert.Equal(new byte[] { 0x01, 0x02, 0x03 }, sender.Sent.Select(p => p.Packet[11]).ToArray());
    }

    [Fact]
    [Trait("Req", "WL-02")]
    public async Task WakeSchedule_DisabledSchedule_IsIgnored()
    {
        var ct = TestContext.Current.CancellationToken;
        var monday140010 = new DateTimeOffset(2026, 12, 7, 13, 0, 10, TimeSpan.Zero);
        var time = new TimerTimeProvider(monday140010);
        var sender = new FakeWakePacketSender(time);
        await using var factory = WakeTestHost.Create(
            time,
            sender,
            settings: new Dictionary<string, string?> { ["Wake:ScheduleCheckSeconds"] = "3600" });
        _ = factory.Server;

        var stationId = await ConfigureStationAsync(factory, 1, "AA-BB-CC-DD-EE-01", "192.168.1.21", StationState.Off, isEnabled: true, ct);
        var scheduleId = await InsertScheduleAsync(
            factory,
            new TimeOnly(14, 0),
            WakeDaysOfWeek.All,
            isEnabled: false,
            thenMaintenance: false,
            stationIdsJson: $"[\"{stationId}\"]",
            ct);

        var scheduler = factory.Services.GetRequiredService<WakeScheduleService>();

        Assert.Equal(0, await scheduler.CheckOnceAsync(ct));
        Assert.Empty(sender.Sent);

        var row = await factory.WithDbAsync(db => db.WakeSchedules.AsNoTracking().SingleAsync(w => w.Id == scheduleId, ct));
        Assert.Null(row.LastFiredAt);
    }

    [Fact]
    [Trait("Req", "WL-02")]
    public async Task WakeSchedule_GraceBoundary_Exact10MinutesFires_10Minutes1SecondSkips()
    {
        var ct = TestContext.Current.CancellationToken;
        // Lunedi' 7 dicembre 2026, 14:10:00 Roma (esattamente +10 min da 14:00).
        var atExactGrace = new DateTimeOffset(2026, 12, 7, 13, 10, 0, TimeSpan.Zero);
        var time = new TimerTimeProvider(atExactGrace);
        var sender = new FakeWakePacketSender(time);
        await using var factory = WakeTestHost.Create(
            time,
            sender,
            settings: new Dictionary<string, string?>
            {
                ["Wake:ScheduleCheckSeconds"] = "3600",
                ["Wake:ScheduleGraceMinutes"] = "10",
                ["Wake:Repeat"] = "1",
            });
        _ = factory.Server;

        var stationId = await ConfigureStationAsync(factory, 1, "AA-BB-CC-DD-EE-01", "192.168.1.21", StationState.Off, isEnabled: true, ct);
        await InsertScheduleAsync(
            factory,
            new TimeOnly(14, 0),
            WakeDaysOfWeek.MondayToSaturday,
            isEnabled: true,
            thenMaintenance: false,
            stationIdsJson: $"[\"{stationId}\"]",
            ct);

        var scheduler = factory.Services.GetRequiredService<WakeScheduleService>();

        Assert.Equal(1, await scheduler.CheckOnceAsync(ct));
        Assert.Single(sender.Sent);

        // Seconda sveglia alle 13:59:59 -> alle 14:10:00 e' a +10m01s -> saltata.
        var schedule2Id = await InsertScheduleAsync(
            factory,
            new TimeOnly(13, 59, 59),
            WakeDaysOfWeek.MondayToSaturday,
            isEnabled: true,
            thenMaintenance: false,
            stationIdsJson: $"[\"{stationId}\"]",
            ct);

        Assert.Equal(0, await scheduler.CheckOnceAsync(ct));
        Assert.Single(sender.Sent);
        var row2 = await factory.WithDbAsync(db => db.WakeSchedules.AsNoTracking().SingleAsync(w => w.Id == schedule2Id, ct));
        Assert.Equal(atExactGrace, row2.LastFiredAt);
    }

    [Fact]
    [Trait("Req", "WL-02")]
    public async Task WakeSchedule_SundayWithNullLastFiredAt_DoesNotFireOnSundayAndFiresOnMonday()
    {
        var ct = TestContext.Current.CancellationToken;
        // Domenica 6 dicembre 2026, 14:00:10 Roma (13:00:10 UTC).
        var sunday140010 = new DateTimeOffset(2026, 12, 6, 13, 0, 10, TimeSpan.Zero);
        var time = new ManualTimeProvider(sunday140010);
        var sender = new FakeWakePacketSender(time);
        await using var factory = new UnderdomeServerFactory()
            .WithSettings(new Dictionary<string, string?>
            {
                ["Wake:ScheduleCheckSeconds"] = "3600",
                ["Wake:Repeat"] = "1",
                ["Wake:RepeatDelayMilliseconds"] = "0",
            })
            .WithServices(services =>
            {
                services.AddSingleton<TimeProvider>(time);
                services.AddSingleton<IWakePacketSender>(sender);
                services.AddSingleton<INetworkInterfaceProvider>(new FakeNetworkInterfaceProvider(
                    new NetworkInterfaceSubnet(IPAddress.Parse("192.168.1.5"), IPAddress.Parse("255.255.255.0"))));
            });
        _ = factory.Server;

        var stationId = await ConfigureStationAsync(factory, 1, "AA-BB-CC-DD-EE-01", "192.168.1.21", StationState.Off, isEnabled: true, ct);
        await InsertScheduleAsync(
            factory,
            new TimeOnly(14, 0),
            WakeDaysOfWeek.MondayToSaturday,
            isEnabled: true,
            thenMaintenance: false,
            stationIdsJson: $"[\"{stationId}\"]",
            ct);

        var scheduler = factory.Services.GetRequiredService<WakeScheduleService>();

        // Domenica: sabato e' troppo vecchio (>10 min) -> saltato, 0 invii.
        Assert.Equal(0, await scheduler.CheckOnceAsync(ct));
        Assert.Empty(sender.Sent);

        // +24 ore -> Lunedi' 7 dicembre 14:00:10 Roma -> scatta!
        time.SetUtcNow(sunday140010.AddHours(24));
        Assert.Equal(1, await scheduler.CheckOnceAsync(ct));
        Assert.Single(sender.Sent);
    }

    [Fact]
    [Trait("Req", "D-21")]
    [Trait("Req", "WL-02")]
    public async Task WakeSchedule_ThenMaintenance_SkipsSessionOpenAndOpenDbSession_AndSets10MinuteExpiry()
    {
        var ct = TestContext.Current.CancellationToken;
        var monday140010 = new DateTimeOffset(2026, 12, 7, 13, 0, 10, TimeSpan.Zero);
        var time = new TimerTimeProvider(monday140010);
        var sender = new FakeWakePacketSender(time);
        await using var factory = WakeTestHost.Create(
            time,
            sender,
            settings: new Dictionary<string, string?>
            {
                ["Wake:ScheduleCheckSeconds"] = "3600",
                ["Wake:Repeat"] = "1",
            });
        _ = factory.Server;

        // Postazione 1: Offline/Off -> WoL + EnterMaintenance Pending (scadenza 10 min)
        var s1Id = await ConfigureStationAsync(factory, 1, "AA-BB-CC-DD-EE-01", "192.168.1.21", StationState.Off, isEnabled: true, ct);
        // Postazione 2: Online + SessionOpen -> nulla (0 pacchetti, 0 comandi)
        var s2Id = await ConfigureStationAsync(factory, 2, "AA-BB-CC-DD-EE-02", "192.168.1.22", StationState.SessionOpen, isEnabled: true, ct);
        // Postazione 3: Online + Ready ma con Sessione Open su DB -> nulla (0 pacchetti, 0 comandi)
        var s3Id = await ConfigureStationAsync(factory, 3, "AA-BB-CC-DD-EE-03", "192.168.1.23", StationState.Ready, isEnabled: true, ct);
        // Postazione 4: Offline/Off fuori dall'elenco -> ignorata
        var s4Id = await ConfigureStationAsync(factory, 4, "AA-BB-CC-DD-EE-04", "192.168.1.24", StationState.Off, isEnabled: true, ct);

        await factory.WithDbAsync(async db =>
        {
            db.Sessions.Add(new Session
            {
                Id = Guid.CreateVersion7(monday140010),
                StationId = s3Id,
                OpenedAt = monday140010.AddMinutes(-20),
                OpenedVia = SessionOpenedVia.Panel,
                RateCentsPerHourSnapshot = 400,
                MinimumMinutesSnapshot = 30,
                Status = SessionStatus.Open,
                PaymentStatus = PaymentStatus.Unpaid,
            });
            await db.SaveChangesAsync(ct);
            return 0;
        });

        var tracker = factory.Services.GetRequiredService<StationPresenceTracker>();
        tracker.MarkOnline(s2Id, monday140010);
        tracker.MarkOnline(s3Id, monday140010);

        await InsertScheduleAsync(
            factory,
            new TimeOnly(14, 0),
            WakeDaysOfWeek.MondayToSaturday,
            isEnabled: true,
            thenMaintenance: true,
            stationIdsJson: $"[\"{s1Id}\",\"{s2Id}\",\"{s3Id}\"]",
            ct);

        var scheduler = factory.Services.GetRequiredService<WakeScheduleService>();

        Assert.Equal(1, await scheduler.CheckOnceAsync(ct));

        // Solo postazione 1 accesa (postazione 4 non e' nell'elenco, 2 e 3 hanno sessione attiva).
        var pkt = Assert.Single(sender.Sent);
        Assert.Equal(0x01, pkt.Packet[11]);

        var commands = await factory.WithDbAsync(db => db.Commands.AsNoTracking()
            .Where(c => c.Type == CommandType.EnterMaintenance)
            .ToListAsync(ct));
        var cmd = Assert.Single(commands);
        Assert.Equal(s1Id, cmd.StationId);
        Assert.Equal(CommandStatus.Pending, cmd.Status);
        Assert.Equal(TimeSpan.FromMinutes(10), cmd.ExpiresAt - cmd.IssuedAt);
        Assert.DoesNotContain(commands, c => c.StationId == s2Id || c.StationId == s3Id || c.StationId == s4Id);
    }

    [Fact]
    [Trait("Req", "WL-01")]
    [Trait("Req", "SC-13")]
    [Trait("Req", "NF-06")]
    public async Task AdminCli_WakeMac_WithoutBroadcast_UsesFallbackAndWritesAuditWithoutModifyingStations()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = AgentTestHost.Create(time);
        _ = factory.Server;

        var sender = new FakeWakePacketSender(time);
        var cliLogs = new FakeLogCollector();
        using var output = new StringWriter();
        using var error = new StringWriter();
        var cli = CreateCli(factory.DataDirectory, time, cliLogs, elevated: true, output, error, sender);

        var exit = await cli.RunAsync(["wake", "--mac", "02-00-00-00-00-01"], ct);

        Assert.Equal(AdminCli.ExitSuccess, exit);
        Assert.Empty(error.ToString());
        Assert.Contains("255.255.255.255", output.ToString(), StringComparison.Ordinal);

        Assert.Equal(3, sender.Sent.Count);
        Assert.All(sender.Sent, p => Assert.Equal(new IPEndPoint(IPAddress.Broadcast, 9), p.Target));

        var stationsWithMac = await factory.WithDbAsync(db => db.Stations.AsNoTracking().CountAsync(s => s.MacAddress != null, ct));
        Assert.Equal(0, stationsWithMac);

        var audits = await factory.WithDbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.Action == AuditActions.WakeSent && a.TargetId == "02-00-00-00-00-01")
            .ToListAsync(ct));
        var entry = Assert.Single(audits);
        Assert.Contains("\"cli\"", entry.DetailsJson, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "WL-01")]
    [Trait("Req", "SC-13")]
    public async Task AdminCli_WakeStation_NotElevatedAndDisabledStation_ReturnExpectedExitCodes()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new TimerTimeProvider(TestData.T0);
        await using var factory = AgentTestHost.Create(time);
        _ = factory.Server;

        await ConfigureStationAsync(factory, 5, "AA-BB-CC-DD-EE-05", "192.168.1.25", StationState.Off, isEnabled: false, ct);

        var sender = new FakeWakePacketSender(time);
        var cliLogs = new FakeLogCollector();

        // Senza elevazione -> codice 5, 0 invii.
        using (var output = new StringWriter())
        using (var error = new StringWriter())
        {
            var cli = CreateCli(factory.DataDirectory, time, cliLogs, elevated: false, output, error, sender);
            var exit = await cli.RunAsync(["wake", "--station", "5"], ct);
            Assert.Equal(AdminCli.ExitNotElevated, exit);
            Assert.Empty(sender.Sent);
        }

        // Con elevazione su postazione disabilitata -> codice 1, 0 invii.
        using (var output = new StringWriter())
        using (var error = new StringWriter())
        {
            var cli = CreateCli(factory.DataDirectory, time, cliLogs, elevated: true, output, error, sender);
            var exit = await cli.RunAsync(["wake", "--station", "5"], ct);
            Assert.Equal(AdminCli.ExitOperationFailed, exit);
            Assert.Contains("disabilitata", error.ToString(), StringComparison.OrdinalIgnoreCase);
            Assert.Empty(sender.Sent);
        }
    }

    [Theory]
    [Trait("Req", "WL-01")]
    [Trait("Req", "SC-13")]
    [InlineData("wake --station 1 --mac AA-BB-CC-DD-EE-FF")]
    [InlineData("wake --station 1 --broadcast 192.168.1.255")]
    [InlineData("wake --mac FF-FF-FF-FF-FF-FF")]
    [InlineData("wake --mac 00-00-00-00-00-00")]
    [InlineData("wake --mac AA-BB-CC-DD-EE-FF --broadcast ::1")]
    [InlineData("wake --mac AA-BB-CC-DD-EE-FF --broadcast 0.0.0.0")]
    [InlineData("wake --mac AA-BB-CC-DD-EE-FF --mac 02-00-00-00-00-01")]
    public async Task AdminCli_Wake_AdditionalInvalidArguments_ReturnsExitCode64(string argsLine)
    {
        var args = argsLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        using var output = new StringWriter();
        using var error = new StringWriter();
        var cli = new AdminCli(
            () => throw new InvalidOperationException("Argomenti non validi: non deve costruire l'host."),
            new FakeElevationCheck(true),
            output,
            error);

        var exit = await cli.RunAsync(args, TestContext.Current.CancellationToken);

        Assert.Equal(AdminCli.ExitUsage, exit);
        Assert.NotEmpty(error.ToString());
    }

    private static BroadcastAddressResolver CreateResolver(INetworkInterfaceProvider interfaces, IReadOnlyList<string> configured)
    {
        var options = Options.Create(new WakeOptions
        {
            Port = 9,
            Repeat = 3,
            RepeatDelayMilliseconds = 100,
            BroadcastAddresses = [.. configured],
            ScheduleCheckSeconds = 30,
            ScheduleGraceMinutes = 10,
            MonitorIntervalSeconds = 5,
        });
        return new BroadcastAddressResolver(interfaces, options);
    }

    private static async Task<Guid> ConfigureStationAsync(
        UnderdomeServerFactory factory,
        int number,
        string? mac,
        string? ip,
        StationState state,
        bool isEnabled,
        CancellationToken ct)
        => await factory.WithDbAsync(async db =>
        {
            var s = await db.Stations.SingleAsync(x => x.Number == number, ct);
            s.MacAddress = mac;
            s.LastIp = ip;
            s.CurrentState = state;
            s.IsEnabled = isEnabled;
            await db.SaveChangesAsync(ct);
            return s.Id;
        });

    private static async Task<Guid> InsertScheduleAsync(
        UnderdomeServerFactory factory,
        TimeOnly localTime,
        WakeDaysOfWeek days,
        bool isEnabled,
        bool thenMaintenance,
        string stationIdsJson,
        CancellationToken ct,
        DateTimeOffset? lastFiredAt = null)
        => await factory.WithDbAsync(async db =>
        {
            var schedule = new WakeSchedule
            {
                Id = Guid.CreateVersion7(),
                StationIdsJson = stationIdsJson,
                LocalTime = localTime,
                DaysOfWeek = days.ToMask(),
                IsEnabled = isEnabled,
                ThenMaintenance = thenMaintenance,
                LastFiredAt = lastFiredAt,
            };
            db.WakeSchedules.Add(schedule);
            await db.SaveChangesAsync(ct);
            return schedule.Id;
        });

    private static AdminCli CreateCli(
        string dataDirectory,
        TimeProvider time,
        FakeLogCollector logs,
        bool elevated,
        TextWriter output,
        TextWriter error,
        IWakePacketSender wakeSender)
        => new(
            () => AdminHost.Build(builder =>
            {
                builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Storage:DataDirectory"] = dataDirectory,
                    ["Storage:RestrictAcl"] = "false",
                    ["Wake:RepeatDelayMilliseconds"] = "0",
                });
                builder.Logging.ClearProviders();
                builder.Logging.AddProvider(new FakeLoggerProvider(logs));
                builder.Logging.SetMinimumLevel(LogLevel.Trace);
                builder.Services.AddSingleton(time);
                builder.Services.AddSingleton(wakeSender);
            }),
            new FakeElevationCheck(elevated),
            output,
            error);

    private sealed class FakeElevationCheck(bool elevated) : IElevationCheck
    {
        public bool IsElevated() => elevated;
    }

    private sealed class FailOnAttemptWakePacketSender(int failOnAttempt, SocketError error) : IWakePacketSender
    {
        private int _attempts;
        private readonly ConcurrentQueue<IPEndPoint> _succeeded = new();

        public int SucceededCount => _succeeded.Count;

        public Task SendAsync(ReadOnlyMemory<byte> packet, IPEndPoint target, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var attempt = Interlocked.Increment(ref _attempts);
            if (attempt >= failOnAttempt)
            {
                throw new SocketException((int)error);
            }

            _succeeded.Enqueue(target);
            return Task.CompletedTask;
        }
    }
}
